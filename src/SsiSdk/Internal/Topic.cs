using System.Text.RegularExpressions;

namespace SsiSdk;

/// <summary>Streaming topic builder: validates every topic against what the server accepts.</summary>
public static partial class Topic
{
    // asset.* / margin.* are not live on the server, so they are deliberately absent.
    public static readonly IReadOnlySet<string> TopicTypes = new HashSet<string>
    {
        "trade", "quote", "room", "put", "oddlot", "market", "order", "portfolio", "trade.index", "indexsummary",
    };

    public static readonly IReadOnlySet<string> StreamIntervals = new HashSet<string> { "tick", "1m", "5m" };

    /// <summary>
    /// The <c>@*</c> interval is how the server fans a basket index (VN30) or an exchange (HOSE) out to its symbols:
    /// without it <c>trade.VN30</c> is just an exact key that never matches a tick.
    /// </summary>
    public const string StreamIntervalAll = "*";

    private static readonly HashSet<string> IntervalTopicTypes = ["trade", "trade.index"];
    private static readonly HashSet<string> AllIntervalTopicTypes = ["trade", "quote", "room", "put", "oddlot"];
    private static readonly HashSet<string> AccountTopicTypes = ["order", "portfolio"];
    private static readonly Dictionary<string, string> Aliases = new() { ["UPCOMINDEX"] = "HNXUPCOMINDEX" };

    /// <summary>Most distinct symbols one '-'-separated topic may name (the server's TopicPattern.MaxSymbolsPerTopic).</summary>
    public const int MaxSymbolsPerTopic = 100;

    /// <summary>Longest single code of a market-type topic (the server's MaxSymbolLength). An order/portfolio account key has no length cap.</summary>
    public const int MaxSymbolLength = 64;

    // One symbol / index / exchange code: letters, digits and underscore only, 1..MaxSymbolLength.
    [GeneratedRegex(@"\A[A-Za-z0-9_]{1,64}\z")]
    private static partial Regex SymbolRegex();

    // An order/portfolio account key is ONE token: it may contain '-' but is never split into a list. No length cap:
    // the server does not limit it either (the SDK must not be stricter than the server); only the character set is checked.
    [GeneratedRegex(@"\A[A-Za-z0-9_]+(?:-[A-Za-z0-9_]+)*\z")]
    private static partial Regex AccountKeyRegex();

    /// <summary>
    /// Checks the filter the way the server's <c>TopicPattern.ParseList</c> would. Market-type filter: <c>*</c>, or one
    /// code, or a LIST of codes joined with '-' (<c>ACB-SSI-HPG</c> is the three symbols, NOT an alphabetical range):
    /// at most 100 distinct codes (case-insensitive; a repeat is dropped by the server and does not count), each 1..64 of
    /// letters, digits or '_'. Order/portfolio filter: <c>*</c> or one account key of letters, digits, '_' and '-' with no
    /// length cap (a '-' inside it is part of the key, never a separator).
    /// The message never repeats the filter (an account key must not reach logs).
    /// </summary>
    private static void ValidateFilter(string topicType, string? filter)
    {
        if (filter is null || filter.Length == 0)
            throw new ValidationException("invalid topic filter: empty");
        if (filter == "*") return;

        if (AccountTopicTypes.Contains(topicType))
        {
            if (!AccountKeyRegex().IsMatch(filter))
                throw new ValidationException(
                    $"invalid {topicType} topic filter: use '*' or one account key of letters, digits, '_' and '-'");
            return;
        }

        var distinct = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in filter.Split('-'))
        {
            if (!SymbolRegex().IsMatch(item))
                throw new ValidationException(
                    $"invalid topic filter: each symbol must be 1..{MaxSymbolLength} letters, digits or '_' (a '-' separates symbols in a list)");
            distinct.Add(item);
        }
        if (distinct.Count > MaxSymbolsPerTopic)
            throw new ValidationException($"a topic may name at most {MaxSymbolsPerTopic} distinct symbols, got {distinct.Count}");
    }

    /// <summary>
    /// Builds one topic, e.g. <c>trade.VNM@1m</c> or <c>trade.index.VN30</c>. The filter is <c>*</c>, a code, or a LIST of
    /// codes joined with '-' (<c>trade.ACB-SSI-HPG@tick</c> = ACB, SSI and HPG; it is not a range): up to 100 distinct codes,
    /// each 1..64 letters, digits or '_'; every code counts once toward the server's 100-subscription cap per connection.
    /// A comma list is rejected (pass the codes to <see cref="BuildMany"/> for one topic per code). For order/portfolio the
    /// filter is <c>*</c> or ONE account key (letters, digits, '_' and '-', no length cap) and is never split. The interval <c>*</c> (<see cref="StreamIntervalAll"/>) is
    /// the basket/exchange fan-out (<c>trade.VN30@*</c>, <c>quote.HOSE@*</c>): valid for trade, quote, room, put and oddlot
    /// with ONE concrete index or exchange code, never with a list. Bare <c>trade.VN30</c> is just an exact key; use
    /// <c>@tick</c> for a symbol and <c>@*</c> for a basket or exchange.
    /// </summary>
    public static string Build(string topicType, string filter = "*", string? interval = null)
    {
        if (!TopicTypes.Contains(topicType))
            throw new ValidationException($"unknown topic type '{topicType}'");
        ValidateFilter(topicType, filter);
        if (!AccountTopicTypes.Contains(topicType))
            filter = filter.ToUpperInvariant();
        if (Aliases.TryGetValue(filter, out var alias)) filter = alias;

        var topic = $"{topicType}.{filter}";
        if (interval is null) return topic;
        var text = string.Equals(interval, "tick", StringComparison.OrdinalIgnoreCase) ? "tick" : interval;
        if (text == StreamIntervalAll)
        {
            if (!AllIntervalTopicTypes.Contains(topicType))
                throw new ValidationException($"interval '*' is not valid for {topicType}");
            if (filter.Contains('-'))
                throw new ValidationException("interval '*' cannot be used with a symbol list; give one index or exchange code");
            if (!SymbolRegex().IsMatch(filter))
                throw new ValidationException("interval '*' needs one concrete index or exchange code");
            return $"{topic}@{text}";
        }
        if (!IntervalTopicTypes.Contains(topicType))
            throw new ValidationException($"interval is only valid for trade and trade.index, not {topicType}");
        if (!StreamIntervals.Contains(text))
        {
            var allowed = string.Join(", ", StreamIntervals.OrderBy(x => x, StringComparer.Ordinal));
            throw new ValidationException($"interval must be one of {allowed}, got '{text}'");
        }
        // A list of concrete indices is fine (each code is one index's own candle); only the wildcard is refused.
        if (topicType == "trade.index" && filter == "*")
            throw new ValidationException("trade.index intervals need one concrete index, not a wildcard");
        return $"{topic}@{text}";
    }

    public static List<string> BuildMany(string topicType, IEnumerable<string>? filters, string? interval = null)
    {
        var list = filters?.ToList() ?? [];
        if (list.Count == 0)
            throw new ValidationException("at least one symbol is required");
        return list.Select(f => Build(topicType, f, interval)).ToList();
    }
}
