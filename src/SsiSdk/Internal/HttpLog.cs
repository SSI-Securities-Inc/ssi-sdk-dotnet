using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace SsiSdk.Internal;

/// <summary>
/// DEBUG lines for REST calls: one request line and one response line per HTTP send, with sensitive values masked
/// BEFORE anything is handed to the logger. Nothing here runs unless the log level is DEBUG, and nothing here may
/// throw into the caller: any failure while masking prints a fixed text instead of the raw value.
/// </summary>
internal static class HttpLog
{
    internal const string Redacted = "[redacted]";
    internal const string BodyFailed = "[redacted: unable to log body]";
    internal const string HeadersFailed = "[redacted: unable to log headers]";
    internal const string QueryFailed = "[redacted: unable to log query]";
    internal const string AuthBody = "[redacted: auth body]";

    /// <summary>Longest text (UTF-8 bytes, after masking) of one body, query or header field in a line.</summary>
    internal const int MaxFieldBytes = 4096;

    /// <summary>A body above this many bytes is not masked at all (it is skipped).</summary>
    internal const int MaxBodyBytes = 4 * 1024 * 1024;

    /// <summary>JSON nested deeper than this is not logged.</summary>
    internal const int MaxJsonDepth = 64;

    /// <summary>Time one line may spend on masking; over it the field fails closed.</summary>
    internal static readonly TimeSpan MaskBudget = TimeSpan.FromMilliseconds(250);

    private const string DownloadPath = "/api/v3/data/download";
    private const string ListPath = "/api/v3/data/file";
    private const string PartialMask = "***";
    private const int PartialKeep = 3;

    private static readonly Logger Log = new("ssi_sdk.transport.rest");

    /// <summary>True when the log level is DEBUG. Checked first, before any text for a line is built.</summary>
    internal static bool Enabled => Logger.IsDebugEnabled;

    // ---- what is masked (one place; add names here) ---------------------------------------------------------------

    /// <summary>
    /// A key whose normalized name (lower case, without '_' and '-') contains one of these has its value replaced
    /// completely. Matching a part of the name is deliberate: it errs on the side of masking too much.
    /// </summary>
    internal static readonly string[] FullKeyParts =
    [
        "password", "passwd", "pwd", "secret", "token", "key", "signature", "otp", "pin", "session",
        "authorization", "cookie", "datalink", "bearer", "transactionid",
        "username", "clientid", "deviceid", "idnumber", "identity", "idcard", "passport", "cccd", "cmnd",
    ];

    /// <summary>Account-number keys: the value keeps its last three characters (the rest becomes a fixed mark).</summary>
    internal static readonly string[] AccountKeyParts = ["accountno", "accountnumber", "accountid", "acctno", "custody"];

    /// <summary>Account-number keys that must match the whole normalized name.</summary>
    internal static readonly string[] AccountKeyExact = ["account", "accounts"];

    /// <summary>The only headers whose value is shown (the value still goes through the masking). Any other header shows its name only.</summary>
    internal static readonly HashSet<string> SafeHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Content-Type", "Content-Length", "Content-Encoding", "Accept", "Accept-Language", "Accept-Encoding",
        "User-Agent", "Retry-After", "Date",
        "X-RateLimit-Limit", "X-RateLimit-Remaining", "X-RateLimit-Reset",
        "X-Request-Id", "X-Correlation-Id", "X-Trace-Id", "Request-Id", "Traceparent",
    };

    private static readonly string[] TradingPrefixes = ["/api/v3/trading"];

    // ---- tags of a download run (set by the caller, read by the call) ---------------------------------------------

    internal sealed class Ctx
    {
        public int Seg, SegCount, File, FileCount, Try;
    }

    private static readonly AsyncLocal<Ctx?> Current = new();

    internal readonly struct Scope : IDisposable
    {
        private readonly Ctx? _previous;
        private readonly bool _active;

        internal Scope(Ctx? previous)
        {
            _previous = previous;
            _active = true;
        }

        public void Dispose()
        {
            if (_active) Current.Value = _previous;
        }
    }

    /// <summary>
    /// Marks the REST calls made inside the scope with a list-step tag (<paramref name="seg"/> &gt; 0), a file tag
    /// (<paramref name="file"/> &gt; 0; <paramref name="fileCount"/> &lt;= 0 prints "?") and the try number.
    /// A no-op when DEBUG is off.
    /// </summary>
    internal static Scope Push(int seg, int segCount, int file, int fileCount, int tryNo)
    {
        if (!Enabled) return default;
        var previous = Current.Value;
        Current.Value = new Ctx { Seg = seg, SegCount = segCount, File = file, FileCount = fileCount, Try = tryNo };
        return new Scope(previous);
    }

    private static string TagOf(Ctx? cx)
    {
        if (cx is null) return string.Empty;
        var sb = new StringBuilder();
        if (cx.Seg > 0)
            sb.Append("[seg ").Append(Num(cx.Seg)).Append('/').Append(Num(cx.SegCount)).Append(']');
        if (cx.File > 0)
            sb.Append("[file ").Append(Num(cx.File)).Append('/').Append(cx.FileCount > 0 ? Num(cx.FileCount) : "?").Append(']');
        if (sb.Length > 0) sb.Append(' ');
        return sb.ToString();
    }

    private static string Num(long v) => v.ToString(CultureInfo.InvariantCulture);

    // ---- one REST call --------------------------------------------------------------------------------------------

    internal sealed class Call
    {
        internal Call(string method, string path, string tag, int baseTry, bool download, bool auth)
        {
            Method = method;
            Path = path;
            Tag = tag;
            BaseTry = baseTry < 1 ? 1 : baseTry;
            Download = download;
            Auth = auth;
        }

        internal string Method { get; }
        internal string Path { get; }
        internal string Tag { get; }
        internal int BaseTry { get; }
        internal bool Download { get; }
        internal bool Auth { get; }
        internal int Sends;
        internal int Try = 1;
        internal long Start;
        internal bool Sent;
        internal bool ResponseLogged;
    }

    /// <summary>Starts the log of one <c>RequestAsync</c> call; null when DEBUG is off (nothing else then runs).</summary>
    internal static Call? Begin(HttpMethod method, string path)
    {
        if (!Enabled) return null;
        try
        {
            var cut = path.AsSpan().IndexOfAny('?', '#');
            var only = cut >= 0 ? path[..cut] : path;
            return new Call(method.Method, only, TagOf(Current.Value), Current.Value?.Try ?? 1, false, IsAuthPath(only));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Starts the log of one file download (metadata only); null when DEBUG is off.</summary>
    internal static Call? BeginDownload(Uri uri)
    {
        if (!Enabled) return null;
        try
        {
            var path = string.Equals(uri.AbsolutePath, DownloadPath, StringComparison.OrdinalIgnoreCase)
                ? DownloadPath : Redacted;
            return new Call("GET", path, TagOf(Current.Value), Current.Value?.Try ?? 1, true, false);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool IsAuthPath(string path) =>
        string.Equals(path, Constants.EpAccessToken, StringComparison.OrdinalIgnoreCase)
        || string.Equals(path, Constants.EpRefreshToken, StringComparison.OrdinalIgnoreCase)
        || string.Equals(path, Constants.EpRequestOtp, StringComparison.OrdinalIgnoreCase);

    private static string TryText(Call c) => c.Try >= 2 ? " try=" + Num(c.Try) : string.Empty;

    private static void Write(string line)
    {
        try
        {
            Log.Debug(line);
        }
        catch (Exception)
        {
            // A log line must never break the call.
        }
    }

    private static long NewDeadline() => Stopwatch.GetTimestamp() + Stopwatch.Frequency / 4;

    private static long ElapsedMs(Call c) =>
        c.Start == 0 ? 0 : (Stopwatch.GetTimestamp() - c.Start) * 1000 / Stopwatch.Frequency;

    /// <summary>Prints the request line of one REST send and starts the clock. Call right before the send.</summary>
    internal static void Request(Call? c, HttpRequestMessage request, HttpRequestHeaders defaults, string? query, string? body)
    {
        if (c is null) return;
        try
        {
            c.Try = c.BaseTry + c.Sends;
            c.Sends++;
            c.Sent = true;
            c.ResponseLogged = false;
            var deadline = NewDeadline();

            string path;
            try { path = PathField(c, deadline); } catch (Exception) { path = Redacted; }

            string q;
            try { q = QueryField(query, deadline); } catch (Exception) { q = QueryFailed; }

            string h;
            try { h = HeadersField(RequestHeaders(request, defaults), deadline); } catch (Exception) { h = HeadersFailed; }

            long size = 0;
            string b;
            try
            {
                size = body is null ? 0 : Encoding.UTF8.GetByteCount(body);
                b = BodyField(body, size, "application/json", c, true, deadline);
            }
            catch (Exception)
            {
                b = BodyFailed;
            }

            Write($"--> {c.Tag}{c.Method} {path} query={q} headers={h} body={b} size={Num(size)}{TryText(c)}");
        }
        catch (Exception)
        {
            // never throw into the caller
        }
        finally
        {
            c.Start = Stopwatch.GetTimestamp();
        }
    }

    /// <summary>Prints the response line, from the text the SDK already read (no second read).</summary>
    internal static void Response(Call? c, HttpResponseMessage response, string text)
    {
        if (c is null || c.ResponseLogged) return;
        c.ResponseLogged = true;
        try
        {
            var ms = ElapsedMs(c);
            var deadline = NewDeadline();

            string path;
            try { path = PathField(c, deadline); } catch (Exception) { path = Redacted; }

            string h;
            try { h = HeadersField(ResponseHeaders(response), deadline); } catch (Exception) { h = HeadersFailed; }

            long size = 0;
            string b;
            try
            {
                size = Encoding.UTF8.GetByteCount(text);
                b = BodyField(text, size, response.Content.Headers.ContentType?.MediaType, c, false, deadline);
            }
            catch (Exception)
            {
                b = BodyFailed;
            }

            Write($"<-- {c.Tag}{c.Method} {path} status={Num((int)response.StatusCode)} ms={Num(ms)} size={Num(size)} headers={h} body={b}{TryText(c)}");
        }
        catch (Exception)
        {
            // never throw into the caller
        }
    }

    /// <summary>Exception filter: prints an error line when the send failed before any response line. Always false (never catches).</summary>
    internal static bool Failure(Call? c, Exception ex)
    {
        if (c is null || !c.Sent || c.ResponseLogged) return false;
        c.ResponseLogged = true;
        try
        {
            var path = c.Download ? c.Path : SafePath(c);
            Write($"<-- {c.Tag}{c.Method} {path} error={ex.GetType().Name} ms={Num(ElapsedMs(c))}{TryText(c)}");
        }
        catch (Exception)
        {
            // never throw from a filter
        }
        return false;
    }

    private static string SafePath(Call c)
    {
        try { return PathField(c, NewDeadline()); } catch (Exception) { return Redacted; }
    }

    // ---- download step: method, path without query, status, size, time. Nothing else. ----------------------------

    /// <summary>Prints the request line of a file download and starts the clock. Call right before the send.</summary>
    internal static void DownloadRequest(Call? c)
    {
        if (c is null) return;
        try
        {
            c.Try = c.BaseTry + c.Sends;
            c.Sends++;
            c.Sent = true;
            c.ResponseLogged = false;
            Write($"--> {c.Tag}{c.Method} {c.Path}{TryText(c)}");
        }
        catch (Exception)
        {
            // never throw into the caller
        }
        finally
        {
            c.Start = Stopwatch.GetTimestamp();
        }
    }

    /// <summary>Prints the response line of a file download (status, size written or announced, time since the send).</summary>
    internal static void DownloadResponse(Call? c, int status, long size)
    {
        if (c is null || c.ResponseLogged) return;
        c.ResponseLogged = true;
        try
        {
            Write($"<-- {c.Tag}{c.Method} {c.Path} status={Num(status)} ms={Num(ElapsedMs(c))} size={Num(size < 0 ? 0 : size)}{TryText(c)}");
        }
        catch (Exception)
        {
            // never throw into the caller
        }
    }

    // ---- fields ---------------------------------------------------------------------------------------------------

    private static string PathField(Call c, long deadline)
    {
        if (c.Download) return c.Path;
        return Truncate(Sanitize(c.Path, deadline, false, false));
    }

    private static string QueryField(string? query, long deadline)
    {
        if (string.IsNullOrEmpty(query)) return "-";
        return "\"" + Truncate(Sanitize(query, deadline, false, false)) + "\"";
    }

    private static string BodyField(string? text, long bytes, string? mediaType, Call c, bool isRequest, long deadline)
    {
        if (string.IsNullOrEmpty(text)) return "-";
        if (c.Auth) return AuthBody;
        if (bytes > MaxBodyBytes) return "[body skipped: " + Num(bytes) + " bytes]";
        if (!IsTextual(mediaType, text)) return "[binary " + Num(bytes) + " bytes]";
        var maskCode = isRequest && StartsWithAny(c.Path, TradingPrefixes);
        // The answer of the list step carries download links: a URL there is dropped whole, not only its query.
        var wholeUrl = !isRequest && c.Path.StartsWith(ListPath, StringComparison.OrdinalIgnoreCase);
        return Truncate(Sanitize(text, deadline, maskCode, true, wholeUrl, IsJsonType(mediaType)));
    }

    private static bool StartsWithAny(string s, string[] prefixes)
    {
        foreach (var p in prefixes)
        {
            if (s.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>JSON or text by its media type; with no media type only a body that looks like JSON counts as text.</summary>
    private static bool IsTextual(string? mediaType, string text)
    {
        if (string.IsNullOrWhiteSpace(mediaType))
        {
            foreach (var ch in text)
            {
                if (char.IsWhiteSpace(ch)) continue;
                return ch is '{' or '[';
            }
            return false;
        }
        var m = mediaType.Trim();
        return m.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
            || m.Equals("application/json", StringComparison.OrdinalIgnoreCase)
            || m.EndsWith("+json", StringComparison.OrdinalIgnoreCase)
            || m.Equals("application/xml", StringComparison.OrdinalIgnoreCase)
            || m.EndsWith("+xml", StringComparison.OrdinalIgnoreCase)
            || m.Equals("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsJsonType(string? mediaType)
    {
        if (string.IsNullOrWhiteSpace(mediaType)) return false;
        var m = mediaType.Trim();
        return m.Equals("application/json", StringComparison.OrdinalIgnoreCase)
            || m.EndsWith("+json", StringComparison.OrdinalIgnoreCase);
    }

    private static List<KeyValuePair<string, string>> RequestHeaders(HttpRequestMessage request, HttpRequestHeaders defaults)
    {
        var list = new List<KeyValuePair<string, string>>();
        foreach (var h in defaults) list.Add(new(h.Key, string.Join(", ", h.Value)));
        foreach (var h in request.Headers) list.Add(new(h.Key, string.Join(", ", h.Value)));
        if (request.Content is { } content)
        {
            foreach (var h in content.Headers)
            {
                if (!h.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                    list.Add(new(h.Key, string.Join(", ", h.Value)));
            }
            if (content.Headers.ContentLength is long len) list.Add(new("Content-Length", Num(len)));
        }
        return list;
    }

    private static List<KeyValuePair<string, string>> ResponseHeaders(HttpResponseMessage response)
    {
        var list = new List<KeyValuePair<string, string>>();
        foreach (var h in response.Headers) list.Add(new(h.Key, string.Join(", ", h.Value)));
        foreach (var h in response.Content.Headers) list.Add(new(h.Key, string.Join(", ", h.Value)));
        return list;
    }

    /// <summary>Header names with safe values shown, all others as "[redacted]"; sorted by name; one JSON line.</summary>
    private static string HeadersField(List<KeyValuePair<string, string>> raw, long deadline)
    {
        var merged = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in raw)
        {
            var key = Normalize(name);
            merged[key] = merged.TryGetValue(key, out var old) ? old + ", " + value : value;
        }

        var sb = new StringBuilder("{");
        var first = true;
        foreach (var (name, value) in merged)
        {
            string shown;
            if (name.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
                shown = value.TrimStart().StartsWith("bearer", StringComparison.OrdinalIgnoreCase) ? "Bearer " + Redacted : Redacted;
            else if (SafeHeaders.Contains(name))
                shown = Sanitize(value, deadline, false, false);
            else
                shown = Redacted;
            if (!first) sb.Append(',');
            first = false;
            AppendJsonString(sb, name);
            sb.Append(':');
            AppendJsonString(sb, shown);
        }
        sb.Append('}');
        return Truncate(sb.ToString());
    }

    private static void AppendJsonString(StringBuilder sb, string s)
    {
        sb.Append('"');
        foreach (var ch in s)
        {
            if (ch is '"' or '\\') sb.Append('\\');
            sb.Append(ch);
        }
        sb.Append('"');
    }

    /// <summary>Cuts to <see cref="MaxFieldBytes"/> UTF-8 bytes at a code-point boundary and says how many bytes went.</summary>
    internal static string Truncate(string s)
    {
        var total = Encoding.UTF8.GetByteCount(s);
        if (total <= MaxFieldBytes) return s;
        var bytes = 0;
        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];
            int width, units;
            if (c < 0x80) { width = 1; units = 1; }
            else if (c < 0x800) { width = 2; units = 1; }
            else if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { width = 4; units = 2; }
            else { width = 3; units = 1; }
            if (bytes + width > MaxFieldBytes) break;
            bytes += width;
            i += units;
        }
        return s[..i] + " [truncated " + Num(total - bytes) + " bytes]";
    }

    // ---- masking: one linear pass, no recursion --------------------------------------------------------------------

    /// <summary>
    /// Masks <paramref name="input"/> for the log. Throws when it cannot do so safely (JSON too deep, time budget
    /// spent); the caller then prints a fixed text instead. Cost is linear in the length of the input.
    /// </summary>
    internal static string Sanitize(string input, long deadline, bool maskCode, bool checkDepth, bool wholeUrl = false, bool jsonType = false)
    {
        // A body that is JSON by its media type or by its first character must be well-formed JSON; otherwise a name
        // followed by odd syntax could not be read reliably, so nothing of it is printed.
        if (checkDepth && (jsonType || StartsLikeJson(input)) && !IsWellFormedJson(input, deadline))
            throw new InvalidOperationException("json not well-formed");
        var text = Normalize(input);
        if (checkDepth && TooDeep(text))
            throw new InvalidOperationException("json too deep");
        if (LooksLikeJson(text)) text = MaskEscapedKeys(text, deadline, maskCode);
        var sb = new StringBuilder(text.Length + 16);
        Scan(text, sb, deadline, maskCode, wholeUrl);
        return Peel(sb.ToString(), deadline, maskCode, wholeUrl);
    }

    /// <summary>Number of times the text is decoded again (and scanned again) to find a value hidden behind an escape.</summary>
    private const int PeelPasses = 3;

    /// <summary>First character after an optional BOM and leading white space is '{' or '['.</summary>
    private static bool StartsLikeJson(string s)
    {
        var i = 0;
        if (s.Length > 0 && s[0] == '﻿') i++;
        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        return i < s.Length && (s[i] == '{' || s[i] == '[');
    }

    /// <summary>
    /// One forward pass with the standard reader: no tree, no recursion, depth <see cref="MaxJsonDepth"/>, no comments, no
    /// trailing commas, nothing after the root value. A UTF-8 BOM in front is ignored. Linear in the length of the text.
    /// </summary>
    private static bool IsWellFormedJson(string s, long deadline)
    {
        var all = Encoding.UTF8.GetBytes(s);
        var bytes = s.Length > 0 && s[0] == '﻿' ? all.AsSpan(3) : all.AsSpan();
        var options = new JsonReaderOptions
        {
            MaxDepth = MaxJsonDepth,
            CommentHandling = JsonCommentHandling.Disallow,
            AllowTrailingCommas = false,
        };
        var reader = new Utf8JsonReader(bytes, isFinalBlock: true, new JsonReaderState(options));
        try
        {
            var steps = 0;
            while (reader.Read())
            {
                if ((++steps & 0x3FFF) == 0) CheckBudget(deadline);
            }
        }
        catch (JsonException)
        {
            return false;
        }
        for (var p = (int)reader.BytesConsumed; p < bytes.Length; p++)
        {
            if (bytes[p] is not (0x20 or 0x09 or 0x0A or 0x0D)) return false;
        }
        return true;
    }

    private static bool LooksLikeJson(string t)
    {
        var i = 0;
        while (i < t.Length && t[i] == ' ') i++;
        return i < t.Length && (t[i] == '{' || t[i] == '[');
    }

    private static int HexVal(char c) =>
        c is >= '0' and <= '9' ? c - '0'
        : c is >= 'a' and <= 'f' ? c - 'a' + 10
        : c is >= 'A' and <= 'F' ? c - 'A' + 10
        : -1;

    private static bool TryHex(string s, int at, int count, out int value)
    {
        value = 0;
        if (at + count > s.Length) return false;
        for (var k = 0; k < count; k++)
        {
            var h = HexVal(s[at + k]);
            if (h < 0) return false;
            value = (value << 4) | h;
        }
        return true;
    }

    /// <summary>
    /// Takes off one layer of escaping: backslash forms (u + 4 hex digits, x + 2 hex digits, backslash, quotes, slash, the
    /// control letters) and percent forms (%XX read as UTF-8, %uXXXX). Anything else stays as it is. Returns the same string
    /// object when nothing was decoded. One linear pass, no recursion.
    /// </summary>
    private static string Unescape(string s, long deadline)
    {
        if (s.AsSpan().IndexOfAny('\\', '%') < 0) return s;
        var n = s.Length;
        var sb = new StringBuilder(n);
        var changed = false;
        var steps = 0;
        var i = 0;
        while (i < n)
        {
            if ((++steps & 0x3FFF) == 0) CheckBudget(deadline);
            var c = s[i];
            if (c == '\\' && i + 1 < n)
            {
                var d = s[i + 1];
                if (d == 'u' && TryHex(s, i + 2, 4, out var u)) { sb.Append((char)u); i += 6; changed = true; continue; }
                if (d == 'x' && TryHex(s, i + 2, 2, out var x)) { sb.Append((char)x); i += 4; changed = true; continue; }
                if (d is '\\' or '"' or '\'' or '/') { sb.Append(d); i += 2; changed = true; continue; }
                if (d is 'n' or 'r' or 't' or 'b' or 'f' or 'v') { sb.Append(' '); i += 2; changed = true; continue; }
            }
            else if (c == '%')
            {
                if (i + 1 < n && s[i + 1] is 'u' or 'U' && TryHex(s, i + 2, 4, out var pu))
                {
                    sb.Append((char)pu);
                    i += 6;
                    changed = true;
                    continue;
                }
                if (TryHex(s, i + 1, 2, out var first))
                {
                    var bytes = new List<byte> { (byte)first };
                    var p = i + 3;
                    while (p < n && s[p] == '%' && TryHex(s, p + 1, 2, out var more))
                    {
                        if ((++steps & 0x3FFF) == 0) CheckBudget(deadline);
                        bytes.Add((byte)more);
                        p += 3;
                    }
                    sb.Append(Encoding.UTF8.GetString(bytes.ToArray()));
                    i = p;
                    changed = true;
                    continue;
                }
            }
            sb.Append(c);
            i++;
        }
        return changed ? sb.ToString() : s;
    }

    /// <summary>
    /// A JSON member name written with escapes (a letter spelled as a backslash-u code) is the same member as the plain name. For such a name the
    /// decoded text is classified and, if sensitive, the value after it is masked here (the plain names are met by the scan).
    /// A name is a string followed by ':'. One linear pass over the strings, no tree, no recursion.
    /// </summary>
    private static string MaskEscapedKeys(string t, long deadline, bool maskCode)
    {
        if (t.IndexOf('\\') < 0) return t;
        var n = t.Length;
        StringBuilder? sb = null;
        var copied = 0;
        var i = 0;
        var steps = 0;
        while (i < n)
        {
            if ((++steps & 0x3FFF) == 0) CheckBudget(deadline);
            if (t[i] != '"') { i++; continue; }
            var s = i + 1;
            var p = s;
            var escaped = false;
            while (p < n && t[p] != '"')
            {
                if (t[p] == '\\') { escaped = true; p += 2; }
                else p++;
            }
            if (p >= n) break;
            steps += (p - i) >> 4;
            var k = p + 1;
            while (k < n && t[k] == ' ') k++;
            if (!escaped || k >= n || t[k] != ':')
            {
                i = p + 1;
                continue;
            }

            var name = Normalize(Unescape(t.Substring(s, p - s), deadline));
            var kind = Classify(name, 0, name.Length, maskCode);
            if (kind == Kind.None)
            {
                i = p + 1;
                continue;
            }

            var v = k + 1;
            while (v < n && t[v] == ' ') v++;
            sb ??= new StringBuilder(n + 16);
            sb.Append(t, copied, v - copied);
            var end = MaskValue(t, v, kind, string.Empty, sb);
            copied = end;
            i = Math.Max(end, p + 1);
        }
        if (sb is null) return t;
        if (copied < n) sb.Append(t, copied, n - copied);
        return sb.ToString();
    }

    /// <summary>
    /// A value can sit behind an escape (a space spelled as a backslash-u code, <c>%2520</c>, a JSON text inside a JSON string, a name written
    /// with escapes). The text is decoded one layer at a time (at most <see cref="PeelPasses"/>) and scanned again. The decoded
    /// form is used only when the scan finds something in it; otherwise the text stays as it was.
    /// </summary>
    private static string Peel(string masked, long deadline, bool maskCode, bool wholeUrl)
    {
        var best = masked;
        var probe = masked;
        for (var pass = 0; pass < PeelPasses; pass++)
        {
            var u = Unescape(probe, deadline);
            if (ReferenceEquals(u, probe)) break;
            var d = Normalize(u);
            var sb = new StringBuilder(d.Length + 16);
            Scan(d, sb, deadline, maskCode, wholeUrl);
            var m = sb.ToString();
            if (string.Equals(m, d, StringComparison.Ordinal))
            {
                probe = d;
            }
            else
            {
                best = m;
                probe = m;
            }
        }
        return best;
    }

    /// <summary>Convenience for tests and callers without a clock: uses the normal time budget.</summary>
    internal static string Mask(string input, bool maskCode = false, bool checkDepth = false, bool wholeUrl = false) =>
        Sanitize(input, NewDeadline(), maskCode, checkDepth, wholeUrl);

    /// <summary>
    /// Drops invisible format characters and turns every control character and every kind of white space into one
    /// plain space, so nothing hides a name from the scan and a value can not start a new log line. Lone surrogates
    /// become U+FFFD.
    /// </summary>
    internal static string Normalize(string s)
    {
        var sb = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                var cp = char.ConvertToUtf32(c, s[i + 1]);
                if (cp is < 0xE0000 or > 0xE0FFF) sb.Append(c).Append(s[i + 1]);
                i++;
            }
            else if (char.IsSurrogate(c))
            {
                sb.Append('�');
            }
            else if (char.IsControl(c) || char.IsWhiteSpace(c))
            {
                sb.Append(' ');
            }
            else if (char.GetUnicodeCategory(c) == UnicodeCategory.Format)
            {
                // invisible: dropped
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    /// <summary>True when the text is JSON-like (starts with '{' or '[') and nests deeper than <see cref="MaxJsonDepth"/>. Iterative.</summary>
    private static bool TooDeep(string t)
    {
        var i = 0;
        while (i < t.Length && t[i] == ' ') i++;
        if (i >= t.Length || (t[i] != '{' && t[i] != '[')) return false;
        var depth = 0;
        var inString = false;
        for (; i < t.Length; i++)
        {
            var c = t[i];
            if (inString)
            {
                if (c == '\\') i++;
                else if (c == '"') inString = false;
            }
            else if (c == '"') inString = true;
            else if (c is '{' or '[')
            {
                if (++depth > MaxJsonDepth) return true;
            }
            else if ((c is '}' or ']') && depth > 0) depth--;
        }
        return false;
    }

    private enum Kind { None, Full, Account }

    private static bool IsIdent(char c) =>
        c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-';

    private static bool IsBareEnd(char c) => c is ' ' or '&' or '"' or '\'' or ';' or ',' or ')' or '}' or ']';

    private static bool EqualsIgnoreCase(string t, int start, string lit) =>
        start + lit.Length <= t.Length
        && string.Compare(t, start, lit, 0, lit.Length, StringComparison.OrdinalIgnoreCase) == 0;

    private static void CheckBudget(long deadline)
    {
        if (Stopwatch.GetTimestamp() > deadline)
            throw new TimeoutException("masking budget spent");
    }

    private static void Scan(string t, StringBuilder sb, long deadline, bool maskCode, bool wholeUrl)
    {
        var n = t.Length;
        var i = 0;
        var steps = 0;
        int end;
        while (i < n)
        {
            if ((++steps & 0x3FFF) == 0) CheckBudget(deadline);
            var c = t[i];
            if (!IsIdent(c))
            {
                sb.Append(c);
                i++;
                continue;
            }

            var j = i + 1;
            while (j < n && IsIdent(t[j])) j++;

            if (j < n && TryUrl(t, i, j, sb, wholeUrl, out end)) { i = end; continue; }
            if (j < n && t[j] == '.' && TryJwt(t, i, j, out end)) { sb.Append(Redacted); i = end; continue; }
            if (j - i == 6 && EqualsIgnoreCase(t, i, "bearer") && TryBearer(t, j, sb, out end)) { i = end; continue; }
            if (j - i >= 3 && TryKey(t, i, j, sb, maskCode, out end)) { i = end; continue; }

            sb.Append(t, i, j - i);
            i = j;
        }
    }

    private static bool IsUrlStop(string t, int e)
    {
        var c = t[e];
        if (c is ' ' or '"' or '\'' or '<' or '>') return true;
        return c == '\\' && e + 1 < t.Length && t[e + 1] is '"' or '\'';
    }

    /// <summary>scheme + "://" (also the JSON-escaped and the percent-encoded forms): keeps scheme, host and path, drops the query and fragment.</summary>
    private static bool TryUrl(string t, int i, int j, StringBuilder sb, bool wholeUrl, out int end)
    {
        end = 0;
        int sepLen;
        if (string.CompareOrdinal(t, j, "://", 0, 3) == 0) sepLen = 3;
        else if (string.CompareOrdinal(t, j, ":\\/\\/", 0, 5) == 0) sepLen = 5;
        else if (string.Compare(t, j, "%3A%2F%2F", 0, 9, StringComparison.OrdinalIgnoreCase) == 0) sepLen = 9;
        else return false;

        var n = t.Length;
        var q = j + sepLen;
        if (wholeUrl)
        {
            var w = q;
            while (w < n && !IsUrlStop(t, w)) w++;
            sb.Append(Redacted);
            end = w;
            return true;
        }
        sb.Append(t, i, q - i);

        var e = q;
        var queryAt = -1;
        while (e < n)
        {
            if (IsUrlStop(t, e)) break;
            var ch = t[e];
            if (ch is '?' or '#') { queryAt = e; break; }
            if (ch == '%' && e + 2 < n && ((t[e + 1] == '3' && t[e + 2] is 'F' or 'f') || (t[e + 1] == '2' && t[e + 2] == '3')))
            {
                queryAt = e;
                break;
            }
            e++;
        }

        var headEnd = queryAt >= 0 ? queryAt : e;
        var at = headEnd > q ? t.IndexOf('@', q, headEnd - q) : -1;
        var slash = headEnd > q ? t.IndexOfAny(['/', '\\'], q, headEnd - q) : -1;
        if (at >= 0 && (slash < 0 || at < slash))
        {
            sb.Append(Redacted).Append('@');
            sb.Append(t, at + 1, headEnd - at - 1);
        }
        else
        {
            sb.Append(t, q, headEnd - q);
        }

        if (queryAt < 0)
        {
            end = e;
            return true;
        }

        sb.Append('?').Append(Redacted);
        var ee = queryAt + 1;
        while (ee < n && !IsUrlStop(t, ee)) ee++;
        end = ee;
        return true;
    }

    /// <summary>Three or more dot-joined base64url parts, the first three at least 8 characters long.</summary>
    private static bool TryJwt(string t, int i, int j, out int end)
    {
        end = 0;
        if (j - i < 8) return false;
        var n = t.Length;
        var p = j;
        var segs = 1;
        while (p < n && t[p] == '.')
        {
            var s = p + 1;
            var e = s;
            while (e < n && IsIdent(t[e])) e++;
            var len = e - s;
            if (len == 0) break;
            if (segs < 3 && len < 8) return false;
            segs++;
            p = e;
        }
        if (segs < 3) return false;
        end = p;
        return true;
    }

    /// <summary>
    /// After a separator run (spaces, '+' as a form-encoded space, ':' or '='), takes one token; while that token is again "bearer" it takes the next.
    /// Returns the end of what was taken, or <paramref name="p"/> when there is no token.
    /// </summary>
    private static int ConsumeChain(string t, int p)
    {
        var n = t.Length;
        var taken = p;
        while (true)
        {
            var s = p;
            while (p < n && t[p] is ' ' or '+' or ':' or '=') p++;
            if (p == s) break;
            var ts = p;
            while (p < n && t[p] is not (' ' or '"' or '\'')) p++;
            if (p == ts) break;
            taken = p;
            if (!(p - ts == 6 && EqualsIgnoreCase(t, ts, "bearer"))) break;
        }
        return taken;
    }

    private static bool TryBearer(string t, int j, StringBuilder sb, out int end)
    {
        end = ConsumeChain(t, j);
        if (end == j) return false;
        sb.Append("Bearer ").Append(Redacted);
        return true;
    }

    private static bool LooksLikeAccount(string t, int k)
    {
        var e = k;
        var digit = false;
        while (e < t.Length && IsIdent(t[e]))
        {
            if (t[e] is '_' or '-') return false;
            if (t[e] is >= '0' and <= '9') digit = true;
            e++;
        }
        return digit && e - k >= 4;
    }

    private static Kind Classify(string t, int i, int j, bool maskCode)
    {
        var len = j - i;
        Span<char> buf = len <= 128 ? stackalloc char[128] : new char[len];
        var m = 0;
        for (var x = i; x < j; x++)
        {
            var ch = t[x];
            if (ch is '_' or '-') continue;
            buf[m++] = ch is >= 'A' and <= 'Z' ? (char)(ch + 32) : ch;
        }
        ReadOnlySpan<char> s = buf[..m];
        if (maskCode && s.SequenceEqual("code".AsSpan())) return Kind.Full;
        foreach (var part in FullKeyParts)
        {
            if (s.IndexOf(part.AsSpan(), StringComparison.Ordinal) >= 0) return Kind.Full;
        }
        foreach (var part in AccountKeyParts)
        {
            if (s.IndexOf(part.AsSpan(), StringComparison.Ordinal) >= 0) return Kind.Account;
        }
        foreach (var exact in AccountKeyExact)
        {
            if (s.SequenceEqual(exact.AsSpan())) return Kind.Account;
        }
        return Kind.None;
    }

    /// <summary>name[quote] ws (':' | '=' | %3A | %3D) value, where the name is a sensitive key: masks the value.</summary>
    private static bool TryKey(string t, int i, int j, StringBuilder sb, bool maskCode, out int end)
    {
        end = 0;
        var n = t.Length;
        var k = j;
        var quote = string.Empty;
        if (k < n && t[k] == '\\' && k + 1 < n && t[k + 1] is '"' or '\'')
        {
            quote = t.Substring(k, 2);
            k += 2;
        }
        else if (k < n && t[k] is '"' or '\'')
        {
            quote = t[k].ToString();
            k++;
        }
        var afterQuote = k;
        while (k < n && t[k] == ' ') k++;

        var sepLen = 0;
        if (k < n && t[k] is ':' or '=') sepLen = 1;
        else if (k + 2 < n && t[k] == '%' && t[k + 1] == '3' && t[k + 2] is 'D' or 'd' or 'A' or 'a') sepLen = 3;

        if (sepLen == 0)
        {
            // "accountNo 12345": no separator, only white space, and only for names that start with "account".
            if (!(quote.Length == 0 && k > afterQuote && j - i >= 7 && EqualsIgnoreCase(t, i, "account")
                  && k < n && LooksLikeAccount(t, k)))
                return false;
        }

        var kind = Classify(t, i, j, maskCode);
        if (kind == Kind.None || (sepLen == 0 && kind != Kind.Account)) return false;

        var sepEnd = k + sepLen;
        var v = sepEnd;
        while (v < n && t[v] == ' ') v++;
        sb.Append(t, i, v - i);
        end = MaskValue(t, v, kind, quote, sb);
        return true;
    }

    private static void AppendMasked(StringBuilder sb, ReadOnlySpan<char> inner, Kind kind)
    {
        if (inner.IsEmpty) return;
        if (kind == Kind.Account && inner.Length > PartialKeep)
        {
            var ok = true;
            foreach (var ch in inner)
            {
                if (!(ch is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9')) { ok = false; break; }
            }
            if (ok)
            {
                sb.Append(PartialMask).Append(inner[^PartialKeep..]);
                return;
            }
        }
        if (kind == Kind.Account && inner.Length == PartialMask.Length + PartialKeep && inner.StartsWith(PartialMask.AsSpan(), StringComparison.Ordinal))
        {
            // already masked by an earlier pass: keep it as it is
            sb.Append(inner);
            return;
        }
        sb.Append(Redacted);
    }

    private static int SkipBalanced(string t, int v)
    {
        var n = t.Length;
        var depth = 0;
        var inString = false;
        for (var p = v; p < n; p++)
        {
            var c = t[p];
            if (inString)
            {
                if (c == '\\') p++;
                else if (c == '"') inString = false;
            }
            else if (c == '"') inString = true;
            else if (c is '{' or '[') depth++;
            else if (c is '}' or ']')
            {
                depth--;
                if (depth <= 0) return p + 1;
            }
        }
        return n;
    }

    private static int MaskValue(string t, int v, Kind kind, string keyQuote, StringBuilder sb)
    {
        var n = t.Length;
        if (v >= n) return v;
        var c = t[v];

        if (string.CompareOrdinal(t, v, Redacted, 0, Redacted.Length) == 0
            && (v + Redacted.Length >= n || IsBareEnd(t[v + Redacted.Length])))
        {
            // already masked by an earlier pass
            sb.Append(Redacted);
            return v + Redacted.Length;
        }

        if (c is '"' or '\'')
        {
            var p = v + 1;
            while (p < n && t[p] != c)
            {
                if (t[p] == '\\' && p + 1 < n) p += 2;
                else p++;
            }
            var closed = p < n;
            sb.Append(c);
            AppendMasked(sb, t.AsSpan(v + 1, p - v - 1), kind);
            if (closed) sb.Append(c);
            return closed ? p + 1 : n;
        }

        if (c == '\\' && v + 1 < n && t[v + 1] is '"' or '\'')
        {
            var q = t[v + 1];
            var p = v + 2;
            while (p < n)
            {
                if (t[p] == '\\')
                {
                    if (p + 1 < n && t[p + 1] == q) break;
                    p += p + 1 < n ? 2 : 1;
                }
                else
                {
                    p++;
                }
            }
            var closed = p < n;
            sb.Append('\\').Append(q);
            AppendMasked(sb, t.AsSpan(v + 2, p - v - 2), kind);
            if (closed) sb.Append('\\').Append(q);
            return closed ? p + 2 : n;
        }

        if (c is '{' or '[')
        {
            var q = keyQuote.Length > 0 ? keyQuote : "\"";
            sb.Append(q).Append(Redacted).Append(q);
            var after = SkipBalanced(t, v);
            // a bare value (no quote on the name) goes on to its end: "[x]rest" must not leave "rest" behind
            if (keyQuote.Length == 0)
            {
                while (after < n && !IsBareEnd(t[after])) after++;
            }
            return after;
        }

        var e = v;
        while (e < n && !IsBareEnd(t[e])) e++;
        if (e == v) return v;
        if (kind == Kind.Full
            && ((e - v == 6 && EqualsIgnoreCase(t, v, "bearer")) || (e - v == 5 && EqualsIgnoreCase(t, v, "basic"))))
            e = ConsumeChain(t, e);
        sb.Append(keyQuote);
        AppendMasked(sb, t.AsSpan(v, e - v), kind);
        sb.Append(keyQuote);
        return e;
    }
}
