using System.Globalization;
using System.Text;

namespace SsiSdk;

/// <summary>
/// Why a WebSocket was closed, as the peer reported it (or as the SDK saw the drop).
/// Handed to <c>OnClose</c> and kept as <c>LastCloseInfo</c>.
/// The reason text comes from the server: it is NOT a contract, so do not branch on its wording. It is cut to
/// <see cref="MaxReasonChars"/> characters (and <see cref="MaxReasonBytes"/> UTF-8 bytes) and stripped of control
/// characters, so it is safe to log.
/// </summary>
public sealed record CloseInfo
{
    /// <summary>Longest reason kept, in characters.</summary>
    public const int MaxReasonChars = 120;

    /// <summary>Longest reason kept, in UTF-8 bytes (the WebSocket close-frame limit).</summary>
    public const int MaxReasonBytes = 123;

    /// <summary>Code used when the socket dropped without a close frame (RFC 6455 "abnormal closure").</summary>
    public const int AbnormalClosure = 1006;

    /// <summary>The close status code; 0 when the peer sent none.</summary>
    public int Code { get; }

    /// <summary>The close reason, shortened and cleaned; never null (empty when the peer sent none).</summary>
    public string Reason { get; }

    public CloseInfo(int code, string? reason = null)
    {
        Code = code;
        Reason = Clean(reason);
    }

    /// <summary>True for 1000 (normal) and 1001 (going away): an ordinary close, not worth a warning.</summary>
    public bool IsNormal => Code is 1000 or 1001;

    /// <summary>"code 1008, reason \"...\"" (the reason part only when there is one); empty when there is nothing to say.</summary>
    internal string Describe()
    {
        var code = Code != 0 ? $"code {Code.ToString(CultureInfo.InvariantCulture)}" : "";
        if (Reason.Length == 0) return code;
        var reason = $"reason \"{Reason}\"";
        return code.Length == 0 ? reason : $"{code}, {reason}";
    }

    internal static string Clean(string? reason)
    {
        if (string.IsNullOrEmpty(reason)) return "";
        var builder = new StringBuilder(Math.Min(reason.Length, MaxReasonChars));
        var chars = 0;
        var bytes = 0;
        foreach (var rune in reason.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            // Control, format (e.g. bidi overrides), line/paragraph separators and unpaired surrogates: dropped.
            if (category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator or UnicodeCategory.OtherNotAssigned
                || rune.Value == 0xFFFD)
                continue;
            var runeBytes = rune.Utf8SequenceLength;
            var runeChars = rune.Utf16SequenceLength;
            if (chars + runeChars > MaxReasonChars || bytes + runeBytes > MaxReasonBytes) break;
            builder.Append(rune.ToString());
            chars += runeChars;
            bytes += runeBytes;
        }
        return builder.ToString().Trim();
    }
}
