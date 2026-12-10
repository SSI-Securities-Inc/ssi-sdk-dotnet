namespace SsiSdk;

public sealed partial class Config
{
    private string _apiUrl = Constants.DefaultApiUrl;
    private string _streamingUrl = Constants.DefaultStreamingUrl;
    private string _tradingApiDomain = Constants.DefaultApiUrl;
    private string _tradingWsDomain = Constants.DefaultTradingWsUrl;
    private int _maxBatchOrders = Constants.MaxBatchOrders;
    private string? _acceptLanguage;
    private int _maxGetRetries = Transport.GetRetryPolicy.DefaultMaxGetRetries;
    private const int MaxLanguageTagLength = 35;

    public string ClientId { get; set; } = string.Empty;

    /// <summary>REST base URL. Blank falls back to the default.</summary>
    public string ApiUrl
    {
        get => _apiUrl;
        set => _apiUrl = string.IsNullOrWhiteSpace(value) ? Constants.DefaultApiUrl : value.Trim();
    }

    /// <summary>Market-data streaming URL. Blank falls back to the default.</summary>
    public string StreamingUrl
    {
        get => _streamingUrl;
        set => _streamingUrl = string.IsNullOrWhiteSpace(value) ? Constants.DefaultStreamingUrl : value.Trim();
    }

    /// <summary>Host (or full URL) of the trading REST API. Blank falls back to the default.</summary>
    public string TradingApiDomain
    {
        get => _tradingApiDomain;
        set => _tradingApiDomain = string.IsNullOrWhiteSpace(value) ? Constants.DefaultApiUrl : value.Trim();
    }

    /// <summary>Host (or full URL) of the trading WebSocket. Blank falls back to the default.</summary>
    public string TradingWsDomain
    {
        get => _tradingWsDomain;
        set => _tradingWsDomain = string.IsNullOrWhiteSpace(value) ? Constants.DefaultTradingWsUrl : value.Trim();
    }

    /// <summary>Resolved base URL (scheme://host[:port]) that trading and account REST paths are sent to.</summary>
    public string TradingApiUrl
    {
        get
        {
            var raw = _tradingApiDomain.Trim().TrimEnd('/');
            if (raw.Length == 0 || string.Equals(raw, Constants.DefaultApiUrl, StringComparison.OrdinalIgnoreCase))
                return ApiUrl.TrimEnd('/');
            if (!raw.Contains("://", StringComparison.Ordinal))
                raw = "https://" + raw;
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                || string.IsNullOrEmpty(uri.Host))
                throw new ValidationException("TradingApiDomain must be an http(s) URL or a host name");
            return uri.GetLeftPart(UriPartial.Authority);
        }
    }

    /// <summary>Resolved WebSocket URL of the trading channel (the /ws/v3/trading path is added when missing).</summary>
    public string TradingWsUrl
    {
        get
        {
            var raw = _tradingWsDomain.Trim().TrimEnd('/');
            if (raw.Length == 0) return Constants.DefaultTradingWsUrl;
            if (!raw.Contains("://", StringComparison.Ordinal))
                raw = "wss://" + raw;
            var schemeEnd = raw.IndexOf("://", StringComparison.Ordinal) + 3;
            if (raw.IndexOf('/', schemeEnd) < 0)
                raw += Constants.DefaultTradingWsPath;
            return raw;
        }
    }

    public string ApiKey { get; set; } = string.Empty;
    public string ApiSecret { get; set; } = string.Empty;
    public string PrivateKey { get; set; } = string.Empty;
    /// <summary>HTTP/WebSocket request timeout in milliseconds.</summary>
    public int TimeoutMs { get; set; } = Constants.DefaultTimeoutMs;
    /// <summary>
    /// Maximum number of times a request that timed out is sent again (default 5). Applies to GET, and to other
    /// methods only when a caller asks for a replay. For a GET it works together with <see cref="MaxGetRetries"/>:
    /// timeout retries count against the same budget, so a GET is never retried more than <see cref="MaxGetRetries"/>
    /// times in total, whatever this value is. 0 turns the timeout retry off.
    /// </summary>
    public int MaxRetries { get; set; } = Constants.DefaultMaxRetries;

    /// <summary>
    /// Maximum number of automatic retries of a REST GET request after the first call (default 3, so at most 4 calls).
    /// A GET is retried on HTTP 502, 503 or 504, on a network-level connection error and on a request timeout; one
    /// budget covers all three (timeout retries also stay within <see cref="MaxRetries"/>). The wait grows
    /// exponentially from 0.5 s with a small random jitter, at most 5 s per retry and 15 s in total; a valid
    /// <c>Retry-After</c> on 502/503/504 is honoured up to 10 s. Never retried: POST, PUT, DELETE and PATCH (orders,
    /// transfers, authentication), any 4xx, 500, 429 (which has its own wait) and a call cancelled by the caller.
    /// 0 turns the GET retry off, including the timeout retry. A value below 0 or above 10 throws
    /// <see cref="ValidationException"/> when assigned.
    /// </summary>
    public int MaxGetRetries
    {
        get => _maxGetRetries;
        set
        {
            if (value < 0 || value > Transport.GetRetryPolicy.MaxAllowedGetRetries)
                throw new ValidationException("MaxGetRetries must be between 0 and 10");
            _maxGetRetries = value;
        }
    }

    /// <summary>
    /// Base delay in milliseconds for retry and reconnect backoff. For a GET timeout retry the wait is this value
    /// times 2^(retry-1), capped at 5 s. The 502/503/504 and connection retries use their own 0.5 s base.
    /// </summary>
    public int RetryDelayMs { get; set; } = Constants.DefaultRetryDelayMs;
    public int RateLimitPerSecond { get; set; } = Constants.DefaultRateLimitPerSecond;
    public string LogLevel { get; set; } = "INFO";
    public string? Proxy { get; set; }

    /// <summary>User-Agent sent on REST and WebSocket requests. Null/blank uses the SDK default.</summary>
    public string? UserAgent { get; set; }

    /// <summary>
    /// Opt-in <c>Accept-Language</c> header for REST requests. Null (the default) sends no such header. The server
    /// answers in <c>vi</c> or <c>en</c>. Must be one short language tag: ASCII letters, digits and <c>-</c>, at most
    /// 35 characters (for example <c>vi</c>, <c>en</c>, <c>en-US</c>); anything else, including control characters
    /// or spaces, throws <see cref="ValidationException"/>. An empty string is treated as null. Read when the client
    /// is created. Server errors for a missing scope (403) and rate limits (429) are always in English.
    /// </summary>
    public string? AcceptLanguage
    {
        get => _acceptLanguage;
        set => _acceptLanguage = ValidateLanguageTag(value);
    }

    private static string? ValidateLanguageTag(string? value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        if (value.Length > MaxLanguageTagLength || !value.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            throw new ValidationException(
                $"AcceptLanguage must be a short language tag (ASCII letters, digits and '-', at most {MaxLanguageTagLength} characters)");
        return value;
    }

    private const int MaxDownloadHosts = 16;
    private const int MaxDownloadHostLength = 255;
    private IReadOnlyList<string> _downloadHosts = [];

    [System.Text.RegularExpressions.GeneratedRegex(
        @"\A(?:[A-Za-z0-9](?:[A-Za-z0-9.\-]*[A-Za-z0-9])?|\[[0-9A-Fa-f:.]+\])(?::[0-9]{1,5})?\z")]
    private static partial System.Text.RegularExpressions.Regex DownloadHostRegex();

    /// <summary>
    /// Hosts, besides the host of <see cref="ApiUrl"/>, that may receive an OHLC file download request (and with it the
    /// access token). Each entry is <c>host</c> (port 443) or <c>host:port</c>: ASCII, no scheme, path, user info,
    /// spaces or control characters; at most 16 entries. An IP literal is accepted for a download link only when it is
    /// listed here. Default: empty. A bad value throws <see cref="ValidationException"/> when assigned (the message does
    /// not repeat the value). Null is treated as empty. The list is copied on assignment.
    /// </summary>
    public IReadOnlyList<string> DownloadHosts
    {
        get => _downloadHosts;
        set => _downloadHosts = ValidateDownloadHosts(value);
    }

    private static IReadOnlyList<string> ValidateDownloadHosts(IReadOnlyList<string>? value)
    {
        if (value is null || value.Count == 0) return [];
        if (value.Count > MaxDownloadHosts)
            throw new ValidationException($"DownloadHosts can hold at most {MaxDownloadHosts} entries");
        var copy = new string[value.Count];
        for (var i = 0; i < copy.Length; i++)
        {
            var entry = value[i];
            if (entry is null || entry.Length > MaxDownloadHostLength || !DownloadHostRegex().IsMatch(entry)
                || !Uri.TryCreate("https://" + entry + "/", UriKind.Absolute, out var uri)
                || uri.Port is < 1 or > 65535 || uri.UserInfo.Length > 0 || uri.AbsolutePath != "/")
                throw new ValidationException(
                    "DownloadHosts entries must be 'host' or 'host:port' (ASCII, no scheme, path, user info or spaces)");
            copy[i] = entry;
        }
        return Array.AsReadOnly(copy);
    }

    /// <summary>Reconnect streaming sockets automatically (default true).</summary>
    public bool AutoReconnect { get; set; } = true;

    /// <summary>Milliseconds between Smart OTP approval polls.</summary>
    public int OtpPollIntervalMs { get; set; } = Constants.DefaultOtpPollIntervalMs;

    /// <summary>Total milliseconds to wait for a Smart OTP approval before giving up.</summary>
    public int OtpPollMaxWaitMs { get; set; } = Constants.DefaultOtpPollMaxWaitMs;

    /// <summary>Maximum orders per batch request. Values below 1 reset to 20.</summary>
    public int MaxBatchOrders
    {
        get => _maxBatchOrders;
        set => _maxBatchOrders = value < 1 ? Constants.MaxBatchOrders : value;
    }

    public Config() { }

    public Config(string clientId) => ClientId = clientId;

    public override string ToString() =>
        $"Config {{ ClientId = {ClientId}, ApiUrl = {ApiUrl}, StreamingUrl = {StreamingUrl}, " +
        $"TradingApiDomain = {TradingApiDomain}, TradingWsDomain = {TradingWsDomain}, " +
        $"ApiKey = {Internal.Redact.Mask(ApiKey)}, ApiSecret = ***, PrivateKey = ***, " +
        $"TimeoutMs = {TimeoutMs}, MaxRetries = {MaxRetries}, AutoReconnect = {AutoReconnect} }}";
}
