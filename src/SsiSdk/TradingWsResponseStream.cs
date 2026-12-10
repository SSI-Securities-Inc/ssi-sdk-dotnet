using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;

namespace SsiSdk;

/// <summary>
/// The bounded buffer between the trading WebSocket read loop (the only writer) and one
/// <see cref="TradingWsResponseStream"/> (the only reader). It never blocks the read loop and never drops a frame
/// silently: when it is full the read loop ends the stream with an error (frames already queued are still delivered first).
/// </summary>
internal sealed class StreamSink
{
    private readonly Channel<JsonElement> _channel = Channel.CreateUnbounded<JsonElement>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly int _capacity;
    private int _queued;

    internal StreamSink(int capacity) => _capacity = capacity;

    /// <summary>False when the buffer is full (nothing was queued); the caller must then end the stream with an error.</summary>
    internal bool TryOffer(JsonElement frame)
    {
        if (Volatile.Read(ref _queued) >= _capacity) return false;
        Interlocked.Increment(ref _queued);
        if (!_channel.Writer.TryWrite(frame)) Interlocked.Decrement(ref _queued);
        return true;
    }

    /// <summary>Ends the stream: normally (<c>null</c>) or with an error the reader throws after the queued frames.</summary>
    internal void Complete(Exception? error) => _channel.Writer.TryComplete(error);

    internal bool TryRead(out JsonElement frame)
    {
        if (_channel.Reader.TryRead(out frame))
        {
            Interlocked.Decrement(ref _queued);
            return true;
        }
        return false;
    }

    /// <summary>True when a frame is ready, false when the stream ended normally; throws the end error once the queue is empty.</summary>
    internal ValueTask<bool> WaitToReadAsync(CancellationToken ct) => _channel.Reader.WaitToReadAsync(ct);
}

/// <summary>
/// Every response frame of ONE trading WebSocket command, in order (see <see cref="TradingWsClient.RequestStreamAsync"/>).
/// It is <see cref="IAsyncEnumerable{T}"/> (use <c>await foreach</c>, optionally <c>.WithCancellation(ct)</c>) and
/// <see cref="IAsyncDisposable"/>.
/// It can be enumerated ONCE (a second enumeration throws <see cref="InvalidOperationException"/>): the command is
/// already sent and is never replayed. Leaving the loop, cancelling, or disposing releases the registration of the
/// command id; later frames with that id then go to <see cref="TradingWsClient.OnEvent"/>.
/// Cancelling the token given to <see cref="TradingWsClient.RequestStreamAsync"/> releases it at once, even if the stream
/// is never enumerated or disposed. A cancelled token is observed before every frame: once it is cancelled,
/// <c>MoveNextAsync</c> throws <see cref="OperationCanceledException"/> and frames still waiting in the buffer are
/// discarded (the consumer chose to stop); they are not redirected to <see cref="TradingWsClient.OnEvent"/>.
/// Dispose it if you stop without cancelling and without enumerating to the end, otherwise the registration lives until
/// the client closes.
/// </summary>
public sealed class TradingWsResponseStream : IAsyncEnumerable<TradingWsResponse>, IAsyncDisposable
{
    private readonly TradingWsClient _client;
    private readonly StreamSink _sink;
    private readonly CancellationToken _lifetime;
    private int _taken;
    private int _released;
    private CancellationTokenRegistration _lifetimeRegistration;

    /// <summary>The id the SDK gave the command (random, safe to log).</summary>
    public string RequestId { get; }

    internal TradingWsResponseStream(TradingWsClient client, string id, StreamSink sink, CancellationToken lifetime)
    {
        _client = client;
        RequestId = id;
        _sink = sink;
        _lifetime = lifetime;
        // Cancelling the caller's token releases the registration without waiting for an enumeration or Dispose.
        if (lifetime.CanBeCanceled)
        {
            _lifetimeRegistration = lifetime.Register(static state => ((TradingWsResponseStream)state!).Release(), this);
            // Released while Register ran (token already cancelled): the field was not set yet, drop the registration now.
            if (Volatile.Read(ref _released) == 1) _lifetimeRegistration.Dispose();
        }
    }

    public IAsyncEnumerator<TradingWsResponse> GetAsyncEnumerator(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _taken, 1) == 1)
            throw new InvalidOperationException("a trading WebSocket response stream can be enumerated only once (the command is never replayed)");
        return ReadAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);
    }

    private async IAsyncEnumerable<TradingWsResponse> ReadAsync([EnumeratorCancellation] CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime, ct);
        try
        {
            var first = true;
            while (true)
            {
                // Observed before every frame, also while frames are buffered (the token of RequestStreamAsync and of the enumerator).
                ct.ThrowIfCancellationRequested();
                _lifetime.ThrowIfCancellationRequested();
                if (!_sink.TryRead(out var frame))
                {
                    if (!await WaitAsync(first, linked.Token).ConfigureAwait(false))
                    {
                        // The stream was completed by a cancel that released it first: still report the cancel.
                        ct.ThrowIfCancellationRequested();
                        _lifetime.ThrowIfCancellationRequested();
                        yield break;
                    }
                    if (!_sink.TryRead(out frame)) continue;
                }
                first = false;
                yield return _client.ToResponse(frame);
            }
        }
        finally
        {
            Release();
        }
    }

    // Only the wait for the FIRST frame has a timeout (the request timeout, like RequestAsync): after that the stream
    // is open-ended and ends by cancellation, Dispose, an error frame, or the connection closing.
    private async Task<bool> WaitAsync(bool first, CancellationToken token)
    {
        if (!first) return await _sink.WaitToReadAsync(token).ConfigureAwait(false);
        using var timer = new CancellationTokenSource(_client.FirstFrameTimeoutMs);
        using var both = CancellationTokenSource.CreateLinkedTokenSource(token, timer.Token);
        try
        {
            return await _sink.WaitToReadAsync(both.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timer.IsCancellationRequested && !token.IsCancellationRequested)
        {
            throw new WebSocketException("timed out waiting for a response (not retried)");
        }
    }

    private void Release()
    {
        if (Interlocked.Exchange(ref _released, 1) == 1) return;
        _lifetimeRegistration.Dispose();
        _client.ReleaseStream(RequestId, _sink);
        _sink.Complete(null);
    }

    /// <summary>Stops routing frames to this stream; an enumeration in progress ends normally. Safe to call more than once.</summary>
    public ValueTask DisposeAsync()
    {
        Release();
        return ValueTask.CompletedTask;
    }
}
