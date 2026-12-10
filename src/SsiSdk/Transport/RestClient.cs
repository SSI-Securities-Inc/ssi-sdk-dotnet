using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SsiSdk.Internal;

namespace SsiSdk.Transport;

/// <summary>Rate-limit numbers the server sent on the last response (null when it sent none).</summary>
public sealed record RateLimitInfo(int? Limit, int? Remaining);

internal sealed class RestClient : IDisposable
{
    private static readonly Logger Log = new("ssi_sdk.transport.rest");
    private const string HeaderAcceptLanguage = "Accept-Language";

    private readonly Config _config;
    private readonly RateLimiter _rateLimiter;
    private readonly HttpClient _httpClient;
    private readonly HttpMessageHandler? _injectedHandler;
    private HttpClient? _downloadClient;
    private readonly object _lock = new();
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<double> _jitter;
    private string _authHeader = string.Empty;

    /// <param name="delayFn">Test hook: replaces the real wait between retries. Null uses <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</param>
    /// <param name="jitterFn">Test hook: random value in [0, 1] for the backoff jitter (not a security value). Null uses <see cref="Random.Shared"/>.</param>
    public RestClient(Config config, HttpMessageHandler? handler = null,
        Func<TimeSpan, CancellationToken, Task>? delayFn = null, Func<double>? jitterFn = null)
    {
        _config = config;
        _delay = delayFn ?? Task.Delay;
        _jitter = jitterFn ?? (() => Random.Shared.NextDouble());
        _rateLimiter = new RateLimiter(config.RateLimitPerSecond);
        Logger.SetLevelFromString(config.LogLevel);

        _injectedHandler = handler;
        if (handler is null)
        {
            var h = new HttpClientHandler();
            if (!string.IsNullOrEmpty(config.Proxy))
                h.Proxy = new WebProxy(config.Proxy);
            handler = h;
        }

        _httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri(config.ApiUrl),
            Timeout = TimeSpan.FromMilliseconds(config.TimeoutMs),
        };
        _httpClient.DefaultRequestHeaders.TryAddWithoutValidation(Constants.HeaderAccept, Constants.ContentTypeJson);
        _httpClient.DefaultRequestHeaders.TryAddWithoutValidation(Constants.HeaderUserAgent,
            string.IsNullOrWhiteSpace(config.UserAgent) ? Constants.DefaultUserAgent : config.UserAgent);
        if (config.AcceptLanguage is { Length: > 0 } language)
            _httpClient.DefaultRequestHeaders.TryAddWithoutValidation(HeaderAcceptLanguage, language);
    }

    public Config Config => _config;

    /// <summary>Limit and remaining quota from the last response.</summary>
    public RateLimitInfo RateLimit { get; private set; } = new(null, null);

    public string GetPrivateKey() => _config.PrivateKey;

    public void SetAuthHeader(string token)
    {
        lock (_lock)
        {
            _authHeader = Constants.AuthSchemeBearer + token;
        }
    }

    public void ClearAuthHeader()
    {
        lock (_lock)
        {
            _authHeader = string.Empty;
        }
    }

    /// <summary>
    /// Sends a request. Only GET (and HEAD) is replayed: on timeout, on HTTP 502/503/504 and on a connection error,
    /// up to <see cref="Config.MaxGetRetries"/> times in total (see <see cref="GetRetryPolicy"/>). Other methods are
    /// never replayed on 502/503/504 or a connection error; they replay on timeout only when
    /// <paramref name="retry"/> is true. A GET can be switched off per call with <c>retry: false</c>.
    /// 429 is waited out for replayable requests only, and is not counted in the retry budget.
    /// </summary>
    public async Task<JsonElement> RequestAsync(
        HttpMethod method, string path,
        IEnumerable<KeyValuePair<string, string>>? queryParams = null,
        object? jsonBody = null,
        Dictionary<string, string>? headers = null,
        CancellationToken ct = default,
        bool? retry = null)
    {
        var url = Route(path);
        var safeMethod = GetRetryPolicy.IsSafeMethod(method);
        var replayable = retry ?? safeMethod;
        var logCall = HttpLog.Begin(method, path);

        var budget = new RetryBudget(safeMethod, _config.MaxGetRetries, _config.MaxRetries, _config.RetryDelayMs, _jitter);
        var rateAttempt = 0;
        while (true)
        {
            await _rateLimiter.AcquireAsync(ct).ConfigureAwait(false);
            try
            {
                return replayable
                    ? await WithRetryAsync(url, method, path, queryParams, jsonBody, headers, safeMethod, budget, ct, logCall).ConfigureAwait(false)
                    : await DoRequestAsync(url, method, path, queryParams, jsonBody, headers, ct, logCall).ConfigureAwait(false);
            }
            catch (RateLimitException ex)
            {
                var wait = RateWait(ex, rateAttempt);
                if (!replayable || wait is null || rateAttempt >= Constants.RateLimitMaxRetries)
                    throw;
                Log.Info($"429 on {path}: waiting {wait} ms (attempt {rateAttempt + 1})");
                _rateLimiter.Pause(wait.Value / 1000.0);
                rateAttempt++;
            }
        }
    }

    /// <summary>
    /// Replays a failed attempt while the <paramref name="budget"/> allows. Every replay is a brand-new request built
    /// by <see cref="DoRequestAsync"/> (current token, same headers), waits without holding a lock, and takes a rate
    /// limiter token like a normal request. When the budget is spent the error of the LAST attempt is rethrown unchanged.
    /// </summary>
    private async Task<JsonElement> WithRetryAsync(
        string url, HttpMethod method, string path,
        IEnumerable<KeyValuePair<string, string>>? queryParams, object? jsonBody,
        Dictionary<string, string>? headers, bool safeMethod, RetryBudget budget, CancellationToken ct,
        HttpLog.Call? logCall = null)
    {
        while (true)
        {
            try
            {
                return await DoRequestAsync(url, method, path, queryParams, jsonBody, headers, ct, logCall).ConfigureAwait(false);
            }
            catch (Exception ex) when (GetRetryPolicy.Classify(ex, safeMethod, ct) is not null)
            {
                var cause = GetRetryPolicy.Classify(ex, safeMethod, ct)!.Value;
                var wait = budget.TryTake(cause);
                if (wait is null) throw;
                var what = cause.Kind switch
                {
                    RetryKind.ServerStatus => $"HTTP {cause.Status}",
                    RetryKind.Timeout => "timeout",
                    _ => "connection error",
                };
                Log.Warn($"{method} retry {budget.Used}/{budget.MaxTotal} after {what}: waiting {wait} ms");
                await _delay(TimeSpan.FromMilliseconds(wait.Value), ct).ConfigureAwait(false);
            }
            await _rateLimiter.AcquireAsync(ct).ConfigureAwait(false);
        }
    }

    private async Task<JsonElement> DoRequestAsync(
        string url, HttpMethod method, string path,
        IEnumerable<KeyValuePair<string, string>>? queryParams,
        object? jsonBody,
        Dictionary<string, string>? headers,
        CancellationToken ct,
        HttpLog.Call? logCall = null)
    {
        string? queryText = null;
        if (queryParams is not null)
        {
            var qs = string.Join("&", queryParams
                .Where(kv => !string.IsNullOrEmpty(kv.Value))
                .Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));
            if (qs.Length > 0)
            {
                url += "?" + qs;
                queryText = qs;
            }
        }

        using var request = new HttpRequestMessage(method, url);

        string? bodyText = null;
        if (jsonBody is not null)
        {
            var json = jsonBody is string rawJson ? rawJson : JsonSerializer.Serialize(jsonBody);
            bodyText = json;
            request.Content = new StringContent(json, Encoding.UTF8, Constants.ContentTypeJson);
        }

        lock (_lock)
        {
            if (!string.IsNullOrEmpty(_authHeader))
                request.Headers.TryAddWithoutValidation(Constants.HeaderAuthorization, _authHeader);
        }

        if (headers is not null)
        {
            foreach (var (k, v) in headers)
                request.Headers.TryAddWithoutValidation(k, v);
        }

        try
        {
            HttpLog.Request(logCall, request, _httpClient.DefaultRequestHeaders, queryText, bodyText);
            using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
            RateLimit = ObserveRateLimit(response);
            return await HandleResponseAsync(response, ct, CarriesDownloadLinks(path), logCall).ConfigureAwait(false);
        }
        catch (Exception ex) when (HttpLog.Failure(logCall, ex))
        {
            // The filter only prints the error line and always returns false: nothing is caught here.
            throw;
        }
    }

    private string Route(string path)
    {
        if (Constants.TradingApiPathPrefixes.Any(p => path.StartsWith(p, StringComparison.Ordinal)))
        {
            var baseUrl = _config.TradingApiUrl;
            if (baseUrl != _config.ApiUrl.TrimEnd('/'))
                return baseUrl + path;
        }
        return path;
    }

    private RateLimitInfo ObserveRateLimit(HttpResponseMessage response)
    {
        var limit = IntHeader(response, Constants.HeaderRateLimitLimit);
        var remaining = IntHeader(response, Constants.HeaderRateLimitRemaining);
        if (limit is not null) _rateLimiter.Cap(limit.Value);
        if (remaining == 0) _rateLimiter.Pause(1.0);
        return new RateLimitInfo(limit, remaining);
    }

    /// <summary>Largest shift of the 429 default wait: 1000 ms * 2^30 still fits a long and is far above the 30 s limit.</summary>
    private const int MaxRateWaitExponent = 30;

    internal static long? RateWait(RateLimitException error, int attempt)
    {
        // Clamp BEFORE the shift: a C# long shift uses only the low 6 bits of the count, so attempt 64 would wrap to 0 and
        // a negative attempt would give a negative wait.
        var wait = error.RetryAfterMs is > 0
            ? error.RetryAfterMs.Value
            : Constants.RateLimitDefaultWaitMs * (1L << Math.Clamp(attempt, 0, MaxRateWaitExponent));
        return wait <= Constants.RateLimitMaxWaitMs ? wait : null;
    }

    /// <summary>Path of the call whose answers carry download links (and their one-time tokens).</summary>
    internal const string DataFilePath = "/api/v3/data/file";

    private static bool CarriesDownloadLinks(string path) =>
        path.StartsWith(DataFilePath, StringComparison.OrdinalIgnoreCase);

    private static async Task<JsonElement> HandleResponseAsync(HttpResponseMessage response, CancellationToken ct, bool linkSafe = false,
        HttpLog.Call? logCall = null)
    {
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        HttpLog.Response(logCall, response, text);
        var status = (int)response.StatusCode;
        var body = TryParse(text);

        // Where an answer may carry download links, every error below is built from a reduced copy (only code and
        // msg/message, with link-like text masked) so that no link or token reaches the exception. The data itself
        // (the success path) is returned as received.
        var errText = text;
        var errBody = body;
        if (linkSafe)
        {
            errBody = LinkSafeBody(body);
            errText = body is null ? ScrubLinks(text) : string.Empty;
        }

        if (status >= 400)
            throw ErrorFor(response, status, errText, errBody, linkSafe);
        if (status == 204)
            return EmptyObject();

        if (status == Constants.SmartOtpPendingStatus && ServerCode(errBody) is int pendingCode && pendingCode == Constants.SmartOtpPendingCode)
            throw new SmartOtpPendingException(
                $"Smart OTP approval pending [{Constants.SmartOtpPendingCode}]: {ServerMessage(errBody, string.Empty)}",
                Constants.SmartOtpPendingCode.ToString(CultureInfo.InvariantCulture), status,
                ToDictionary(errBody), HeadersOf(response, linkSafe));

        if (body is null || body.Value.ValueKind == JsonValueKind.Null)
            throw new ApiException($"API returned a non-JSON body (HTTP {status})", status.ToString(CultureInfo.InvariantCulture),
                status, null, HeadersOf(response, linkSafe));

        var root = body.Value;
        if (root.ValueKind == JsonValueKind.Object
            && (root.TryGetProperty("msg", out _) || root.TryGetProperty("message", out _))
            && root.TryGetProperty("code", out var codeEl)
            && IntOrNull(codeEl) is int code && code is not (200 or 204))
            throw ErrorFor(response, status, errText, errBody, linkSafe);

        return root;
    }

    private const int LinkSafeTextMax = 4096;

    private static readonly TimeSpan ScrubTimeout = TimeSpan.FromMilliseconds(250);

    private const RegexOptions ScrubOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <summary>Link-like and token-like text, and what replaces it. The first rule eats the rest of the word, so the whole URL goes.</summary>
    private static readonly (Regex Pattern, string Replacement)[] ScrubRules =
    [
        (new Regex(@"[a-z][a-z0-9+.\-]{0,15}(?::|%3A)(?:[/\\]|%2F|%5C){2,4}\S*", ScrubOptions, ScrubTimeout), "***"),
        (new Regex(@"(?<![a-z0-9:/])//[a-z0-9.\-]+(?:[:/]\S*)?", ScrubOptions, ScrubTimeout), "***"),
        (new Regex(@"/api/v3/data/download\S*", ScrubOptions, ScrubTimeout), "***"),
        (new Regex(@"token[""']?\s*(?:[=:]|%3D|%3A)\s*[""']?[^\s&""',;}]*", ScrubOptions, ScrubTimeout), "token=***"),
        (new Regex(@"\bbearer\s+\S+", ScrubOptions, ScrubTimeout), "Bearer ***"),
    ];

    /// <summary>
    /// Masks every URL (any scheme, also scheme-relative and percent-encoded), the download path, <c>token=...</c> and
    /// <c>Bearer ...</c> in a text, after cutting it to <see cref="LinkSafeTextMax"/> characters. Fails closed: when the
    /// masking itself fails, nothing of the text is returned.
    /// </summary>
    internal static string ScrubLinks(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        try
        {
            var s = text.Length > LinkSafeTextMax ? text[..LinkSafeTextMax] : text;
            foreach (var (pattern, replacement) in ScrubRules)
                s = pattern.Replace(s, replacement);
            return s;
        }
        catch (Exception)
        {
            return "[redacted]";
        }
    }

    /// <summary>
    /// Keeps of an error answer only <c>code</c> and <c>msg</c>/<c>message</c> (the two things the SDK reads), with the
    /// text masked by <see cref="ScrubLinks"/>. Everything else (where the file entries and links are) is dropped.
    /// Null when the answer is not a JSON object or the reduction fails.
    /// </summary>
    private static JsonElement? LinkSafeBody(JsonElement? body)
    {
        try
        {
            if (body is not { ValueKind: JsonValueKind.Object } b) return null;
            var kept = new Dictionary<string, JsonElement>();
            foreach (var key in new[] { "code", "msg", "message" })
            {
                if (!b.TryGetProperty(key, out var v)) continue;
                if (v.ValueKind == JsonValueKind.String)
                    kept[key] = JsonSerializer.SerializeToElement(ScrubLinks(v.GetString()));
                else if (v.ValueKind == JsonValueKind.Number)
                    kept[key] = v.Clone();
            }
            return JsonSerializer.SerializeToElement(kept);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static SsiException ErrorFor(HttpResponseMessage response, int status, string text, JsonElement? body, bool linkSafe = false)
    {
        var code = ServerCode(body);
        var detail = ServerMessage(body, text.Length > 200 ? text[..200] : text);
        var message = $"API error {status}" + (code is not null ? $" [{code}]" : "");
        if (detail.Length > 0) message = $"{message}: {detail}";

        var shown = code?.ToString() ?? status.ToString(CultureInfo.InvariantCulture);
        var dict = ToDictionary(body);
        var headers = HeadersOf(response, linkSafe);

        if (status == Constants.HttpStatusTooManyRequests)
            return new RateLimitException(message, RetryAfterMs(response), shown, status, dict, headers,
                IntHeader(response, Constants.HeaderRateLimitLimit),
                IntHeader(response, Constants.HeaderRateLimitRemaining));
        if (status is 401 or 403)
        {
            if (code is int c && Constants.SmartOtpTerminalCodes.Contains(c))
                return new SmartOtpRejectedException(message, shown, status, dict, headers);
            if (status == 403)
                return new ForbiddenException(message, shown, status, dict, null, headers);
            return new AuthenticationException(message, shown, status, dict, null, headers);
        }
        if (status == Constants.HttpStatusConflict)
            return new DuplicateRequestException(message, shown, status, dict, headers);
        return new ApiException(message, shown, status, dict, headers);
    }

    /// <summary>The server's <c>code</c>: an int when numeric, otherwise its text; null when absent.</summary>
    private static object? ServerCode(JsonElement? body)
    {
        if (body is not { ValueKind: JsonValueKind.Object } b || !b.TryGetProperty("code", out var code)
            || code.ValueKind == JsonValueKind.Null)
            return null;
        if (IntOrNull(code) is int i) return i;
        return Converter.ToStr(code);
    }

    private static int? IntOrNull(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var n)) return n;
        if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s)) return s;
        return null;
    }

    private static string ServerMessage(JsonElement? body, string fallback)
    {
        if (body is { ValueKind: JsonValueKind.Object } b)
        {
            foreach (var key in new[] { "msg", "message" })
            {
                if (b.TryGetProperty(key, out var v))
                {
                    var s = Converter.ToStr(v);
                    if (s.Length > 0) return s;
                }
            }
        }
        return fallback;
    }

    private static int? IntHeader(HttpResponseMessage response, string name)
    {
        if (!response.Headers.TryGetValues(name, out var vals)) return null;
        return int.TryParse(vals.FirstOrDefault()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    /// <summary>Retry-After header (seconds on the wire) as milliseconds.</summary>
    internal static long? RetryAfterMs(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues(Constants.HeaderRetryAfter, out var vals)) return null;
        return double.TryParse(vals.FirstOrDefault()?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
            && v >= 0 && v < long.MaxValue / 1000.0
            ? (long)Math.Round(v * 1000.0) : null;
    }

    private static Dictionary<string, string> HeadersOf(HttpResponseMessage response, bool linkSafe = false)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in response.Headers.Concat(response.Content.Headers))
        {
            if (h.Key.Equals("authorization", StringComparison.OrdinalIgnoreCase)
                || h.Key.Equals("set-cookie", StringComparison.OrdinalIgnoreCase))
                continue;
            var value = string.Join(", ", h.Value);
            result[h.Key] = linkSafe ? ScrubLinks(value) : value;
        }
        return result;
    }

    private static JsonElement? TryParse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static Dictionary<string, JsonElement>? ToDictionary(JsonElement? body)
    {
        if (body is not { ValueKind: JsonValueKind.Object } b) return null;
        return b.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
    }

    private static JsonElement EmptyObject()
    {
        using var doc = JsonDocument.Parse("{}");
        return doc.RootElement.Clone();
    }

    public Task<JsonElement> GetAsync(string path, IEnumerable<KeyValuePair<string, string>>? queryParams = null,
        Dictionary<string, string>? headers = null, CancellationToken ct = default) =>
        RequestAsync(HttpMethod.Get, path, queryParams, null, headers, ct);

    public Task<JsonElement> PostAsync(string path, object? jsonBody = null,
        Dictionary<string, string>? headers = null, CancellationToken ct = default, bool? retry = null) =>
        RequestAsync(HttpMethod.Post, path, null, jsonBody, headers, ct, retry);

    public Task<JsonElement> PutAsync(string path, object? jsonBody = null,
        Dictionary<string, string>? headers = null, CancellationToken ct = default, bool? retry = null) =>
        RequestAsync(HttpMethod.Put, path, null, jsonBody, headers, ct, retry);

    public Task<JsonElement> DeleteAsync(string path, object? jsonBody = null,
        Dictionary<string, string>? headers = null, CancellationToken ct = default, bool? retry = null) =>
        RequestAsync(HttpMethod.Delete, path, null, jsonBody, headers, ct, retry);

    /// <summary>
    /// Sends one GET to an absolute download URL and returns as soon as the response headers are in (the caller reads
    /// and disposes the body). Differences from <see cref="RequestAsync"/>: redirects are never followed, no cookies,
    /// no retry and no 429 wait (a download token is single use), the body is not read, and the Authorization header
    /// (the current access token) goes only to this URL. The caller must have checked that the host is allowed.
    /// Every failure that is not a cancellation becomes a generic <see cref="ApiException"/> with NO inner exception
    /// and no URL, because the URL carries the file token and the HTTP layer likes to put it in its messages.
    /// </summary>
    public async Task<HttpResponseMessage> SendDownloadAsync(Uri url, CancellationToken ct, HttpLog.Call? logCall = null)
    {
        await _rateLimiter.AcquireAsync(ct).ConfigureAwait(false);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        lock (_lock)
        {
            if (!string.IsNullOrEmpty(_authHeader))
                request.Headers.TryAddWithoutValidation(Constants.HeaderAuthorization, _authHeader);
        }

        using var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        headerTimeout.CancelAfter(TimeSpan.FromMilliseconds(_config.TimeoutMs));
        try
        {
            HttpLog.DownloadRequest(logCall);
            return await DownloadClient().SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headerTimeout.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new ApiException("Download request timed out while waiting for the response");
        }
        catch (Exception ex)
        {
            // No inner exception and no URL either way (the URL carries the file token).
            if (IsTlsFailure(ex)) throw new DownloadTlsException();
            throw new ApiException("Download request failed (connection error)");
        }
    }

    /// <summary>True when the failure is a TLS problem (certificate or handshake), looked for in the exception chain.</summary>
    private static bool IsTlsFailure(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError }
                or System.Security.Authentication.AuthenticationException)
                return true;
        }
        return false;
    }

    /// <summary>A download that failed on TLS. It is an <see cref="ApiException"/> for the caller; the download loop does not retry it.</summary>
    internal sealed class DownloadTlsException()
        : ApiException("Download request failed (TLS error: the secure connection could not be established)");

    private HttpClient DownloadClient()
    {
        lock (_lock)
        {
            if (_downloadClient is not null) return _downloadClient;
            HttpClient client;
            if (_injectedHandler is not null)
            {
                // Test or custom handler: it decides about redirects itself; it stays owned by the main client.
                client = new HttpClient(_injectedHandler, disposeHandler: false);
            }
            else
            {
                var h = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
                if (!string.IsNullOrEmpty(_config.Proxy))
                    h.Proxy = new WebProxy(_config.Proxy);
                client = new HttpClient(h);
            }
            // The per-request limits (headers, idle gap between chunks, total per file) are applied by the caller.
            client.Timeout = Timeout.InfiniteTimeSpan;
            client.DefaultRequestHeaders.TryAddWithoutValidation(Constants.HeaderAccept, "*/*");
            client.DefaultRequestHeaders.TryAddWithoutValidation(Constants.HeaderUserAgent,
                string.IsNullOrWhiteSpace(_config.UserAgent) ? Constants.DefaultUserAgent : _config.UserAgent);
            _downloadClient = client;
            return client;
        }
    }

    public void Dispose()
    {
        _downloadClient?.Dispose();
        _httpClient.Dispose();
    }
}
