using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Text.Json;
using SsiSdk.Internal;

namespace SsiSdk.Transport;

/// <summary>
/// Supervised streaming socket: opens with a fresh token each time, re-sends the subscriptions after a
/// reconnect, backs off with jitter, re-opens before the token expires, and stops on errors retrying cannot fix.
/// </summary>
internal sealed partial class WebSocketClient : IDisposable
{
    public delegate void MessageHandler(JsonElement message);

    private static readonly Logger Log = new("ssi_sdk.transport.websocket");

    private readonly Config _config;
    private readonly Func<bool, CancellationToken, Task<string?>>? _tokenProvider;
    private readonly Func<double>? _expiryProvider;
    private readonly bool _autoReconnect;
    private readonly WsConnectFn _connectFn;
    private readonly Func<TimeSpan, CancellationToken, Task> _sleep;
    private readonly Func<double> _random;
    private readonly Func<double> _clock;
    private readonly Func<double> _monotonic;

    private readonly object _lock = new();
    private readonly object _handlerLock = new();
    private readonly Dictionary<string, List<MessageHandler>> _handlers = new(StringComparer.OrdinalIgnoreCase);
    private readonly SubscriptionBook _book = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    private IWsConnection? _connection;
    private Task? _supervisor;
    private CancellationTokenSource? _supervisorCts;
    private string? _token;
    private volatile bool _closing;
    private JsonElement? _rejection;
    private TaskCompletionSource _rejected = NewSignal();
    private Exception? _lastError;
    private int _reconnectCount;

    /// <summary>Called on every connection state change; errors it throws are logged, never propagated.</summary>
    public Action<ConnectionEvent>? OnState { get; set; }

    /// <summary>
    /// Called once each time a connection ends on the peer's side (a close frame, or a drop without one: code 1006);
    /// not for a close the SDK starts itself (disconnect, token refresh). Errors it throws are logged, never propagated.
    /// </summary>
    public Action<CloseInfo>? OnClose { get; set; }

    private volatile CloseInfo? _lastCloseInfo;

    /// <summary>The code and reason of the last close seen from the peer; null before any (and after a new <see cref="ConnectAsync"/>).</summary>
    public CloseInfo? LastCloseInfo => _lastCloseInfo;

    public WebSocketClient(
        Config config,
        Func<bool, CancellationToken, Task<string?>>? tokenProvider = null,
        Func<double>? expiryProvider = null,
        bool? autoReconnect = null,
        WsConnectFn? connectFn = null,
        Func<TimeSpan, CancellationToken, Task>? sleepFn = null,
        Func<double>? randomFn = null,
        Func<double>? clock = null)
    {
        _config = config;
        _tokenProvider = tokenProvider;
        _expiryProvider = expiryProvider;
        _autoReconnect = autoReconnect ?? config.AutoReconnect;
        _connectFn = connectFn ?? ClientWebSocketConnection.ConnectAsync;
        _sleep = sleepFn ?? ((delay, ct) => Task.Delay(delay, ct));
        _random = randomFn ?? Random.Shared.NextDouble;
        _clock = clock ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0);
        // Spacing between proactive refreshes is measured on a clock that never jumps (Stopwatch), not on the wall clock.
        // An injected clock (tests) is used for both, so a fake timeline stays consistent.
        _monotonic = clock ?? (() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Static token, used when no token provider was given.</summary>
    public void SetToken(string token)
    {
        lock (_lock) _token = token;
    }

    /// <summary>The error that ended the supervisor (a connection that could not be recovered).</summary>
    public Exception? LastError => _lastError;

    /// <summary>How many times the socket was re-opened after the first connect.</summary>
    public int ReconnectCount => Volatile.Read(ref _reconnectCount);

    public bool IsConnected
    {
        get
        {
            lock (_lock) return _connection is not null && _supervisor is { IsCompleted: false };
        }
    }

    private void Emit(string state, Exception? error = null)
    {
        var handler = OnState;
        if (handler is null) return;
        try
        {
            handler(new ConnectionEvent(state, ReconnectCount, error));
        }
        catch (Exception ex)
        {
            Log.Error($"Error in the OnConnection handler: {ex.GetType().Name}");
        }
    }

    /// <summary>Open the socket and keep it open. Returns once the first connection is up.</summary>
    public async Task ConnectAsync(CancellationToken ct = default)
    {
        TaskCompletionSource ready;
        lock (_lock)
        {
            if (_supervisor is { IsCompleted: false }) return;
            RequireWss(_config.StreamingUrl);
            _closing = false;
            _lastError = null;
            _lastCloseInfo = null;
            ready = NewSignal();
            _supervisorCts = new CancellationTokenSource();
            var token = _supervisorCts.Token;
            _supervisor = Task.Run(() => SuperviseAsync(ready, token), CancellationToken.None);
        }

        try
        {
            await ready.Task.WaitAsync(ct);
        }
        catch
        {
            await DisconnectAsync();
            throw;
        }
    }

    /// <summary>Stop the supervisor, close the socket and forget the subscriptions.</summary>
    public async Task DisconnectAsync()
    {
        _closing = true;
        Task? supervisor;
        CancellationTokenSource? cts;
        lock (_lock)
        {
            supervisor = _supervisor;
            cts = _supervisorCts;
            _supervisor = null;
            _supervisorCts = null;
        }

        if (cts is not null)
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
        }
        if (supervisor is not null)
        {
            try { await supervisor; } catch { /* the supervisor reports its own failure */ }
        }
        cts?.Dispose();
        await CloseConnectionAsync();
        _book.Clear();
        Log.Info("WebSocket disconnected");
    }

    public void Disconnect() => Task.Run(DisconnectAsync).GetAwaiter().GetResult();

    /// <summary>Register the one handler for a route (a channel name, or an "@" route); null removes it.</summary>
    public void On(string channel, MessageHandler? handler)
    {
        lock (_handlerLock)
        {
            if (handler is null) _handlers.Remove(channel);
            else _handlers[channel] = [handler];
        }
    }

    public void Off(string channel, MessageHandler? handler = null)
    {
        lock (_handlerLock)
        {
            if (!_handlers.TryGetValue(channel, out var list)) return;
            if (handler is null) _handlers.Remove(channel);
            else list.RemoveAll(h => h == handler);
        }
    }

    public async Task SendAsync(WsRequest request, CancellationToken ct = default)
    {
        var connection = _connection ?? throw new WebSocketException("Not connected. Call ConnectAsync() first.");
        try
        {
            foreach (var part in request.Split())
                await SendFrameAsync(connection, part.ToJson(), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new WebSocketException($"Failed to send message: {ex.GetType().Name}", ex);
        }
        _book.Record(request);
    }

    private async Task SendFrameAsync(IWsConnection connection, string text, CancellationToken ct)
    {
        await _sendLock.WaitAsync(ct);
        try
        {
            await connection.SendAsync(text, ct);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public async Task WaitAsync(int? timeoutMs = null)
    {
        Task? task;
        lock (_lock) task = _supervisor;
        if (task is null) return;
        try
        {
            if (timeoutMs is null) await task;
            else await task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs.Value));
        }
        catch
        {
            // timeout or supervisor failure: LastError holds the failure
        }
    }

    // ── supervisor ───────────────────────────────────────────

    private static void RequireWss(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !string.Equals(uri.Scheme, "wss", StringComparison.OrdinalIgnoreCase))
            throw new WebSocketException($"streaming_url must use wss://, got '{Redact.SafeUrl(url)}'");
    }

    /// <summary>403 (missing scope) is a <see cref="ForbiddenException"/>, like REST; any other status stays a plain AuthenticationException.</summary>
    private static AuthenticationException AuthError(int status)
    {
        var message = $"WebSocket authentication failed after refreshing the token ({status})";
        return status == 403
            ? new ForbiddenException(message, status.ToString(), status)
            : new AuthenticationException(message, status.ToString(), status);
    }

    /// <summary>The status of an Auth refusal frame: 403 stays 403, anything else (401) reports 401.</summary>
    private static int RejectionStatus(JsonElement? rejection)
    {
        if (rejection is { } frame
            && int.TryParse(Converter.ToStr(Converter.GetProp(frame, "code")).Trim(), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var code)
            && code == 403)
            return 403;
        return 401;
    }

    [GeneratedRegex(@"status code '(\d{3})'|HTTP (\d{3})")]
    private static partial Regex StatusRegex();

    internal static int? HandshakeStatus(Exception error)
    {
        if (error is HandshakeException h) return h.Status;
        var m = StatusRegex().Match(error.Message);
        if (!m.Success) return null;
        return int.Parse(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
    }

    private async Task<string?> CurrentTokenAsync(bool forceRefresh, CancellationToken ct)
    {
        if (_tokenProvider is null)
        {
            lock (_lock) return _token;
        }
        return await _tokenProvider(forceRefresh, ct);
    }

    private async Task<IWsConnection> OpenAsync(bool forceRefresh, CancellationToken ct)
    {
        var token = await CurrentTokenAsync(forceRefresh, ct);
        var headers = new Dictionary<string, string>
        {
            [Constants.HeaderContentType] = Constants.ContentTypeJson,
            [Constants.HeaderAccept] = Constants.ContentTypeJson,
        };
        if (!string.IsNullOrEmpty(token)) headers[Constants.HeaderAuthorization] = Constants.AuthSchemeBearer + token;

        Log.Debug($"Connecting to WebSocket {Redact.SafeUrl(_config.StreamingUrl)}");
        var connection = await _connectFn(new Uri(_config.StreamingUrl), headers, _config, ct);
        lock (_lock)
        {
            _connection = connection;
            _rejection = null;
            _rejected = NewSignal();
        }
        Log.Info($"WebSocket connected to {Redact.SafeUrl(_config.StreamingUrl)}");
        return connection;
    }

    private async Task CloseConnectionAsync()
    {
        IWsConnection? connection;
        lock (_lock)
        {
            connection = _connection;
            _connection = null;
        }
        if (connection is null) return;
        try { await connection.CloseAsync(); }
        catch (Exception ex) { Log.Debug($"Error while closing the WebSocket: {ex.GetType().Name}"); }
        await connection.DisposeAsync();
    }

    private async Task ResubscribeAsync(IWsConnection connection, CancellationToken ct)
    {
        foreach (var request in _book.Requests())
        {
            foreach (var part in request.Split())
                await SendFrameAsync(connection, part.ToJson(), ct);
        }
    }

    /// <summary>
    /// Serve one connection until it closes, is refused, or the token is due for a refresh. <paramref name="lastRefreshAt"/> is
    /// the <see cref="_monotonic"/> time of the last proactive refresh of this supervisor (null: none yet), used so two proactive
    /// refreshes are at least <see cref="Constants.WsTokenRefreshMinIntervalMs"/> apart.
    /// </summary>
    private async Task<string> ServeAsync(IWsConnection connection, double? lastRefreshAt, CancellationToken ct)
    {
        using var local = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var listen = ListenAsync(connection, local.Token);
        Task rejected;
        lock (_lock) rejected = _rejected.Task;
        var waiting = new List<Task> { listen, rejected };

        var next = Reconnect.NextRefreshWait(_expiryProvider?.Invoke() ?? 0, _clock());
        Task? refresh = null;
        if (next is { } first)
        {
            // The expiry can still be past (or inside the lead) right after a refresh: server did not extend it, or the local
            // clock runs ahead. Wait out the rest of the minimum interval (socket kept open) instead of refreshing in a tight loop.
            // Only the first wait needs it: a 24 h step is far longer than the interval.
            var spaced = Reconnect.ApplyRefreshSpacing(first, Reconnect.RefreshSpacingWait(lastRefreshAt, _monotonic()));
            if (spaced.Wait > first.Wait)
                Log.Warn($"Token refresh is due again too soon after the last one; waiting {spaced.Wait:F1}s before refreshing");
            refresh = WaitForRefreshAsync(spaced, local.Token);
            waiting.Add(refresh);
        }

        try
        {
            await Task.WhenAny(waiting);
            string reason;
            if (listen.IsCompleted) reason = "closed";
            else if (rejected.IsCompleted) reason = "rejected";
            else reason = "refresh";
            bool hasRejection;
            lock (_lock) hasRejection = _rejection is not null;
            // A refusal frame is followed by a close; report the cause, not the symptom.
            return reason == "closed" && hasRejection ? "rejected" : reason;
        }
        finally
        {
            local.Cancel();
            // `rejected` is a signal only a server refusal completes; awaiting it here would hang every normal exit.
            foreach (var task in waiting)
            {
                if (ReferenceEquals(task, rejected)) continue;
                try { await task; } catch { /* cancelled */ }
            }
        }
    }

    /// <summary>
    /// Completes when the token should be refreshed. Each wait is at most <see cref="Constants.WsTokenRefreshMaxWaitMs"/> (24 h):
    /// when the refresh is further away it waits 24 h, then reads the expiry and the clock again and computes the remaining time
    /// (no reconnect, no new token). If the expiry has become unknown by then, it waits until the connection ends (no proactive
    /// refresh, like an unknown expiry at the start). A refresh up to 24 h away is one wait, exactly as before.
    /// </summary>
    private async Task WaitForRefreshAsync((double Wait, bool Due) next, CancellationToken ct)
    {
        while (true)
        {
            await _sleep(TimeSpan.FromSeconds(next.Wait), ct);
            if (next.Due) return;
            ct.ThrowIfCancellationRequested();
            if (Reconnect.NextRefreshWait(_expiryProvider?.Invoke() ?? 0, _clock()) is not { } again)
            {
                await Task.Delay(Timeout.Infinite, ct);
                return;
            }
            next = again;
        }
    }

    private void Fail(Exception error, TaskCompletionSource? ready)
    {
        _lastError = error;
        Log.Error($"WebSocket stopped: {error.GetType().Name}");
        Emit(ConnectionState.Failed, error);
        ready?.TrySetException(error);
    }

    private double Backoff(int attempt) => Reconnect.BackoffDelay(attempt, _config.RetryDelayMs / 1000.0, jitter: _random());

    /// <summary>
    /// <see cref="Reconnect.ClassifyRejection"/> for the stored refusal frame, but a frame whose "code" is text that cannot be
    /// decoded (a lone surrogate escape such as \ud800 makes GetString() throw) counts as a transient refusal with no Retry-After,
    /// so the supervisor reconnects. Without this the exception left <see cref="SuperviseAsync"/> and the stream died silently.
    /// (A "retryAfter" / "retry_after" that cannot be decoded is already ignored inside ClassifyRejection, so the kind read from
    /// "code" stands: 401/403 still refresh once then fail, 429 still waits the RateLimitWait floor.)
    /// Only the <see cref="IsUndecodable"/> exceptions are caught (never cancellation); the log has the exception type only, never
    /// the frame. An Auth result means "code" was decoded, so <see cref="RejectionStatus"/> cannot throw.
    /// </summary>
    private static (RejectionKind Kind, double? RetryAfter) ClassifyRejectionSafe(JsonElement? rejection)
    {
        try
        {
            return Reconnect.ClassifyRejection(rejection);
        }
        catch (Exception ex) when (IsUndecodable(ex))
        {
            Log.Warn($"Refusal frame could not be decoded ({ex.GetType().Name}); treating it as a transient refusal");
            return (RejectionKind.Transient, null);
        }
    }

    private async Task SuperviseAsync(TaskCompletionSource ready, CancellationToken ct)
    {
        TaskCompletionSource? pending = ready;
        var attempt = 0;
        var authRetried = false;
        var forceRefresh = false;
        double? lastProactiveRefreshAt = null; // monotonic time; null until the first proactive refresh of this connect
        try
        {
            while (!_closing && !ct.IsCancellationRequested)
            {
                IWsConnection connection;
                try
                {
                    connection = await OpenAsync(forceRefresh, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (AuthenticationException exc)
                {
                    Fail(exc, pending); // retrying cannot fix this: a new OTP is needed
                    return;
                }
                catch (Exception exc)
                {
                    var status = HandshakeStatus(exc);
                    if (status is 401 or 403)
                    {
                        if (authRetried)
                        {
                            Fail(AuthError(status.Value), pending);
                            return;
                        }
                        authRetried = true;
                        forceRefresh = true;
                        continue;
                    }
                    var wait = status == 429 ? Reconnect.RateLimitWait(null) : Backoff(attempt);
                    attempt++;
                    if (pending is not null && attempt >= Math.Max(1, _config.MaxRetries))
                    {
                        Fail(new WebSocketException(
                            $"Failed to connect to {Redact.SafeUrl(_config.StreamingUrl)} after {attempt} attempts: {exc.GetType().Name}"),
                            pending);
                        return;
                    }
                    Log.Warn($"WebSocket connect attempt {attempt} failed ({exc.GetType().Name}); retrying in {wait:F1}s");
                    await _sleep(TimeSpan.FromSeconds(wait), ct);
                    continue;
                }

                var openedAt = _clock();
                forceRefresh = false;
                try
                {
                    await ResubscribeAsync(connection, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    Log.Warn($"Could not restore subscriptions: {ex.GetType().Name}");
                }

                if (pending is not null)
                {
                    pending.TrySetResult();
                    pending = null;
                    Emit(ConnectionState.Connected);
                }
                else
                {
                    var count = Interlocked.Increment(ref _reconnectCount);
                    Log.Info($"WebSocket reconnected (#{count})");
                    Emit(ConnectionState.Reconnected);
                }

                var reason = await ServeAsync(connection, lastProactiveRefreshAt, ct);
                await CloseConnectionAsync();
                if (_closing || ct.IsCancellationRequested) return;
                Emit(ConnectionState.Disconnected);
                var stable = _clock() - openedAt > Constants.WsStableMs / 1000.0;
                attempt = stable ? 0 : attempt + 1;

                double waitSeconds;
                if (reason == "refresh")
                {
                    forceRefresh = true; // the old token is about to expire: get a new one
                    lastProactiveRefreshAt = _monotonic();
                    continue;
                }
                if (reason == "rejected")
                {
                    JsonElement? rejection;
                    lock (_lock) rejection = _rejection;
                    var (kind, retryAfter) = ClassifyRejectionSafe(rejection);
                    if (kind == RejectionKind.Auth)
                    {
                        if (authRetried)
                        {
                            Fail(AuthError(RejectionStatus(rejection)), null);
                            return;
                        }
                        authRetried = true;
                        forceRefresh = true;
                        continue;
                    }
                    waitSeconds = kind == RejectionKind.RateLimited ? Reconnect.RateLimitWait(retryAfter) : Backoff(attempt);
                }
                else
                {
                    authRetried = false;
                    if (!_autoReconnect) return;
                    waitSeconds = Backoff(attempt);
                }
                Log.Info($"WebSocket closed; reconnecting in {waitSeconds:F1}s");
                await _sleep(TimeSpan.FromSeconds(waitSeconds), ct);
            }
        }
        catch (OperationCanceledException)
        {
            // disconnect requested
        }
        finally
        {
            await CloseConnectionAsync();
            pending?.TrySetCanceled();
        }
    }

    // ── receive ──────────────────────────────────────────────

    /// <summary>Record, log and announce the close the peer caused. Called once per connection (from <see cref="ListenAsync"/>).</summary>
    private void NoteClosed(CloseInfo info)
    {
        _lastCloseInfo = info;
        var detail = info.Describe();
        var suffix = detail.Length == 0 ? "" : $" ({detail})";
        if (info.IsNormal) Log.Info($"WebSocket connection closed{suffix}");
        else Log.Warn($"WebSocket connection closed{suffix}");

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

    // One rule with Reconnect.ClassifyRejection (shared there) and TradingWsClient.IsUndecodable (kept identical on purpose): the
    // exceptions JsonElement.GetString() and the converters throw for text that cannot be decoded. Cancellation and every other
    // error are NOT in this set.
    private static bool IsUndecodable(Exception ex) => Reconnect.IsUndecodable(ex);

    private async Task ListenAsync(IWsConnection connection, CancellationToken ct)
    {
        CloseInfo? closed = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var raw = await connection.ReceiveAsync(ct);
                if (raw is null)
                {
                    // A transport may answer our own close with a close frame instead of cancelling the receive: that is
                    // not the peer closing, so nothing is reported (same rule as the exception path below).
                    if (!_closing && !ct.IsCancellationRequested) closed = connection.CloseInfo ?? new CloseInfo(0);
                    break;
                }
                var message = Dispatch.Decode(raw);
                if (message is null)
                {
                    Log.Warn($"Received non-JSON message ({raw.Length} chars)");
                    continue;
                }
                try
                {
                    var routes = Dispatch.RoutesOf(message.Value);
                    if (routes.Contains(Constants.WsRouteError))
                    {
                        lock (_lock) _rejection = message;
                        _rejected.TrySetResult();
                    }
                    DispatchMessage(message.Value, routes);
                }
                catch (Exception ex) when (IsUndecodable(ex))
                {
                    // FAIL CLOSED: a JSON string with a lone surrogate escape (\ud800) makes GetString() throw. Drop this one
                    // frame and keep reading; an exception here would end the reader and report a 1006 the server never sent.
                    // Length and exception type only: never the frame, the channel or a topic (it can hold an account number).
                    Log.Warn($"Dropped a frame that could not be decoded ({raw.Length} chars, {ex.GetType().Name})");
                    continue;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // serving ended
        }
        catch (Exception ex)
        {
            Log.Error($"WebSocket listen error: {ex.GetType().Name}");
            // No close frame arrived: the socket dropped. Only the peer's side counts; a local stop is not reported.
            if (!ct.IsCancellationRequested) closed = new CloseInfo(CloseInfo.AbnormalClosure);
        }

        if (closed is not null) NoteClosed(closed);
    }

    private void DispatchMessage(JsonElement message, List<string> routes)
    {
        if (Dispatch.AckErrorCategory(message) is { } category)
        {
            Log.Warn($"Server refused a {Converter.ToStr(Converter.GetProp(message, "method"))} request on " +
                     $"{Converter.ToStr(Converter.GetProp(message, "channel"))}: {category}");
        }
        else if (Dispatch.AckPartialRejection(message) is { } partial)
        {
            // Only categories and counts: the server text can hold topic names (order/portfolio topics may carry an account number).
            Log.Warn($"Server partly refused a {Converter.ToStr(Converter.GetProp(message, "method"))} request on " +
                     $"{Converter.ToStr(Converter.GetProp(message, "channel"))}: {partial}");
        }
        foreach (var route in routes)
        {
            MessageHandler[] handlers;
            lock (_handlerLock)
                handlers = _handlers.TryGetValue(route, out var list) ? list.ToArray() : [];
            foreach (var handler in handlers)
            {
                try
                {
                    handler(message);
                }
                catch (Exception ex)
                {
                    Log.Error($"Error in handler for route '{route}': {ex.GetType().Name}");
                }
            }
        }
    }

    public void Dispose() => Disconnect();
}
