using System.Globalization;
using System.Text.Json;
using SsiSdk.Internal;

namespace SsiSdk.Transport;

/// <summary>Why the server refused a connection it had already accepted.</summary>
internal enum RejectionKind
{
    /// <summary>401/403: the token is not (or no longer) valid.</summary>
    Auth,

    /// <summary>429: more than 10 sockets for this client.</summary>
    RateLimited,

    /// <summary>5xx and anything else: try again later.</summary>
    Transient,
}

/// <summary>Pure policy for WebSocket reconnection (no I/O).</summary>
internal static class Reconnect
{
    /// <summary>
    /// Largest exponent given to <c>Math.Pow(2, n)</c>: 2^1023 is the largest finite power of two, so the power can never
    /// become Infinity (and <c>0 * Infinity</c> can never become NaN). Every attempt up to 1023 gives exactly the same
    /// value as before the clamp; beyond it the result is already at the cap.
    /// </summary>
    private const int MaxBackoffExponent = 1023;

    /// <summary>
    /// Exponential backoff with jitter in [0.5, 1.0] of the step, bounded by cap; never under 50 ms. Internal values are in seconds.
    /// <paramref name="attempt"/> is clamped to [0, 1023] BEFORE the power, so any value (negative, int.MaxValue) gives a finite
    /// result, and a NaN <paramref name="baseDelay"/> or <paramref name="jitter"/> counts as 0.
    /// </summary>
    public static double BackoffDelay(int attempt, double baseDelay, double cap = Constants.WsReconnectMaxDelayMs / 1000.0, double jitter = 0.5)
    {
        var exponent = Math.Clamp(attempt, 0, MaxBackoffExponent);
        var baseSeconds = double.IsNaN(baseDelay) ? 0.0 : Math.Max(baseDelay, 0.0);
        var jitterFraction = double.IsNaN(jitter) ? 0.0 : Math.Min(Math.Max(jitter, 0.0), 1.0);
        var exponential = Math.Min(cap, baseSeconds * Math.Pow(2, exponent));
        return Math.Max(0.05, exponential * (0.5 + 0.5 * jitterFraction));
    }

    /// <summary>
    /// The exceptions <c>JsonElement.GetString()</c> / <c>GetDouble()</c> and the converters throw for a value that cannot be
    /// decoded (a lone surrogate escape such as \ud800, a number out of range). Cancellation and every other error are NOT in
    /// this set. Same rule as <c>TradingWsClient.IsUndecodable</c> (kept identical on purpose).
    /// </summary>
    internal static bool IsUndecodable(Exception ex) => ex is InvalidOperationException or ArgumentException or FormatException;

    /// <summary>
    /// Classify the code/msg frame the server sends before it refuses a connection.
    /// A "retryAfter" / "retry_after" value that cannot be decoded (<see cref="IsUndecodable"/>) is ignored like a missing one,
    /// so it never hides the kind read from "code". A "code" that cannot be decoded still throws (the caller counts the frame
    /// as transient).
    /// </summary>
    public static (RejectionKind Kind, double? RetryAfter) ClassifyRejection(JsonElement? message)
    {
        var code = 0;
        double? retryAfter = null;
        if (message is { } m)
        {
            var text = Converter.ToStr(Converter.GetProp(m, "code")).Trim();
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out code)) code = 0;
            // The server (shared WebSocket middleware) does not send retryAfter in its {code,msg} refusal frame, so in practice this
            // stays null and the default wait applies (RateLimitWait floor). Read defensively only; the first usable key wins.
            foreach (var key in new[] { "retryAfter", "retry_after" })
            {
                var v = ReadRetryAfter(m, key);
                if (v is >= 0) { retryAfter = v; break; }
            }
        }
        if (code is 401 or 403) return (RejectionKind.Auth, retryAfter);
        if (code == 429) return (RejectionKind.RateLimited, retryAfter);
        return (RejectionKind.Transient, retryAfter);
    }

    /// <summary>One Retry-After key of a refusal frame; null when missing or when the value cannot be decoded.</summary>
    private static double? ReadRetryAfter(JsonElement frame, string key)
    {
        try
        {
            return Converter.ToOptFloat(Converter.GetProp(frame, key));
        }
        catch (Exception ex) when (IsUndecodable(ex))
        {
            return null; // nothing logged: the value is not echoed and the kind from "code" stands
        }
    }

    /// <summary>
    /// Wait after a 429, in seconds: the server's Retry-After clamped to [floor, ceiling]
    /// (<see cref="Constants.WsRateLimitBackoffMs"/>, <see cref="Constants.WsRateLimitMaxWaitMs"/>). A missing, NaN, negative or
    /// infinite value counts as missing (floor). The ceiling keeps <c>TimeSpan.FromSeconds</c> / <c>Task.Delay</c> in range, so a
    /// huge value can never throw out of the supervisor.
    /// </summary>
    public static double RateLimitWait(double? retryAfter)
    {
        const double floor = Constants.WsRateLimitBackoffMs / 1000.0;
        const double ceiling = Constants.WsRateLimitMaxWaitMs / 1000.0;
        if (retryAfter is not { } seconds || !double.IsFinite(seconds) || seconds < 0) return floor;
        return Math.Clamp(seconds, floor, ceiling);
    }

    /// <summary>
    /// Seconds until the socket should be re-opened with a fresh token; null when the expiry is unknown (null, 0 or negative,
    /// NaN or infinite). An expiry already past gives 0 (refresh now). Not capped: see <see cref="NextRefreshWait"/>.
    /// </summary>
    public static double? SecondsUntilRefresh(double? expiresAt, double now, double lead = Constants.WsTokenRefreshLeadMs / 1000.0)
    {
        if (expiresAt is not { } expiry || !double.IsFinite(expiry) || expiry <= 0) return null;
        var seconds = expiry - lead - now;
        if (double.IsNaN(seconds)) return null;
        return Math.Max(0.0, seconds);
    }

    /// <summary>
    /// The next wait of the token-refresh timer, in seconds, with <c>Due</c> = true when the refresh is due once this wait ends.
    /// A refresh up to <see cref="Constants.WsTokenRefreshMaxWaitMs"/> away is waited for in one go (same value as
    /// <see cref="SecondsUntilRefresh"/>); a refresh further away gives the 24 h cap with <c>Due</c> = false: wait, then compute
    /// again. Null when the expiry is unknown (no proactive refresh). The wait is always finite and in range for
    /// <c>TimeSpan.FromSeconds</c> / <c>Task.Delay</c>.
    /// </summary>
    public static (double Wait, bool Due)? NextRefreshWait(double? expiresAt, double now, double lead = Constants.WsTokenRefreshLeadMs / 1000.0)
    {
        const double cap = Constants.WsTokenRefreshMaxWaitMs / 1000.0;
        if (SecondsUntilRefresh(expiresAt, now, lead) is not { } seconds) return null;
        return seconds <= cap ? (seconds, true) : (cap, false);
    }

    /// <summary>
    /// Seconds still to wait so that two proactive token refreshes are at least <paramref name="minInterval"/> apart
    /// (<see cref="Constants.WsTokenRefreshMinIntervalMs"/>). <paramref name="lastRefreshAt"/> and <paramref name="now"/> come
    /// from the same monotonic clock. 0 when there was no proactive refresh yet (null) or it was long enough ago. Always finite
    /// and in [0, minInterval]: a time that went backwards or is NaN/infinite counts as "just refreshed" (wait the full interval),
    /// never as "refresh now".
    /// </summary>
    public static double RefreshSpacingWait(double? lastRefreshAt, double now, double minInterval = Constants.WsTokenRefreshMinIntervalMs / 1000.0)
    {
        if (lastRefreshAt is not { } last) return 0.0;
        var elapsed = now - last;
        if (!double.IsFinite(elapsed) || elapsed < 0) return minInterval;
        return Math.Clamp(minInterval - elapsed, 0.0, minInterval);
    }

    /// <summary>
    /// The refresh timer's wait (<see cref="NextRefreshWait"/>) with the minimum spacing applied: a wait shorter than
    /// <paramref name="spacing"/> becomes <paramref name="spacing"/> (the refresh still happens, only later); a longer wait,
    /// and <c>Due</c>, are unchanged.
    /// </summary>
    public static (double Wait, bool Due) ApplyRefreshSpacing((double Wait, bool Due) next, double spacing) =>
        next.Wait >= spacing ? next : (spacing, next.Due);
}

/// <summary>
/// Remembers what was subscribed so it can be sent again after a reconnect.
/// The server does not resume or replay: messages sent while the socket was down are lost.
/// Only the subscriptions are restored, not the missed data.
/// Channels and topics are matched without regard to case (the server does the same), keeping the first spelling seen.
/// </summary>
internal sealed class SubscriptionBook
{
    /// <summary>
    /// Most topics sent again after a reconnect (all channels together). The server rejects topics past its
    /// per-connection limit (100 by default), so sending more would only be refused.
    /// </summary>
    internal const int ReplayCap = 100;

    private static readonly Logger Log = new("ssi_sdk.transport.reconnect");

    private readonly object _lock = new();
    private readonly List<(string Channel, List<string> Topics)> _channels = [];

    private int Find(string channel) => _channels.FindIndex(c => string.Equals(c.Channel, channel, StringComparison.OrdinalIgnoreCase));

    public void Record(WsRequest request)
    {
        if (request.Channel is null) return;
        var isSubscribe = string.Equals(request.Method, StreamingMethod.Subscribe, StringComparison.OrdinalIgnoreCase);
        var isUnsubscribe = string.Equals(request.Method, StreamingMethod.Unsubscribe, StringComparison.OrdinalIgnoreCase);
        lock (_lock)
        {
            if (isSubscribe)
            {
                if (request.Topics is null) return;
                var at = Find(request.Channel);
                if (at < 0)
                {
                    _channels.Add((request.Channel, []));
                    at = _channels.Count - 1;
                }
                var book = _channels[at].Topics;
                foreach (var t in request.Topics)
                {
                    if (!book.Contains(t, StringComparer.OrdinalIgnoreCase)) book.Add(t);
                }
            }
            else if (isUnsubscribe)
            {
                var at = Find(request.Channel);
                if (at < 0) return;
                // The server reads an unsubscribe without topics as "drop everything on this channel".
                if (request.Topics is null || request.Topics.Count == 0)
                {
                    _channels.RemoveAt(at);
                    return;
                }
                var book = _channels[at].Topics;
                foreach (var t in request.Topics) book.RemoveAll(x => string.Equals(x, t, StringComparison.OrdinalIgnoreCase));
                if (book.Count == 0) _channels.RemoveAt(at);
            }
        }
    }

    /// <summary>One subscribe request per channel that has topics, ready to send again; at most <see cref="ReplayCap"/> topics in total.</summary>
    public List<WsRequest> Requests()
    {
        lock (_lock)
        {
            var result = new List<WsRequest>();
            var budget = ReplayCap;
            var total = 0;
            foreach (var (channel, topics) in _channels)
            {
                total += topics.Count;
                if (topics.Count == 0 || budget <= 0) continue;
                var take = topics.Take(budget).ToList();
                budget -= take.Count;
                result.Add(new WsRequest(StreamingMethod.Subscribe, channel, take));
            }
            if (total > ReplayCap)
                Log.Warn($"{total} subscriptions are remembered; only the first {ReplayCap} are sent again after the reconnect (server limit per connection)");
            return result;
        }
    }

    public void Clear()
    {
        lock (_lock) _channels.Clear();
    }
}
