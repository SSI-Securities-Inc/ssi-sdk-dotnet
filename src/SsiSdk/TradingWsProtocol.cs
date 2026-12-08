using System.Security.Cryptography;
using System.Text.Json;
using SsiSdk.Internal;

namespace SsiSdk;

/// <summary>A success frame: <c>{"id","method","status":200,"result","rateLimit",...}</c>.</summary>
public sealed class TradingWsResponse
{
    public string Id { get; init; } = "";
    public string Method { get; init; } = "";
    public int Status { get; init; } = 200;

    /// <summary>The <c>result</c> member; Undefined when the frame had none.</summary>
    public JsonElement Result { get; init; }

    /// <summary>Quota the server reported with this frame (limit / remaining / resetMs).</summary>
    public IReadOnlyDictionary<string, JsonElement> RateLimit { get; init; } = new Dictionary<string, JsonElement>();

    public long? ReceivedTime { get; init; }

    /// <summary>
    /// Server-side processing time in milliseconds (the server rounds to 2 decimals); null when the frame has none.
    /// Like <see cref="ReceivedTime"/>, it is only on frames that answer a command directly, not on pushes or acks.
    /// </summary>
    public double? ServerProcessingTime { get; init; }

    internal static TradingWsResponse FromFrame(JsonElement frame)
    {
        var rate = new Dictionary<string, JsonElement>();
        if (frame.TryGetProperty("rateLimit", out var rl) && rl.ValueKind == JsonValueKind.Object)
            foreach (var p in rl.EnumerateObject()) rate[p.Name] = p.Value.Clone();
        long? received = null;
        if (frame.TryGetProperty("receivedTime", out var rt) && rt.ValueKind == JsonValueKind.Number && rt.TryGetInt64(out var r))
            received = r;
        double? processing = null;
        if (frame.TryGetProperty("serverProcessingTime", out var sp) && sp.ValueKind == JsonValueKind.Number
            && sp.TryGetDouble(out var ms) && double.IsFinite(ms))
            processing = ms;
        return new TradingWsResponse
        {
            Id = StringOf(frame, "id"),
            Method = StringOf(frame, "method"),
            Status = StatusOf(frame, 200),
            Result = frame.TryGetProperty("result", out var res) ? res.Clone() : default,
            RateLimit = rate,
            ReceivedTime = received,
            ServerProcessingTime = processing,
        };
    }

    internal static string StringOf(JsonElement frame, string name) =>
        frame.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null
            ? (v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ToString())
            : "";

    internal static int StatusOf(JsonElement frame, int fallback)
    {
        if (!frame.TryGetProperty("status", out var s)) return fallback;
        if (s.ValueKind == JsonValueKind.Number && s.TryGetInt32(out var n)) return n;
        if (s.ValueKind == JsonValueKind.String && int.TryParse(s.GetString(), out var m)) return m;
        return 0;
    }
}

/// <summary>Kinds a <see cref="TradingEvent"/> topic can have, from its prefix.</summary>
public static class TradingEventKind
{
    /// <summary>Topic starts with <c>order.</c>.</summary>
    public const string Order = "order";

    /// <summary>Topic starts with <c>portfolio.</c>.</summary>
    public const string Portfolio = "portfolio";

    /// <summary>Any other topic; never an error.</summary>
    public const string Unknown = "unknown";
}

/// <summary>
/// A broadcast frame of the trading socket: <c>{"channel","topic","data"}</c> (no <c>id</c>).
/// <see cref="Data"/> stays the raw JSON; this class does not parse it. The topic carries the account
/// number, so neither <see cref="Topic"/> nor <see cref="Data"/> is written to logs or <c>ToString</c>.
/// </summary>
public sealed class TradingEvent
{
    public string Channel { get; init; } = "";

    public string Topic { get; init; } = "";

    /// <summary>The <c>data</c> member as sent; Undefined when the frame had none.</summary>
    public JsonElement Data { get; init; }

    /// <summary><see cref="TradingEventKind"/> of <see cref="Topic"/>.</summary>
    public string Kind => KindOf(Topic);

    /// <summary>Kind by topic prefix (<c>order.</c>, <c>portfolio.</c>); anything else is <see cref="TradingEventKind.Unknown"/>.</summary>
    public static string KindOf(string? topic)
    {
        if (string.IsNullOrEmpty(topic)) return TradingEventKind.Unknown;
        if (topic.StartsWith("order.", StringComparison.OrdinalIgnoreCase)) return TradingEventKind.Order;
        if (topic.StartsWith("portfolio.", StringComparison.OrdinalIgnoreCase)) return TradingEventKind.Portfolio;
        return TradingEventKind.Unknown;
    }

    /// <summary>
    /// Reads a frame given to <see cref="TradingWsClient.OnEvent"/> as a broadcast event; null when it has no
    /// string <c>channel</c> and <c>topic</c> (for example a late command reply). Frames of another shape (not an object,
    /// missing or non-string <c>channel</c>/<c>topic</c>) give null. It can still throw <see cref="InvalidOperationException"/>
    /// when <c>channel</c> or <c>topic</c> is a string that cannot be decoded (for example a lone surrogate escape such as \ud800).
    /// The reader of the connection is not affected (it keeps running); only the caller's own <see cref="TradingWsClient.OnEvent"/>
    /// handler sees the exception, so catch it there if frames from the server may be malformed.
    /// </summary>
    public static TradingEvent? FromFrame(JsonElement frame)
    {
        if (frame.ValueKind != JsonValueKind.Object) return null;
        if (!frame.TryGetProperty("channel", out var channel) || channel.ValueKind != JsonValueKind.String) return null;
        if (!frame.TryGetProperty("topic", out var topic) || topic.ValueKind != JsonValueKind.String) return null;
        return new TradingEvent
        {
            Channel = channel.GetString() ?? "",
            Topic = topic.GetString() ?? "",
            Data = frame.TryGetProperty("data", out var data) ? data.Clone() : default,
        };
    }

    public override string ToString() => $"TradingEvent(Kind={Kind})";
}

internal static class TradingWsProtocol
{
    /// <summary>Methods the server requires a signature for (matched case-insensitively).</summary>
    public static readonly HashSet<string> MutatingMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "order.place", "order.amend", "order.cancel", "order.batchnew", "order.batchcancel", "fco.place", "fco.cancel",
    };

    public static readonly HashSet<string> SignatureCodes = ["401006", "401008", "401013"];

    public static bool IsMutating(string method) => MutatingMethods.Contains(method);

    /// <summary>Compact JSON of the params; this exact text is signed and sent.</summary>
    public static string ParamsText(object? parameters) => JsonSerializer.Serialize(parameters);

    public static string NewRequestId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();

    /// <summary>One command frame: <c>{"id","method","params"[,"signature"],"timestamp"}</c>.</summary>
    public static string BuildCommand(
        string method, object? parameters, string? privateKey, string requestId, long timestampMs, string encoding = "base64")
    {
        if (string.IsNullOrEmpty(requestId))
            throw new WebSocketException("a command needs a non-empty id");
        var paramsText = ParamsText(parameters);
        var signaturePart = "";
        if (IsMutating(method))
        {
            if (string.IsNullOrEmpty(privateKey))
                throw new WebSocketException("private_key is required for trading commands that change state");
            signaturePart = ",\"signature\":" + JsonSerializer.Serialize(Crypto.Sign(paramsText, privateKey, encoding));
        }
        return "{\"id\":" + JsonSerializer.Serialize(requestId)
            + ",\"method\":" + JsonSerializer.Serialize(method)
            + ",\"params\":" + paramsText
            + signaturePart
            + ",\"timestamp\":" + timestampMs.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "}";
    }

    /// <summary>
    /// Returns the frame, or throws <see cref="TradingWsError"/> for an error frame. <paramref name="encodingHint"/>
    /// ("auto", "hex" or "base64") only adds a hint to the message of a refused signature; the code stays the server's.
    /// </summary>
    public static JsonElement Unwrap(JsonElement frame, string? encodingHint = null)
    {
        var hasError = frame.TryGetProperty("error", out var error)
            && error.ValueKind is not (JsonValueKind.Null or JsonValueKind.False or JsonValueKind.Undefined);
        var status = TradingWsResponse.StatusOf(frame, 200);
        if (!hasError && status < 400) return frame;

        var code = "";
        var message = "";
        if (hasError && error.ValueKind == JsonValueKind.Object)
        {
            code = TradingWsResponse.StringOf(error, "code");
            message = TradingWsResponse.StringOf(error, "message");
        }
        if (encodingHint == "auto" && SignatureCodes.Contains(code))
        {
            message += " (signature rejected: signed as hex, the command was not resent; check that "
                + "Config.PrivateKey is the key registered for this API key)";
        }
        else if (!string.IsNullOrEmpty(encodingHint) && SignatureCodes.Contains(code))
        {
            var other = encodingHint == "base64" ? "hex" : "base64";
            message += $" (signature rejected: signed as {encodingHint}; if every signed command fails "
                + $"this way set SignatureEncoding = \"{other}\" on the trading WS client)";
        }
        throw new TradingWsError(status, code, message);
    }

    /// <summary>A post-upgrade refusal: <c>{"code": 401|403|429|500, "msg": ...}</c> with no id.</summary>
    public static bool IsRejection(JsonElement frame) =>
        !frame.TryGetProperty("id", out _) && frame.TryGetProperty("code", out _)
        && (frame.TryGetProperty("msg", out _) || frame.TryGetProperty("message", out _));

    public static TradingWsError RejectionError(JsonElement frame)
    {
        var status = 0;
        if (frame.TryGetProperty("code", out var c))
        {
            if (c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var n)) status = n;
            else if (c.ValueKind == JsonValueKind.String && int.TryParse(c.GetString(), out var m)) status = m;
        }
        var message = TradingWsResponse.StringOf(frame, "msg");
        if (message.Length == 0) message = TradingWsResponse.StringOf(frame, "message");
        return new TradingWsError(status, TradingWsResponse.StringOf(frame, "code"), message);
    }

    /// <summary>The frame as an object, or null when it is not JSON (content is never logged).</summary>
    public static JsonElement? Decode(string raw)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            return doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
