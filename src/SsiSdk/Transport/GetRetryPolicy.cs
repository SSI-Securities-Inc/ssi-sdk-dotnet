using System.Globalization;
using System.Net.Http;
using System.Net.Sockets;

namespace SsiSdk.Transport;

/// <summary>Why a REST attempt may be replayed.</summary>
internal enum RetryKind
{
    Timeout,
    ServerStatus,
    Connection,
}

/// <summary>A replayable failure: its kind, the HTTP status (0 when there was none) and a valid Retry-After in milliseconds.</summary>
internal readonly record struct RetryCause(RetryKind Kind, int Status, long? RetryAfterMs);

/// <summary>
/// Rules for the automatic retry of REST GET requests: what is retryable, the backoff and the Retry-After handling.
/// Only transient failures are retried: HTTP 502/503/504, network-level connection errors and request timeouts.
/// Never 4xx, 500 or 429 (429 has its own wait), and never a user cancellation.
/// </summary>
internal static class GetRetryPolicy
{
    /// <summary>Default of <see cref="Config.MaxGetRetries"/>: retries after the first call, so at most 4 calls in total.</summary>
    internal const int DefaultMaxGetRetries = 3;

    /// <summary>Largest accepted <see cref="Config.MaxGetRetries"/>.</summary>
    internal const int MaxAllowedGetRetries = 10;

    internal const long BaseDelayMs = 500;
    internal const long MaxStepDelayMs = 5_000;
    internal const long MaxTotalDelayMs = 15_000;
    internal const long MaxRetryAfterMs = 10_000;

    /// <summary>A Retry-After above this many seconds is treated as a bad value and ignored (not clamped).</summary>
    private const long IgnoreRetryAfterAboveSeconds = 86_400;

    private const int MaxExponent = 10;
    private const double JitterFraction = 0.25;

    /// <summary>
    /// The standard HTTP-date formats of RFC 7231 section 7.1.1.1, all in GMT: IMF-fixdate (the one servers must send),
    /// and the two obsolete forms a recipient must still accept (RFC 850 and asctime, with a one- or two-space day).
    /// Nothing else is a date: "12:00:05", ISO-8601 and "12/7/2026 12:00:05" are not parsed.
    /// </summary>
    private static readonly string[] HttpDateFormats =
    [
        "ddd, dd MMM yyyy HH':'mm':'ss 'GMT'",
        "dddd, dd-MMM-yy HH':'mm':'ss 'GMT'",
        "ddd MMM d HH':'mm':'ss yyyy",
        "ddd MMM  d HH':'mm':'ss yyyy",
    ];

    internal static bool IsRetryableStatus(int status) => status is 502 or 503 or 504;

    /// <summary>GET and HEAD only. Decided on the real HTTP method of the request, never on the caller's name.</summary>
    internal static bool IsSafeMethod(HttpMethod method) => method == HttpMethod.Get || method == HttpMethod.Head;

    /// <summary>
    /// Classifies a failed attempt. Returns null when it must not be retried (including any user cancellation).
    /// Never throws.
    /// </summary>
    internal static RetryCause? Classify(Exception ex, bool safeMethod, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return null;
        switch (ex)
        {
            case TaskCanceledException:
                // HttpClient.Timeout (the caller's token is not cancelled, checked above).
                return new RetryCause(RetryKind.Timeout, 0, null);
            case ApiException api when safeMethod && IsRetryableStatus(api.StatusCode):
                return new RetryCause(RetryKind.ServerStatus, api.StatusCode, RetryAfterMs(api.Headers, DateTimeOffset.UtcNow));
            case SsiException:
                return null;
            default:
                return safeMethod && IsConnectionError(ex) ? new RetryCause(RetryKind.Connection, 0, null) : null;
        }
    }

    /// <summary>Network-level failure with no HTTP response. TLS and certificate failures are not transient.</summary>
    internal static bool IsConnectionError(Exception ex)
    {
        if (ex is SocketException) return true;
        if (ex is IOException { InnerException: SocketException }) return true;
        if (ex is not HttpRequestException http) return false;
        if (http.HttpRequestError is HttpRequestError.SecureConnectionError or HttpRequestError.UserAuthenticationError)
            return false;
        for (var inner = http.InnerException; inner is not null; inner = inner.InnerException)
        {
            if (inner is System.Security.Authentication.AuthenticationException) return false;
        }
        return true;
    }

    /// <summary>
    /// Exponential backoff with jitter: <c>min(cap, 500 ms * 2^(retry-1))</c> plus up to 25% jitter, never above the cap.
    /// <paramref name="retryNumber"/> starts at 1. <paramref name="jitter01"/> is in [0, 1] (not a security value).
    /// </summary>
    internal static long BackoffMs(int retryNumber, double jitter01)
    {
        var exponent = ExponentFor(retryNumber);
        var step = Math.Min(MaxStepDelayMs, BaseDelayMs * (1L << exponent));
        var jitter = (long)(step * JitterFraction * Math.Clamp(double.IsNaN(jitter01) ? 0 : jitter01, 0, 1));
        return Math.Min(MaxStepDelayMs, step + jitter);
    }

    /// <summary>
    /// Wait before replaying after a timeout: the existing <c>RetryDelayMs * 2^(retry-1)</c>, now capped per step.
    /// </summary>
    internal static long TimeoutBackoffMs(int retryDelayMs, int retryNumber)
    {
        if (retryDelayMs <= 0) return 0;
        var exponent = ExponentFor(retryNumber);
        return Math.Min(MaxStepDelayMs, retryDelayMs * (1L << exponent));
    }

    /// <summary>
    /// Shift count for retry number <paramref name="retryNumber"/> (1 = first retry): 0..<see cref="MaxExponent"/>.
    /// Clamped BEFORE the subtraction, so <c>int.MinValue - 1</c> cannot wrap to <c>int.MaxValue</c>.
    /// </summary>
    internal static int ExponentFor(int retryNumber) => Math.Clamp(retryNumber, 1, MaxExponent + 1) - 1;

    /// <summary>
    /// Valid Retry-After in milliseconds, clamped to 10 s; null when absent or bad (negative, zero, past, above one day,
    /// not parseable), in which case the backoff is used. Accepts whole seconds or a STANDARD HTTP-date (strict, see
    /// <see cref="HttpDateFormats"/>); any other date text is ignored.
    /// </summary>
    internal static long? RetryAfterMs(IReadOnlyDictionary<string, string>? headers, DateTimeOffset now)
    {
        if (headers is null || !headers.TryGetValue(Constants.HeaderRetryAfter, out var raw)) return null;
        var value = raw?.Trim();
        if (string.IsNullOrEmpty(value) || value.Length > 64) return null;

        long seconds;
        if (value.All(char.IsAsciiDigit))
        {
            if (value.Length > 10 || !long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out seconds))
                return null;
        }
        else if (DateTimeOffset.TryParseExact(value, HttpDateFormats, CultureInfo.InvariantCulture,
                     DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date))
        {
            var delta = date - now;
            if (delta <= TimeSpan.Zero || delta.TotalSeconds > IgnoreRetryAfterAboveSeconds) return null;
            seconds = (long)Math.Ceiling(delta.TotalSeconds);
        }
        else
        {
            return null;
        }

        if (seconds <= 0 || seconds > IgnoreRetryAfterAboveSeconds) return null;
        return Math.Min(seconds * 1000, MaxRetryAfterMs);
    }
}

/// <summary>
/// Retry bookkeeping for ONE logical request. Shared across the 429 wait loop, so the 3-retry limit covers the whole
/// request, while a 429 wait itself is never counted here. Not shared between requests, so there is no lock.
/// </summary>
internal sealed class RetryBudget
{
    private readonly int _maxTotal;
    private readonly int _maxTimeouts;
    private readonly bool _allowNonTimeout;
    private readonly int _retryDelayMs;
    private readonly Func<double> _jitter;
    private int _used;
    private int _timeouts;
    private long _waitedMs;

    /// <param name="safeMethod">True for GET/HEAD: all three kinds may be retried, within <paramref name="maxGetRetries"/>.</param>
    /// <param name="maxGetRetries"><see cref="Config.MaxGetRetries"/>: total retries of a GET (timeout + 5xx + connection).</param>
    /// <param name="maxTimeoutRetries"><see cref="Config.MaxRetries"/>: existing cap on timeout retries.</param>
    internal RetryBudget(bool safeMethod, int maxGetRetries, int maxTimeoutRetries, int retryDelayMs, Func<double> jitter)
    {
        _allowNonTimeout = safeMethod;
        var timeouts = Math.Max(0, maxTimeoutRetries);
        // GET/HEAD: one budget for every kind. Other methods (explicit retry:true only): timeout replays as before.
        _maxTotal = safeMethod
            ? Math.Clamp(maxGetRetries, 0, GetRetryPolicy.MaxAllowedGetRetries)
            : Math.Min(timeouts, GetRetryPolicy.MaxAllowedGetRetries);
        _maxTimeouts = Math.Min(timeouts, _maxTotal);
        _retryDelayMs = retryDelayMs;
        _jitter = jitter;
    }

    internal int Used => _used;
    internal long WaitedMs => _waitedMs;

    /// <summary>Takes one retry from the budget and returns the wait in milliseconds, or null when no retry is left.</summary>
    internal long? TryTake(in RetryCause cause)
    {
        if (_used >= _maxTotal) return null;
        if (cause.Kind == RetryKind.Timeout ? _timeouts >= _maxTimeouts : !_allowNonTimeout) return null;

        var remaining = GetRetryPolicy.MaxTotalDelayMs - _waitedMs;
        if (remaining <= 0) return null;

        var retryNumber = _used + 1;
        var wait = cause.Kind == RetryKind.Timeout
            ? GetRetryPolicy.TimeoutBackoffMs(_retryDelayMs, _timeouts + 1)
            : cause.RetryAfterMs ?? GetRetryPolicy.BackoffMs(retryNumber, _jitter());
        wait = Math.Clamp(wait, 0, remaining);

        _used++;
        if (cause.Kind == RetryKind.Timeout) _timeouts++;
        _waitedMs += wait;
        return wait;
    }

    internal int MaxTotal => _maxTotal;
}
