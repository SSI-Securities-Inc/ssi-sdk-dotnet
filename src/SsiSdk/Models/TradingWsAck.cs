using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

// Namespace SsiSdk (not SsiSdk.Models, like TradingWsResponse): the counts here are topic counts, not order quantities,
// and a surface test walks SsiSdk.Models for int quantity properties.
namespace SsiSdk;

/// <summary>The refusal categories the server writes after the summary of a SUBSCRIBE ack.</summary>
public static class SubscribeRejectCategory
{
    public const string Invalid = "Invalid";
    public const string DeniedScope = "Denied (scope)";
    public const string DeniedAccount = "Denied (account)";
    public const string LimitReached = "Rejected (subscription limit reached)";
}

/// <summary>One refusal category of a subscribe ack.</summary>
/// <param name="Category">One of the <see cref="SubscribeRejectCategory"/> values.</param>
/// <param name="Count">
/// How many topics fell in this category: the number the server gave for <c>Rejected</c>, or the number of names it
/// listed (counted, never kept) for the others. Null when it could not be read.
/// </param>
public sealed record RejectedCategory(string Category, int? Count);

/// <summary>
/// The typed result of a subscribe that waited for its ack (<see cref="TradingWsClient.SubscribeWithAckAsync"/>).
/// <para>
/// Built from the TEXT of the server's ack: the server gives no structured field for refused topics, so the parse is
/// best effort and may stop matching if the wording changes. The server writes the NAMES of refused topics (they carry
/// an account number) into the text for <c>Invalid</c>, <c>Denied (scope)</c> and <c>Denied (account)</c>, and only a count
/// for <c>Rejected (subscription limit reached)</c>. FAIL CLOSED: server text is never handed to the caller; every
/// string here is a fixed word of the SDK or a number. Text the SDK does not recognise is dropped and flagged with
/// <see cref="Unparsed"/>.
/// </para>
/// </summary>
public sealed record SubscribeAckResult
{
    /// <summary>Echo of the method sent (<c>SUBSCRIBE</c>), cleaned.</summary>
    public string Method { get; init; } = "";

    /// <summary>Echo of the channel sent (for example <c>TRADING</c>), cleaned.</summary>
    public string Channel { get; init; } = "";

    /// <summary>
    /// Allowlist: only <c>ok</c> or <c>error</c> (after trim, ignoring ASCII case, returned in lower case), else
    /// <c>unknown</c> (a fixed word, never server text) with <see cref="Unparsed"/>. <c>error</c> and <c>unknown</c> are
    /// thrown by <c>SubscribeWithAckAsync</c> as <see cref="TradingWsError"/>, so a result it returns is <c>ok</c>.
    /// </summary>
    public string Status { get; init; } = "";

    /// <summary>
    /// A summary BUILT BY THE SDK from the parts of the server text it recognised, for example
    /// <c>Subscribed to 2 topic(s). Denied (account): 1 topic(s)</c>; empty when nothing was recognised. It is never the
    /// server text and holds no topic name. Do not branch on it: use <see cref="Subscribed"/>, <see cref="Rejected"/>, <see cref="Partial"/>.
    /// </summary>
    public string Message { get; init; } = "";

    /// <summary><c>N</c> of <c>Subscribed to N topic(s)</c> (it also counts duplicate topics); null when not found.</summary>
    public int? Subscribed { get; init; }

    /// <summary>Refusal categories found in the text (text based); empty when none.</summary>
    public IReadOnlyList<RejectedCategory> Rejected { get; init; } = [];

    /// <summary>The status is <c>ok</c> but at least one topic was refused: the subscribe only partly worked.</summary>
    public bool Partial { get; init; }

    /// <summary>
    /// True when part of the server text was NOT recognised and was dropped (wording changed, text not a string, or a
    /// status that is not <c>ok</c>/<c>error</c>). The dropped text may have held topic names, so it is not exposed;
    /// treat the result as incomplete and check the subscription by other means.
    /// </summary>
    public bool Unparsed { get; init; }
}

/// <summary>Reads a subscribe ack frame into a <see cref="SubscribeAckResult"/>. Internal; never throws.</summary>
internal static class SubscribeAckParser
{
    /// <summary>Longest message built (UTF-16 units).</summary>
    internal const int MaxMessageChars = 200;

    /// <summary>The status of an ack whose status is off the allowlist: a fixed word, never server text.</summary>
    internal const string UnknownStatus = "unknown";

    private const int MaxStatusChars = 32;
    private const int MaxEchoChars = 64;

    // NonBacktracking: linear time whatever the (server controlled) text; no ReDoS on a huge message.
    // The "." and the spaces before the category are matched; the body up to the next marker is cut by hand.
    private static readonly Regex Marker = new(
        @"\.\s*(Invalid|Denied \(scope\)|Denied \(account\)|Rejected \(subscription limit reached\)):\s*",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly Regex SubscribedHead = new(
        @"^Subscribed to (\d{1,9}) topic\(s\)\.?", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly Regex CountBody = new(
        @"^(\d{1,9})\s+topic\(s\)\.?", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly string[] KnownHeads =
    [
        "No valid topics to subscribe",
        "Only TRADING channel is supported",
        "Unknown method",
    ];

    /// <summary>Control, format (bidi, zero width), line/paragraph separators and lone surrogates are removed.</summary>
    internal static string StripUnsafe(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var rune in EnumerateRunesLenient(text))
        {
            // Invisible characters by value too, in case the runtime's category table differs (zero width, bidi, BOM).
            if (rune.Value is >= 0x200B and <= 0x200F or >= 0x202A and <= 0x202E or >= 0x2060 and <= 0x206F or 0xFEFF or 0x2028 or 0x2029)
                continue;
            switch (Rune.GetUnicodeCategory(rune))
            {
                case UnicodeCategory.Control:
                case UnicodeCategory.Format:
                case UnicodeCategory.LineSeparator:
                case UnicodeCategory.ParagraphSeparator:
                case UnicodeCategory.Surrogate:
                    continue;
            }
            builder.Append(rune.ToString());
        }
        return builder.ToString();
    }

    // Lone surrogates are skipped instead of becoming U+FFFD.
    private static IEnumerable<Rune> EnumerateRunesLenient(string text)
    {
        var i = 0;
        while (i < text.Length)
        {
            if (Rune.DecodeFromUtf16(text.AsSpan(i), out var rune, out var used) == System.Buffers.OperationStatus.Done)
                yield return rune;
            i += Math.Max(used, 1);
        }
    }

    /// <summary>Strip, trim and cut to <paramref name="max"/> UTF-16 units on a character edge.</summary>
    internal static string Clean(string? text, int max = MaxMessageChars)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var builder = new StringBuilder(Math.Min(text.Length, max));
        var units = 0;
        // Only the first `max + 64` units can matter after the strip; keeps a huge text cheap.
        var probe = text.Length > max * 8 ? text[..(max * 8)] : text;
        foreach (var rune in StripUnsafe(probe).Trim().EnumerateRunes())
        {
            if (units + rune.Utf16SequenceLength > max) break;
            builder.Append(rune.ToString());
            units += rune.Utf16SequenceLength;
        }
        return builder.ToString().TrimEnd();
    }

    /// <summary>Only <c>ok</c> / <c>error</c> (ASCII, case-insensitive, after trim) pass; the rest is <c>unknown</c>.</summary>
    internal static string ReadStatus(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String) return UnknownStatus;
        var text = value.GetString();
        if (text is null || text.Length > MaxStatusChars) return UnknownStatus;
        var trimmed = text.Trim();
        if (AsciiEquals(trimmed, "ok")) return "ok";
        if (AsciiEquals(trimmed, "error")) return "error";
        return UnknownStatus;
    }

    // Plain ASCII fold on purpose: no culture rules, no special folding of non-ASCII look-alikes.
    private static bool AsciiEquals(string value, string lower)
    {
        if (value.Length != lower.Length) return false;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c is >= 'A' and <= 'Z') c = (char)(c + 32);
            if (c != lower[i]) return false;
        }
        return true;
    }

    private static string Echo(JsonElement frame, string key) =>
        frame.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? Clean(value.GetString(), MaxEchoChars) : "";

    private static int CountNames(string body)
    {
        var count = 0;
        var seen = false;
        foreach (var c in body)
        {
            if (c == ',')
            {
                if (seen) count++;
                seen = false;
            }
            else if (!char.IsWhiteSpace(c)) seen = true;
        }
        return seen ? count + 1 : count;
    }

    private static string Describe(RejectedCategory item) =>
        item.Count is null ? item.Category : $"{item.Category}: {item.Count.Value.ToString(CultureInfo.InvariantCulture)} topic(s)";

    private sealed record Analysis(
        string Message, int? Subscribed, List<RejectedCategory> Rejected, bool Unparsed);

    /// <summary>
    /// The error text for a frame that looks like a subscribe ack but carries <c>code</c> + <c>msg</c> (so the reader
    /// treats it as a rejection): built from the recognised parts only, same rule as the ack message; a fixed text
    /// when nothing is recognised. Never the server text.
    /// </summary>
    internal static string RejectionText(JsonElement frame)
    {
        try
        {
            var raw = frame.TryGetProperty("msg", out var a) && a.ValueKind == JsonValueKind.String && a.GetString()!.Length != 0
                ? a
                : (frame.TryGetProperty("message", out var b) ? b : default);
            var message = Analyze(raw).Message;
            return message.Length == 0 ? "subscribe refused by the server" : message;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException)
        {
            // A string with a lone surrogate escape cannot be read: fail closed to a fixed text.
            return "subscribe refused by the server";
        }
    }

    /// <summary>The error code of such a frame: digits only (server codes are numeric, up to 12), else a fixed word, so no text can ride in it.</summary>
    internal static string RejectionCode(string? code)
    {
        if (string.IsNullOrEmpty(code) || code.Length > 12) return "REJECTED";
        foreach (var c in code)
            if (c is < '0' or > '9') return "REJECTED";
        return code;
    }

    /// <summary>Builds the result; the message is made of fixed words and numbers only.</summary>
    internal static SubscribeAckResult FromFrame(JsonElement frame)
    {
        // JsonElement.GetString() throws InvalidOperationException on a JSON string with a lone surrogate escape (\ud800).
        // FAIL CLOSED: any read failure makes the whole ack "unknown" (so the caller gets SUBSCRIBE_ERROR), never an exception.
        try { return Build(frame); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException)
        {
            return new SubscribeAckResult { Status = UnknownStatus, Unparsed = true };
        }
    }

    private static SubscribeAckResult Build(JsonElement frame)
    {
        var analysis = Analyze(frame.TryGetProperty("message", out var m) ? m : default);
        var status = frame.TryGetProperty("status", out var s) ? ReadStatus(s) : UnknownStatus;
        return new SubscribeAckResult
        {
            Method = Echo(frame, "method"),
            Channel = Echo(frame, "channel"),
            Status = status,
            Message = analysis.Message,
            Subscribed = analysis.Subscribed,
            Rejected = analysis.Rejected,
            Partial = status == "ok" && analysis.Rejected.Count > 0,
            Unparsed = analysis.Unparsed || status == UnknownStatus,
        };
    }

    private static Analysis Analyze(JsonElement raw)
    {
        var isText = raw.ValueKind == JsonValueKind.String;
        // A message that is neither text nor empty cannot be read: dropped and flagged.
        var odd = !isText && raw.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null);
        var text = isText ? StripUnsafe(raw.GetString() ?? "") : "";

        var rejected = new List<RejectedCategory>();
        var stray = false;
        var head = text;
        var matches = Marker.Matches(text);
        if (matches.Count > 0)
        {
            head = text[..matches[0].Index];
            for (var i = 0; i < matches.Count; i++)
            {
                var match = matches[i];
                var category = match.Groups[1].Value;
                var start = match.Index + match.Length;
                var end = i + 1 < matches.Count ? matches[i + 1].Index : text.Length;
                var body = text[start..end].Trim();
                int? count = null;
                if (category == SubscribeRejectCategory.LimitReached)
                {
                    var found = CountBody.Match(body);
                    if (found.Success) count = int.Parse(found.Groups[1].Value, CultureInfo.InvariantCulture);
                    // anything but "N topic(s)" is unknown text: dropped and flagged
                    if (!found.Success || body[found.Length..].Trim().Length != 0) stray = true;
                }
                else if (body.Length != 0)
                {
                    count = CountNames(body);
                }
                rejected.Add(new RejectedCategory(category, count));
            }
        }

        var headText = "";
        int? subscribed = null;
        var headUnparsed = false;
        var trimmedHead = head.Trim();
        if (trimmedHead.Length != 0)
        {
            var found = SubscribedHead.Match(trimmedHead);
            if (found.Success)
            {
                subscribed = int.Parse(found.Groups[1].Value, CultureInfo.InvariantCulture);
                headText = $"Subscribed to {subscribed.Value.ToString(CultureInfo.InvariantCulture)} topic(s)";
                headUnparsed = trimmedHead[found.Length..].Trim().Length != 0;
            }
            else
            {
                var known = KnownHeads.FirstOrDefault(k => trimmedHead == k || trimmedHead == k + ".");
                if (known is not null) headText = known;
                else headUnparsed = true;
            }
        }

        var parts = new List<string>();
        if (headText.Length != 0) parts.Add(headText);
        parts.AddRange(rejected.Select(Describe));
        return new Analysis(Clean(string.Join(". ", parts)), subscribed, rejected, odd || stray || headUnparsed);
    }
}
