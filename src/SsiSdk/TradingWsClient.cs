using System.Collections.Concurrent;
using System.Text.Json;
using SsiSdk.Internal;
using SsiSdk.Transport;

namespace SsiSdk;

/// <summary>Knobs of the trading WebSocket client.</summary>
public sealed class TradingWsOptions
{
    /// <summary>Milliseconds a command waits for its first response frame. Null takes <c>Config.TimeoutMs</c> (10000 when unset).</summary>
    public int? RequestTimeoutMs { get; set; }

    /// <summary>
    /// "auto" (the default: signs in hex, the form the server verifies), "hex" or "base64". No mode resends a command:
    /// a refused signature (401006/401008/401013) is thrown to the caller at once.
    /// </summary>
    public string SignatureEncoding { get; set; } = "auto";

    /// <summary>The server accepts the socket and may refuse it right after; wait this many milliseconds for that frame.</summary>
    public int HandshakeGraceMs { get; set; } = 500;

    /// <summary>At remaining == 0, hold the next command until the quota resets (capped by <see cref="MaxRateLimitWaitMs"/>).</summary>
    public bool RespectRateLimit { get; set; } = true;

    /// <summary>Upper bound, in milliseconds, of the hold applied when the quota is exhausted.</summary>
    public int MaxRateLimitWaitMs { get; set; } = 2000;

    /// <summary>
    /// Most frames a <see cref="TradingWsClient.RequestStreamAsync"/> stream queues while its consumer is slow (1 to 65536).
    /// When it is full the stream ends with an error; no frame is dropped silently.
    /// </summary>
    public int StreamBufferSize { get; set; } = 256;

    /// <summary>Keep-alive PING_PONG interval in milliseconds; null or zero turns it off.</summary>
    public int? PingIntervalMs { get; set; } = 30_000;

    /// <summary>Null takes <c>Config.UserAgent</c>.</summary>
    public string? UserAgent { get; set; }

    internal TradingWsOptions Clone() => (TradingWsOptions)MemberwiseClone();
}

/// <summary>
/// Client for the trading WebSocket (<c>/ws/v3/trading</c>).
/// It does not reconnect: after a drop, create a new one.
/// </summary>
public sealed class TradingWsClient : IAsyncDisposable
{
    private static readonly Logger Log = new("ssi_sdk.trading_ws");

    private readonly Config _config;
    private readonly Func<CancellationToken, Task<string>> _tokenProvider;
    private readonly string? _privateKey;
    private readonly TradingWsOptions _options;
    private readonly WsConnectFn _connect;
    private readonly Func<double> _clock;
    private readonly Func<TimeSpan, CancellationToken, Task> _sleep;
    private readonly bool _auto;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<Outcome>> _pending = new();
    private readonly ConcurrentDictionary<string, StreamSink> _streams = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    private readonly string _encoding;
    private IWsConnection? _ws;
    private CancellationTokenSource? _cts;
    private Task? _reader;
    private Task? _pinger;
    private volatile TradingWsError? _rejection;
    private double _blockedUntil;

    private sealed record Outcome(JsonElement? Frame, TradingWsError? Error, CloseInfo? Close = null);

    // The one subscribe that waits for its ack (see SubscribeWithAckAsync); never more than one at a time.
    private sealed class AckWaiter(string channel)
    {
        public string Channel { get; } = channel;
        public TaskCompletionSource<Outcome> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly SemaphoreSlim _ackGate = new(1, 1);
    private AckWaiter? _ackWaiter;

    private volatile CloseInfo? _lastCloseInfo;

    /// <summary>Handler for frames no command is waiting for: events, acks, later frames of a command.</summary>
    public Action<JsonElement>? OnEvent { get; set; }

    /// <summary>
    /// Called once when the server ends the connection (a close frame, or a drop without one: code 1006); not for a
    /// <see cref="CloseAsync"/> you call yourself. Errors it throws are logged at debug level, never propagated.
    /// The reason is the server's text and not a contract: do not branch on its wording.
    /// </summary>
    public Action<CloseInfo>? OnClose { get; set; }

    /// <summary>The code and reason of the last close the server sent; null before any (and after a new <see cref="ConnectAsync"/>).</summary>
    public CloseInfo? LastCloseInfo => _lastCloseInfo;

    /// <summary>The quota the server reported with the last response.</summary>
    public IReadOnlyDictionary<string, JsonElement> RateLimit { get; private set; } = new Dictionary<string, JsonElement>();

    public TradingWsClient(Config config, Func<CancellationToken, Task<string>> tokenProvider, TradingWsOptions? options = null)
        : this(config, tokenProvider, options, null, null, null) { }

    internal TradingWsClient(
        Config config, Func<CancellationToken, Task<string>> tokenProvider, TradingWsOptions? options,
        WsConnectFn? connect, Func<double>? clock, Func<TimeSpan, CancellationToken, Task>? sleep)
    {
        _config = config;
        _tokenProvider = tokenProvider;
        _privateKey = config.PrivateKey;
        _options = options ?? new TradingWsOptions();
        RequireWss(config.TradingWsUrl);
        if (_options.SignatureEncoding is not ("auto" or "base64" or "hex"))
            throw new ValidationException($"SignatureEncoding must be auto, base64 or hex, got {_options.SignatureEncoding}");
        if (_options.StreamBufferSize is < 1 or > 65536)
            throw new ValidationException($"StreamBufferSize must be between 1 and 65536, got {_options.StreamBufferSize}");
        _auto = _options.SignatureEncoding == "auto";
        _encoding = _auto ? "hex" : _options.SignatureEncoding;
        _connect = connect ?? ClientWebSocketConnection.ConnectAsync;
        _clock = clock ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0);
        _sleep = sleep ?? ((delay, ct) => Task.Delay(delay, ct));
    }

    private static void RequireWss(string url)
    {
        if (!url.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
            throw new WebSocketException($"trading_ws_url must use wss://, got '{Redact.SafeUrl(url)}'");
    }

    public bool IsConnected => _ws is not null && _reader is { IsCompleted: false };

    /// <summary>The refusal the server sent after the upgrade (401/403/429/500), if any.</summary>
    public TradingWsError? Rejection => _rejection;

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        if (_ws is not null) return;
        var token = await _tokenProvider(ct).ConfigureAwait(false);
        _rejection = null;
        _lastCloseInfo = null;
        var headers = new Dictionary<string, string>
        {
            [Constants.HeaderAuthorization] = Constants.AuthSchemeBearer + token,
            [Constants.HeaderUserAgent] = string.IsNullOrWhiteSpace(_options.UserAgent) ? Constants.DefaultUserAgent : _options.UserAgent!,
        };
        var ws = await _connect(new Uri(_config.TradingWsUrl), headers, _config, ct).ConfigureAwait(false);
        _ws = ws;
        _cts = new CancellationTokenSource();
        _reader = Task.Run(() => ReadLoopAsync(ws, _cts.Token));

        // The server accepts the socket (101) and refuses afterwards: give that frame time to show.
        const int stepMs = 50;
        var waitedMs = 0;
        while (waitedMs < _options.HandshakeGraceMs && _rejection is null && !_reader.IsCompleted)
        {
            await _sleep(TimeSpan.FromMilliseconds(stepMs), ct).ConfigureAwait(false);
            waitedMs += stepMs;
        }
        if (_rejection is { } error)
        {
            await CloseAsync().ConfigureAwait(false);
            throw error;
        }
        if (_options.PingIntervalMs is { } intervalMs && intervalMs > 0)
            _pinger = Task.Run(() => PingLoopAsync(TimeSpan.FromMilliseconds(intervalMs), _cts.Token));
    }

    private async Task PingLoopAsync(TimeSpan interval, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await _sleep(interval, ct).ConfigureAwait(false);
                try { await PingAsync(ct).ConfigureAwait(false); }
                catch (WebSocketException) { return; }
            }
        }
        catch (OperationCanceledException) { }
    }

    public async Task CloseAsync()
    {
        var cts = _cts;
        _cts = null;
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
        var ws = _ws;
        _ws = null;
        if (ws is not null)
        {
            try { await ws.CloseAsync().ConfigureAwait(false); }
            catch (Exception ex) { Log.Debug($"Error while closing the trading WebSocket: {ex.GetType().Name}"); }
            await ws.DisposeAsync().ConfigureAwait(false);
        }
        foreach (var task in new[] { _pinger, _reader })
        {
            if (task is null) continue;
            try { await task.WaitAsync(TimeSpan.FromMilliseconds(Constants.WsThreadJoinTimeoutMs)).ConfigureAwait(false); }
            catch (Exception) { /* the reader/pinger end on their own once the socket is gone */ }
        }
        _pinger = null;
        _reader = null;
        FailPending(null);
        cts?.Dispose();
    }

    public async ValueTask DisposeAsync() => await CloseAsync().ConfigureAwait(false);

    private void FailPending(TradingWsError? error, CloseInfo? close = null)
    {
        foreach (var key in _pending.Keys)
            if (_pending.TryRemove(key, out var waiting))
                waiting.TrySetResult(new Outcome(null, error, close));
        Interlocked.Exchange(ref _ackWaiter, null)?.Done.TrySetResult(new Outcome(null, error, close));
        // Open response streams end with the same error (or a WebSocketException with the close code and reason).
        foreach (var key in _streams.Keys)
            if (_streams.TryRemove(key, out var sink))
            {
                var detail = close?.Describe() ?? "";
                sink.Complete(error ?? new WebSocketException(detail.Length == 0
                    ? "connection closed while the response stream was open"
                    : $"connection closed while the response stream was open ({detail})"));
            }
    }

    /// <summary>Record, log and announce the close the server caused, then fail the waiting commands with it. Once per connection.</summary>
    private void NoteClosed(CloseInfo info)
    {
        _lastCloseInfo = info;
        var detail = info.Describe();
        var suffix = detail.Length == 0 ? "" : $" ({detail})";
        if (info.IsNormal) Log.Info($"Trading WebSocket closed{suffix}");
        else Log.Warn($"Trading WebSocket closed{suffix}");

        // Commands first: a slow or failing callback must not leave them hanging.
        FailPending(null, info);

        var handler = OnClose;
        if (handler is null) return;
        try
        {
            handler(info);
        }
        catch (Exception ex)
        {
            Log.Debug($"Error in the OnClose handler: {ex.GetType().Name}");
        }
    }

    private string NewId()
    {
        while (true)
        {
            var id = TradingWsProtocol.NewRequestId();
            if (!_pending.ContainsKey(id) && !_streams.ContainsKey(id)) return id;
        }
    }

    /// <summary>
    /// Sends one command and returns its first response frame (the ack). A command is never retried or resent, in any
    /// <see cref="TradingWsOptions.SignatureEncoding"/>: a refused signature (401006/401008/401013) is thrown at once as
    /// the <see cref="TradingWsError"/> with the server's code.
    /// </summary>
    public Task<TradingWsResponse> RequestAsync(string method, object? parameters, CancellationToken ct = default) =>
        RequestOnceAsync(method, parameters, ct);

    /// <summary>Commands and response streams still registered; 0 when nothing is waiting (for tests).</summary>
    internal int PendingCount => _pending.Count + _streams.Count;

    internal int FirstFrameTimeoutMs => _options.RequestTimeoutMs ?? 10_000;

    internal void ReleaseStream(string id, StreamSink sink) =>
        _streams.TryRemove(new KeyValuePair<string, StreamSink>(id, sink));

    internal TradingWsResponse ToResponse(JsonElement frame)
    {
        var response = TradingWsResponse.FromFrame(TradingWsProtocol.Unwrap(frame, SignatureHint));
        NoteRateLimit(response.RateLimit);
        return response;
    }

    /// <summary>
    /// Sends one command and returns a stream of EVERY response frame carrying its id (the ack and the later ones),
    /// where <see cref="RequestAsync"/> returns only the first. The command is sent before this returns; it is never
    /// retried or replayed (a refused signature ends the stream with the <see cref="TradingWsError"/>), and the stream
    /// can be enumerated once.
    /// The stream has no end of its own: it ends when you leave the <c>await foreach</c> or cancel
    /// (<paramref name="ct"/> here, or <c>.WithCancellation</c>), when you dispose it, when a frame is an error frame
    /// (the <see cref="TradingWsError"/> is thrown), or when the connection closes or is refused (a
    /// <see cref="WebSocketException"/> with the close code and reason). Only the wait for the first frame times out
    /// (<see cref="TradingWsOptions.RequestTimeoutMs"/>, then <see cref="WebSocketException"/>).
    /// Frames queue up to <see cref="TradingWsOptions.StreamBufferSize"/>; beyond that the stream delivers what it holds and
    /// then throws a <see cref="WebSocketException"/>: nothing is dropped silently (the frame that did not fit, and later ones with that id,
    /// go to <see cref="OnEvent"/>). Frames with other ids never reach it.
    /// </summary>
    public async Task<TradingWsResponseStream> RequestStreamAsync(string method, object? parameters, CancellationToken ct = default)
    {
        if (_rejection is { } rejected) throw rejected;
        var ws = _ws ?? throw new WebSocketException("not connected");

        if (_options.RespectRateLimit && _blockedUntil > _clock())
            await _sleep(TimeSpan.FromSeconds(_blockedUntil - _clock()), ct).ConfigureAwait(false);

        var id = NewId();
        var raw = TradingWsProtocol.BuildCommand(
            method, parameters, _privateKey, id, (long)(_clock() * 1000), _encoding);
        var sink = new StreamSink(_options.StreamBufferSize);
        _streams[id] = sink;
        try
        {
            await SendTextAsync(ws, raw, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _streams.TryRemove(id, out _);
            if (ex is OperationCanceledException) throw;
            throw new WebSocketException($"failed to send {method}: {ex.GetType().Name}");
        }
        return new TradingWsResponseStream(this, id, sink, ct);
    }

    // Words the error of a refused signature (see TradingWsProtocol.Unwrap); "auto" signs in hex.
    private string SignatureHint => _auto ? "auto" : _encoding;

    private async Task<TradingWsResponse> RequestOnceAsync(string method, object? parameters, CancellationToken ct)
    {
        if (_rejection is { } rejected) throw rejected;
        var ws = _ws ?? throw new WebSocketException("not connected");

        if (_options.RespectRateLimit && _blockedUntil > _clock())
            await _sleep(TimeSpan.FromSeconds(_blockedUntil - _clock()), ct).ConfigureAwait(false);

        var id = NewId();
        var raw = TradingWsProtocol.BuildCommand(
            method, parameters, _privateKey, id, (long)(_clock() * 1000), _encoding);
        var waiting = new TaskCompletionSource<Outcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = waiting;
        // One try/finally from the registration on: the entry is removed on EVERY way out (response, error, timeout,
        // cancel while waiting for the send lock or for the response, send failure).
        try
        {
            try
            {
                await SendTextAsync(ws, raw, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new WebSocketException($"failed to send {method}: {ex.GetType().Name}");
            }

            var outcome = await waiting.Task.WaitAsync(TimeSpan.FromMilliseconds(_options.RequestTimeoutMs ?? 10_000), ct).ConfigureAwait(false);
            if (outcome.Error is not null) throw outcome.Error;
            if (outcome.Frame is not { } frame)
            {
                var detail = outcome.Close?.Describe() ?? "";
                throw new WebSocketException(detail.Length == 0
                    ? "connection closed before the response arrived"
                    : $"connection closed before the response arrived ({detail})");
            }
            var response = TradingWsResponse.FromFrame(TradingWsProtocol.Unwrap(frame, SignatureHint));
            NoteRateLimit(response.RateLimit);
            return response;
        }
        catch (TimeoutException)
        {
            throw new WebSocketException("timed out waiting for a response (not retried)");
        }
        finally
        {
            _pending.TryRemove(new KeyValuePair<string, TaskCompletionSource<Outcome>>(id, waiting));
        }
    }

    private void NoteRateLimit(IReadOnlyDictionary<string, JsonElement> rateLimit)
    {
        if (rateLimit.Count == 0) return;
        RateLimit = rateLimit;
        if (rateLimit.TryGetValue("remaining", out var remaining)
            && remaining.ValueKind == JsonValueKind.Number && remaining.TryGetDouble(out var left) && left == 0)
        {
            var resetMs = rateLimit.TryGetValue("resetMs", out var r) && r.ValueKind == JsonValueKind.Number && r.TryGetDouble(out var ms) ? ms : 0;
            var wait = Math.Min(resetMs / 1000.0, _options.MaxRateLimitWaitMs / 1000.0);
            _blockedUntil = _clock() + wait;
        }
    }

    /// <summary>Sends a subscription frame (no id, so the server treats it as a subscription).</summary>
    public Task SubscribeAsync(string channel, IEnumerable<string> topics, CancellationToken ct = default) =>
        SendFrameAsync("SUBSCRIBE", channel, topics, ct);

    public Task UnsubscribeAsync(string channel, IEnumerable<string> topics, CancellationToken ct = default) =>
        SendFrameAsync("UNSUBSCRIBE", channel, topics, ct);

    /// <summary>
    /// Sends SUBSCRIBE and WAITS for the server's ack, then returns it as a <see cref="SubscribeAckResult"/>
    /// (<see cref="SubscribeAsync"/> does not wait and stays as it was).
    /// <para>
    /// The ack has no <c>id</c>, so it is matched by method (<c>SUBSCRIBE</c>) and channel (both ignoring case, like the
    /// server) among frames without an <c>id</c>; a matching ack is consumed and does not reach <see cref="OnEvent"/>.
    /// Calls run one after the other (one gate per client): a failure, timeout or cancel of one never blocks the next,
    /// and the gate is not held while any callback of yours runs. Not retried; a subscribe is not a trade.
    /// </para>
    /// <para>
    /// Errors: <see cref="ValidationException"/> before anything is sent (empty channel, no or empty topic, timeout not
    /// above 0); <see cref="TradingWsError"/> (code <c>SUBSCRIBE_ERROR</c>) when the ack status is <c>error</c> or is
    /// neither <c>ok</c> nor <c>error</c>; <see cref="WebSocketException"/> when no ack arrives within
    /// <paramref name="timeoutMs"/> (default: <see cref="TradingWsOptions.RequestTimeoutMs"/>, counted from the send),
    /// when the send fails, or when the connection closes while waiting (with the close code and reason when the server
    /// sent them); <see cref="OperationCanceledException"/> when <paramref name="ct"/> is cancelled, also while queued.
    /// A partial refusal is still status <c>ok</c>: see <see cref="SubscribeAckResult.Partial"/> and <see cref="SubscribeAckResult.Rejected"/>.
    /// </para>
    /// <para>
    /// LIMIT (accepted): the ack has no id, so it cannot be tied to one call. If a call times out, its ack may still
    /// arrive later and be taken for the ack of the NEXT subscribe on the same channel. After a timeout, wait and check the
    /// state before subscribing again on that channel. A plain <see cref="SubscribeAsync"/> sent at the same time on that
    /// channel can also produce an ack that a waiting call takes as its own.
    /// </para>
    /// <para>
    /// The result is based on the TEXT of the server's ack: only a COUNT is known for <c>Rejected</c>, and for the other
    /// categories the SDK counts the names the server lists and drops them. Topic names (account numbers) never appear
    /// in the result, in an error or in a log line.
    /// </para>
    /// </summary>
    public async Task<SubscribeAckResult> SubscribeWithAckAsync(
        string channel, IEnumerable<string> topics, int? timeoutMs = null, CancellationToken ct = default)
    {
        Validate.RequireNonEmpty(channel, "channel");
        ArgumentNullException.ThrowIfNull(topics);
        var list = topics.ToList();
        if (list.Count == 0 || list.Any(string.IsNullOrWhiteSpace))
            throw new ValidationException("topics must be a non-empty list of non-empty names");
        var waitMs = timeoutMs ?? FirstFrameTimeoutMs;
        if (waitMs <= 0) throw new ValidationException("timeoutMs must be greater than 0");

        await _ackGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await SubscribeAckOnceAsync(channel, list, waitMs, ct).ConfigureAwait(false);
        }
        finally
        {
            _ackGate.Release();
        }
    }

    private async Task<SubscribeAckResult> SubscribeAckOnceAsync(string channel, List<string> topics, int waitMs, CancellationToken ct)
    {
        if (_rejection is { } rejected) throw rejected;
        var ws = _ws ?? throw new WebSocketException("not connected");

        var waiter = new AckWaiter(channel);
        Volatile.Write(ref _ackWaiter, waiter);
        // From the registration on, the waiter is removed on EVERY way out (ack, error, timeout, cancel, send failure, close).
        try
        {
            // Checked after the registration: a close that happened before it would not reach the waiter.
            if (!IsConnected) throw new WebSocketException(ClosedBeforeAck());
            var text = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["method"] = "SUBSCRIBE",
                ["channel"] = channel,
                ["topics"] = topics,
            });
            await SendFrameTextAsync(ws, text, ct).ConfigureAwait(false);

            Outcome outcome;
            try
            {
                outcome = await waiter.Done.Task.WaitAsync(TimeSpan.FromMilliseconds(waitMs), ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                Log.Warn("Timed out waiting for the subscribe ack (not retried)");
                throw new WebSocketException("timed out waiting for the subscribe ack (not retried)");
            }
            if (outcome.Error is not null) throw outcome.Error;
            if (outcome.Frame is not { } frame)
            {
                var detail = outcome.Close?.Describe() ?? "";
                throw new WebSocketException(detail.Length == 0
                    ? "connection closed before the subscribe ack arrived"
                    : $"connection closed before the subscribe ack arrived ({detail})");
            }

            var result = SubscribeAckParser.FromFrame(frame);
            LogAck(result);
            if (result.Status == SubscribeAckParser.UnknownStatus)
                throw new TradingWsError(0, "SUBSCRIBE_ERROR", "the subscribe ack had an unknown status");
            if (result.Status == "error")
                throw new TradingWsError(0, "SUBSCRIBE_ERROR", result.Message.Length == 0 ? "subscribe refused by the server" : result.Message);
            return result;
        }
        finally
        {
            Interlocked.CompareExchange(ref _ackWaiter, null, waiter);
        }
    }

    private string ClosedBeforeAck()
    {
        var detail = _lastCloseInfo?.Describe() ?? "";
        return detail.Length == 0
            ? "connection closed before the subscribe ack arrived"
            : $"connection closed before the subscribe ack arrived ({detail})";
    }

    // Only fixed words and numbers: never the server text, never a topic name.
    private static void LogAck(SubscribeAckResult result)
    {
        if (result.Rejected.Count > 0)
            Log.Warn("Subscribe ack refused some topics: " + string.Join(", ", result.Rejected.Select(item =>
                item.Count is null ? item.Category : $"{item.Category} x{item.Count.Value}")));
        if (result.Unparsed)
            Log.Warn("Part of a subscribe ack was not recognised and was dropped");
    }

    // JsonElement.GetString() throws InvalidOperationException for a JSON string with a lone surrogate escape (\ud800).
    // These readers run in the reader loop, where an exception would kill the connection: FAIL CLOSED instead.
    private static bool IsUndecodable(Exception ex) => ex is InvalidOperationException or ArgumentException or FormatException;

    private const string UndecodableRejectionText = "rejection frame could not be decoded";

    private static bool IsSubscribeFrame(JsonElement frame)
    {
        try
        {
            return frame.TryGetProperty("method", out var method) && method.ValueKind == JsonValueKind.String
                && string.Equals(method.GetString(), "SUBSCRIBE", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (IsUndecodable(ex)) { return false; }
    }

    private static TradingWsError SafeSubscribeRejection(JsonElement frame)
    {
        try
        {
            var status = 0;
            if (frame.TryGetProperty("code", out var c))
            {
                if (c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var n)) status = n;
                else if (c.ValueKind == JsonValueKind.String && int.TryParse(c.GetString(), out var m)) status = m;
            }
            return new TradingWsError(
                status, SubscribeAckParser.RejectionCode(TradingWsResponse.StringOf(frame, "code")), SubscribeAckParser.RejectionText(frame));
        }
        catch (Exception ex) when (IsUndecodable(ex))
        {
            return new TradingWsError(0, "REJECTED", UndecodableRejectionText);
        }
    }

    // The plain refusal frame {code,msg}: unchanged for valid strings; only the string read is guarded.
    private static TradingWsError PlainRejection(JsonElement frame)
    {
        try { return TradingWsProtocol.RejectionError(frame); }
        catch (Exception ex) when (IsUndecodable(ex)) { return new TradingWsError(0, "REJECTED", UndecodableRejectionText); }
    }

    // The string "id" of a frame, or null when there is none or it cannot be decoded (lone surrogate escape): FAIL CLOSED,
    // an undecodable id matches no pending request and no stream, so the frame goes to OnEvent like a frame with a
    // non-string id. The reader never dies on it and no close is reported.
    private static string? SafeFrameId(JsonElement frame)
    {
        try
        {
            return frame.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : null;
        }
        catch (Exception ex) when (IsUndecodable(ex)) { return null; }
    }

    // The waiting subscribe, when this frame (no id) is an ack for it: same method and channel, ignoring case.
    private AckWaiter? TakeAckWaiter(JsonElement frame)
    {
        var waiter = Volatile.Read(ref _ackWaiter);
        if (waiter is null) return null;
        if (!IsSubscribeFrame(frame)) return null;
        try
        {
            if (!frame.TryGetProperty("channel", out var channel) || channel.ValueKind != JsonValueKind.String
                || !string.Equals(channel.GetString(), waiter.Channel, StringComparison.OrdinalIgnoreCase))
                return null;
        }
        catch (Exception ex) when (IsUndecodable(ex)) { return null; }
        return ReferenceEquals(Interlocked.CompareExchange(ref _ackWaiter, null, waiter), waiter) ? waiter : null;
    }

    /// <summary>Sends PING_PONG; the ack arrives on <see cref="OnEvent"/>.</summary>
    public async Task PingAsync(CancellationToken ct = default)
    {
        var ws = _ws ?? throw new WebSocketException("not connected");
        await SendFrameTextAsync(ws, "{\"method\":\"PING_PONG\"}", ct).ConfigureAwait(false);
    }

    private async Task SendFrameAsync(string method, string channel, IEnumerable<string> topics, CancellationToken ct)
    {
        var ws = _ws ?? throw new WebSocketException("not connected");
        var text = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["method"] = method,
            ["channel"] = channel,
            ["topics"] = topics.ToList(),
        });
        await SendFrameTextAsync(ws, text, ct).ConfigureAwait(false);
    }

    private async Task SendFrameTextAsync(IWsConnection ws, string text, CancellationToken ct)
    {
        try { await SendTextAsync(ws, text, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new WebSocketException($"failed to send: {ex.GetType().Name}");
        }
    }

    private async Task SendTextAsync(IWsConnection ws, string text, CancellationToken ct)
    {
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try { await ws.SendAsync(text, ct).ConfigureAwait(false); }
        finally { _sendLock.Release(); }
    }

    // True when the stream took the frame. When its buffer is full the stream ends with an error (after the frames it
    // holds) and the frame goes to OnEvent like every later frame of that id: nothing is dropped silently.
    private bool OfferToStream(string id, StreamSink sink, JsonElement frame)
    {
        if (sink.TryOffer(frame)) return true;
        _streams.TryRemove(new KeyValuePair<string, StreamSink>(id, sink));
        sink.Complete(new WebSocketException(
            $"the response stream buffer is full ({_options.StreamBufferSize} frames): the consumer is too slow, the stream was ended"));
        Log.Warn("A trading WebSocket response stream buffer is full; the stream was ended");
        return false;
    }

    private async Task ReadLoopAsync(IWsConnection ws, CancellationToken ct)
    {
        CloseInfo? closed = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var text = await ws.ReceiveAsync(ct).ConfigureAwait(false);
                if (text is null)
                {
                    // A transport may answer our own close with a close frame instead of cancelling the receive: that is
                    // not the server closing, so nothing is reported (same rule as the exception path below).
                    if (!ct.IsCancellationRequested) closed = ws.CloseInfo ?? new CloseInfo(0);
                    break;
                }
                if (TradingWsProtocol.Decode(text) is not { } frame)
                {
                    Log.Warn($"Dropped a non-JSON trading frame ({text.Length} chars)");
                    continue;
                }
                if (TradingWsProtocol.IsRejection(frame))
                {
                    // A subscribe ack that also carries a code goes this way: its text may name topics, so it is rebuilt
                    // by the same rule as an ack message instead of being copied.
                    _rejection = IsSubscribeFrame(frame) ? SafeSubscribeRejection(frame) : PlainRejection(frame);
                    FailPending(_rejection);
                    continue;
                }
                if (!frame.TryGetProperty("id", out _) && TakeAckWaiter(frame) is { } ackWaiter)
                {
                    ackWaiter.Done.TrySetResult(new Outcome(frame, null));
                    continue;
                }
                var id = SafeFrameId(frame);
                if (id is not null && _pending.TryRemove(id, out var waiting))
                {
                    waiting.TrySetResult(new Outcome(frame, null));
                }
                else if (id is not null && _streams.TryGetValue(id, out var sink) && OfferToStream(id, sink, frame))
                {
                    // queued for the response stream
                }
                else if (OnEvent is { } handler)
                {
                    try { handler(frame); }
                    catch (Exception ex) { Log.Error($"Error in the OnEvent handler: {ex.GetType().Name}"); }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Debug($"Trading WebSocket reader ended: {ex.GetType().Name}");
            // No close frame arrived: the socket dropped. Only the server's side counts; a local close is not reported.
            if (!ct.IsCancellationRequested) closed = new CloseInfo(CloseInfo.AbnormalClosure);
        }
        finally
        {
            if (closed is not null) NoteClosed(closed);
            FailPending(null);
        }
    }
}
