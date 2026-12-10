using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using SsiSdk.Internal;
using SsiSdk.Models;
using SsiSdk.Transport;

namespace SsiSdk.Services;

/// <summary>
/// OHLC file download: asks the server for download links (GET data/file), then streams each Parquet file to disk.
/// The SDK does not read or cut the Parquet: a file covers a whole week (1m) or month (15m) and can hold days outside
/// the range that was asked for; filter by the time column yourself.
/// </summary>
public sealed partial class MarketDataService
{
    private const string EpDataFile = RestClient.DataFilePath;
    private const string DownloadLinkPath = "/api/v3/data/download";
    private const string NoDataMessage = "No data in requested range";
    private const string FileDateFormat = "yyyy/MM/dd";

    private const int MaxDownloadAttempts = 3;
    private const int DownloadChunkBytes = 64 * 1024;
    private const int ErrorBodyMaxBytes = 4096;
    private const int SymbolMaxLength = 12;

    private static readonly Logger DownloadLog = new("ssi_sdk.market.download");

    [GeneratedRegex(@"\A[0-9]{4}/[0-9]{2}/[0-9]{2}\z")]
    private static partial Regex RequestDateRegex();

    [GeneratedRegex(@"\A[0-9]{4}-[0-9]{2}-[0-9]{2}\z")]
    private static partial Regex ResponseDateRegex();

    [GeneratedRegex(@"\A[A-Za-z0-9]{1,12}\z")]
    private static partial Regex DownloadSymbolRegex();

    // -- limits and hooks (internal: tests change them; users cannot) ------------------

    /// <summary>Clock for "today" (Vietnam time, UTC+7 fixed). Test hook.</summary>
    internal Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.UtcNow;

    /// <summary>Wait between retries of one file. Test hook.</summary>
    internal Func<TimeSpan, CancellationToken, Task> DownloadDelay { get; set; } = Task.Delay;

    // Hosts that may receive the download request come from Config.DownloadHosts (validated there).
    // The three limits below are the defaults; a call overrides them with OhlcDownloadOptions.

    /// <summary>Default of most GET data/file requests one call may need (1m splits a range in 2-month pieces).</summary>
    internal int MaxRequests { get; set; } = 60;

    /// <summary>Default of the largest size of one file in bytes.</summary>
    internal long MaxFileBytes { get; set; } = 2L * 1024 * 1024 * 1024;

    /// <summary>Default of the total time allowed for one file, retries included (running out is a final error).</summary>
    internal TimeSpan FileDeadline { get; set; } = TimeSpan.FromMinutes(30);

    private const int RetryBaseWaitMs = 500;
    private const int MaxLinkLength = 4096;
    private static readonly TimeSpan MaxFileDeadline = TimeSpan.FromMilliseconds(int.MaxValue);

    // -- public API ----------------------------------------------------------------------

    /// <summary>
    /// Downloads the 1m or 15m Parquet files that cover one day (same as a range of that single day).
    /// <paramref name="date"/> is YYYY/MM/DD and not after today (Vietnam time).
    /// </summary>
    public async Task<List<OhlcFile>> DownloadOhlcByDateAsync(
        string symbol, string timeframe, string date, string destDir, bool overwrite = false,
        CancellationToken ct = default, OhlcDownloadOptions? options = null)
    {
        var sym = CheckDownloadSymbol(symbol);
        var tf = CheckDownloadTimeframe(timeframe);
        var day = ParseDownloadDate(date, "date");
        CheckNotFuture(day, "date");
        return await RunDownloadAsync(sym, tf, day, day, destDir, overwrite, options, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Downloads the 1m or 15m Parquet files that cover a date range (YYYY/MM/DD, inclusive, not after today in Vietnam
    /// time). A 1m range is asked for in pieces of at most 2 months; each file is downloaded once.
    /// Files are returned whole, so they can hold days outside the range.
    /// </summary>
    public async Task<List<OhlcFile>> DownloadOhlcByRangeAsync(
        string symbol, string timeframe, string fromDate, string toDate, string destDir, bool overwrite = false,
        CancellationToken ct = default, OhlcDownloadOptions? options = null)
    {
        var sym = CheckDownloadSymbol(symbol);
        var tf = CheckDownloadTimeframe(timeframe);
        var from = ParseDownloadDate(fromDate, "fromDate");
        var to = ParseDownloadDate(toDate, "toDate");
        if (from > to)
            throw new ValidationException(
                $"fromDate must not be after toDate ({Validate.EchoSafe(fromDate)} > {Validate.EchoSafe(toDate)})");
        CheckNotFuture(to, "toDate");
        return await RunDownloadAsync(sym, tf, from, to, destDir, overwrite, options, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Downloads the 1m or 15m Parquet files of a calendar year: 1 January to 31 December, or to today (Vietnam time)
    /// for the current year. A later year is a ValidationException.
    /// </summary>
    public async Task<List<OhlcFile>> DownloadOhlcByYearAsync(
        string symbol, string timeframe, int year, string destDir, bool overwrite = false,
        CancellationToken ct = default, OhlcDownloadOptions? options = null)
    {
        var sym = CheckDownloadSymbol(symbol);
        var tf = CheckDownloadTimeframe(timeframe);
        var today = TodayVn();
        if (year < 1 || year > 9999 || year > today.Year)
            throw new ValidationException(
                $"year must be between 1 and {today.Year.ToString(CultureInfo.InvariantCulture)} (not after the current year)");
        var from = new DateOnly(year, 1, 1);
        var end = new DateOnly(year, 12, 31);
        var to = end < today ? end : today;
        return await RunDownloadAsync(sym, tf, from, to, destDir, overwrite, options, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Downloads the single 1d Parquet file of a symbol (its whole daily history). No timeframe and no dates.
    /// <see cref="OhlcFile.PeriodStart"/> and <see cref="OhlcFile.PeriodEnd"/> are null.
    /// </summary>
    public async Task<List<OhlcFile>> DownloadOhlcDailyHistoryAsync(
        string symbol, string destDir, bool overwrite = false, CancellationToken ct = default,
        OhlcDownloadOptions? options = null)
    {
        var sym = CheckDownloadSymbol(symbol);
        return await RunDownloadAsync(sym, Timeframe.Day1, null, null, destDir, overwrite, options, ct).ConfigureAwait(false);
    }

    // -- input checks (before any request, any directory, any file) ---------------------

    private static string CheckDownloadSymbol(string? symbol)
    {
        if (symbol is null || !DownloadSymbolRegex().IsMatch(symbol))
            throw new ValidationException(
                $"symbol must be 1 to {SymbolMaxLength} ASCII letters or digits, got '{Validate.EchoSafe(symbol)}'");
        return symbol.ToUpperInvariant();
    }

    private static string CheckDownloadTimeframe(string? timeframe)
    {
        if (timeframe == Timeframe.Minute1 || timeframe == Timeframe.Minute15) return timeframe;
        if (timeframe == Timeframe.Day1)
            throw new ValidationException(
                "timeframe 1d is not accepted here; use DownloadOhlcDailyHistoryAsync for the 1d file");
        throw new ValidationException(
            $"timeframe must be {Timeframe.Minute1} or {Timeframe.Minute15}, got '{Validate.EchoSafe(timeframe)}'");
    }

    private static DateOnly ParseDownloadDate(string? value, string fieldName)
    {
        if (value is null || !RequestDateRegex().IsMatch(value)
            || !DateOnly.TryParseExact(value, FileDateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            throw new ValidationException(
                $"{fieldName} must be a real date formatted YYYY/MM/DD, got '{Validate.EchoSafe(value)}'");
        return d;
    }

    private DateOnly TodayVn() => DateOnly.FromDateTime(Clock().UtcDateTime.AddHours(7));

    private void CheckNotFuture(DateOnly day, string fieldName)
    {
        if (day > TodayVn())
            throw new ValidationException($"{fieldName} must not be after today (Vietnam time, UTC+7)");
    }

    /// <summary>Normalizes the destination directory, creates it when missing and proves that a file can be created in it.</summary>
    private static string PrepareDestDir(string? destDir)
    {
        if (string.IsNullOrWhiteSpace(destDir) || destDir.Contains('\0'))
            throw new ValidationException("destDir must be a non-empty path without NUL characters");
        string full;
        try
        {
            full = Path.GetFullPath(destDir);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException
            or System.Security.SecurityException)
        {
            throw new ValidationException("destDir is not a valid path");
        }
        if (File.Exists(full))
            throw new ValidationException("destDir exists and is not a directory");
        try
        {
            Directory.CreateDirectory(full);
            var target = new DirectoryInfo(full).ResolveLinkTarget(returnFinalTarget: true);
            if (target is not null) full = target.FullName;
            full = TrimSeparator(full);
            var probe = Path.Combine(full, $".ssi-probe.{RandomHex()}.part");
            using (new FileStream(probe, PrivateFileOptions(1, FileOptions.DeleteOnClose)))
            {
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
            or System.Security.SecurityException)
        {
            throw new ValidationException("destDir cannot be created or is not writable");
        }
        return full;
    }

    /// <summary>Create-new, write-only, no sharing; on Unix the file is created with mode 0600 (no effect on Windows).</summary>
    private static FileStreamOptions PrivateFileOptions(int bufferSize, FileOptions options)
    {
        var o = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            BufferSize = bufferSize,
            Options = options,
        };
        if (!OperatingSystem.IsWindows())
            o.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return o;
    }

    private static string TrimSeparator(string path)
    {
        var root = Path.GetPathRoot(path);
        return path.Length > (root?.Length ?? 0)
            ? path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            : path;
    }

    private static string RandomHex() => Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();

    // -- range split ----------------------------------------------------------------------

    /// <summary>The date 2 calendar months later, clamped to the last day of that month; never beyond 9999-12-31.</summary>
    internal static DateOnly AddTwoMonthsClamped(DateOnly d)
    {
        var total = d.Year * 12 + (d.Month - 1) + 2;
        var year = total / 12;
        if (year > 9999) return DateOnly.MaxValue;
        var month = total % 12 + 1;
        return new DateOnly(year, month, Math.Min(d.Day, DateTime.DaysInMonth(year, month)));
    }

    /// <summary>
    /// Pieces of [from, to], in order, no overlap, each one at most 2 months (inclusive end), as the server allows for 1m.
    /// Stops early with one more piece than <paramref name="cap"/> so a huge range costs nothing to refuse.
    /// </summary>
    internal static List<(DateOnly Start, DateOnly End)> SplitRange(DateOnly from, DateOnly to, int cap)
    {
        var pieces = new List<(DateOnly, DateOnly)>();
        var cursor = from;
        while (true)
        {
            var end = AddTwoMonthsClamped(cursor);
            if (end > to) end = to;
            pieces.Add((cursor, end));
            if (end >= to || pieces.Count > cap) break;
            cursor = end.AddDays(1);
        }
        return pieces;
    }

    // -- the download run ---------------------------------------------------------------------

    private sealed class FileEntry
    {
        public string? Date { get; init; }
        public DateOnly? PeriodStart { get; init; }
        public DateOnly? PeriodEnd { get; init; }
        public string Link { get; init; } = string.Empty;

        // Never print the link.
        public override string ToString() => "FileEntry";
    }

    private sealed class DownloadContext
    {
        public required string Symbol { get; init; }
        public required string Timeframe { get; init; }
        public required string BaseDir { get; init; }
        public required bool Overwrite { get; init; }
        public required long MaxFileBytes { get; init; }
        public required TimeSpan FileDeadline { get; init; }

        // Position in the run, for the DEBUG lines only (list step i of N, file k of M within that step; M below 1 means not known yet).
        public int Seg { get; set; }
        public int SegCount { get; set; } = 1;
        public int FileOrdinal { get; set; }
        public int FileCount { get; set; } = -1;
    }

    private async Task<List<OhlcFile>> RunDownloadAsync(
        string symbol, string timeframe, DateOnly? from, DateOnly? to, string destDir, bool overwrite,
        OhlcDownloadOptions? options, CancellationToken ct)
    {
        // Every check that needs no network and no file runs before the directory is touched.
        var maxRequests = options?.MaxRequests ?? MaxRequests;
        var maxFileBytes = options?.MaxFileBytes ?? MaxFileBytes;
        var fileDeadline = options?.FileDeadline ?? FileDeadline;
        if (maxRequests <= 0)
            throw new ValidationException("options.MaxRequests must be greater than 0");
        if (maxFileBytes <= 0)
            throw new ValidationException("options.MaxFileBytes must be greater than 0");
        if (fileDeadline <= TimeSpan.Zero || fileDeadline > MaxFileDeadline)
            throw new ValidationException("options.FileDeadline must be greater than 0 and at most about 24 days");

        List<(DateOnly Start, DateOnly End)>? pieces = null;
        if (timeframe == Timeframe.Minute1)
        {
            pieces = SplitRange(from!.Value, to!.Value, maxRequests);
            if (pieces.Count > maxRequests)
                throw new ValidationException(
                    $"the range needs more than {maxRequests.ToString(CultureInfo.InvariantCulture)} requests; ask for a shorter range");
        }
        else if (timeframe == Timeframe.Minute15)
        {
            pieces = [(from!.Value, to!.Value)];
        }

        var ctx = new DownloadContext
        {
            Symbol = symbol,
            Timeframe = timeframe,
            BaseDir = PrepareDestDir(destDir),
            Overwrite = overwrite,
            MaxFileBytes = maxFileBytes,
            FileDeadline = fileDeadline,
        };

        var results = new List<OhlcFile>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        if (pieces is null)
        {
            // 1d: one request, no dates.
            ctx.Seg = 1;
            List<FileEntry> only;
            using (HttpLog.Push(ctx.Seg, ctx.SegCount, 0, 0, 1))
                only = await FetchEntriesAsync(ctx, null, null, ct).ConfigureAwait(false);
            await DownloadEntriesAsync(ctx, only, seen, results, ct).ConfigureAwait(false);
            return results;
        }

        ctx.SegCount = pieces.Count;
        foreach (var (start, end) in pieces)
        {
            ctx.Seg++;
            List<FileEntry> entries;
            using (HttpLog.Push(ctx.Seg, ctx.SegCount, 0, 0, 1))
                entries = await FetchEntriesAsync(ctx, start, end, ct).ConfigureAwait(false);
            await DownloadEntriesAsync(ctx, entries, seen, results, ct).ConfigureAwait(false);
        }
        results.Sort((a, b) => Nullable.Compare(a.PeriodStart, b.PeriodStart));
        return results;
    }

    private async Task DownloadEntriesAsync(
        DownloadContext ctx, List<FileEntry> entries, HashSet<string> seen, List<OhlcFile> results, CancellationToken ct)
    {
        // File tag of the DEBUG lines: k of M counts the files of this list step that are not already done.
        ctx.FileOrdinal = 0;
        if (HttpLog.Enabled)
        {
            ctx.FileCount = entries.Select(e => e.Date ?? string.Empty).Where(d => !seen.Contains(d)).Distinct(StringComparer.Ordinal).Count();
        }
        foreach (var entry in entries.OrderBy(e => e.Date, StringComparer.Ordinal))
        {
            // A week on the border of two pieces comes back in both lists: download it once.
            if (!seen.Add(entry.Date ?? string.Empty)) continue;
            ctx.FileOrdinal++;
            results.Add(await DownloadFileAsync(ctx, entry, ct).ConfigureAwait(false));
        }
    }

    /// <summary>GET data/file for one piece. "No data" is an empty list; every other 400 is an error (fail closed).</summary>
    private async Task<List<FileEntry>> FetchEntriesAsync(DownloadContext ctx, DateOnly? start, DateOnly? end, CancellationToken ct)
    {
        var p = new List<KeyValuePair<string, string>>
        {
            new("symbol", ctx.Symbol),
            new("timeFrame", ctx.Timeframe),
        };
        if (start is not null && end is not null)
        {
            p.Add(new("fromDate", start.Value.ToString(FileDateFormat, CultureInfo.InvariantCulture)));
            p.Add(new("toDate", end.Value.ToString(FileDateFormat, CultureInfo.InvariantCulture)));
        }

        JsonElement data;
        try
        {
            data = await _rest.GetAsync(EpDataFile, p, ct: ct).ConfigureAwait(false);
        }
        catch (ApiException ex) when (IsNoData(ex))
        {
            return [];
        }

        if (data.ValueKind != JsonValueKind.Object || !TryProp(data, "files", out var files))
            throw new ApiException("Unexpected response format while reading the file list");
        // A null "files" is a malformed answer, not "no data" (only the exact 400 "No data" message means that).
        if (files.ValueKind != JsonValueKind.Array)
            throw new ApiException("Unexpected response format while reading the file list");

        var list = new List<FileEntry>();
        foreach (var item in files.EnumerateArray())
            list.Add(ParseEntry(item, ctx.Timeframe, start, end));
        return list;
    }

    private static bool IsNoData(ApiException ex)
    {
        if (ex.GetType() != typeof(ApiException) || ex.StatusCode != 400 || ex.Code != "400") return false;
        if (ex.ResponseBody is null || !ex.ResponseBody.TryGetValue("msg", out var msg)
            || msg.ValueKind != JsonValueKind.String)
            return false;
        return string.Equals(msg.GetString()?.Trim(), NoDataMessage, StringComparison.Ordinal);
    }

    private static bool TryProp(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    /// <summary>Checks one entry of the file list (the date decides the file name) and works out the period the file covers.</summary>
    private static FileEntry ParseEntry(JsonElement item, string timeframe, DateOnly? pieceStart, DateOnly? pieceEnd)
    {
        const string bad = "Unexpected response format: invalid entry in the file list";
        if (item.ValueKind != JsonValueKind.Object) throw new ApiException(bad);
        if (!TryProp(item, "dataLink", out var linkEl) || linkEl.ValueKind != JsonValueKind.String
            || string.IsNullOrEmpty(linkEl.GetString()))
            throw new ApiException(bad);
        var link = linkEl.GetString()!;

        string? dateText = null;
        if (TryProp(item, "date", out var dateEl) && dateEl.ValueKind != JsonValueKind.Null)
        {
            if (dateEl.ValueKind != JsonValueKind.String) throw new ApiException(bad);
            dateText = dateEl.GetString();
        }

        if (timeframe == Timeframe.Day1)
        {
            if (dateText is not null) throw new ApiException(bad);
            return new FileEntry { Link = link };
        }

        if (dateText is null || !ResponseDateRegex().IsMatch(dateText)
            || !DateOnly.TryParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            throw new ApiException(bad);

        try
        {
            if (timeframe == Timeframe.Minute1)
            {
                // Monday to Sunday of the week that holds the date (the date can be a Tuesday after a Monday holiday).
                var monday = d.AddDays(-(((int)d.DayOfWeek + 6) % 7));
                var sunday = monday.AddDays(6);
                if (monday > pieceEnd || sunday < pieceStart) throw new ApiException(bad);
                return new FileEntry { Date = dateText, PeriodStart = monday, PeriodEnd = sunday, Link = link };
            }

            if (d.Day != 1) throw new ApiException(bad);
            var last = new DateOnly(d.Year, d.Month, DateTime.DaysInMonth(d.Year, d.Month));
            return new FileEntry { Date = dateText, PeriodStart = d, PeriodEnd = last, Link = link };
        }
        catch (ArgumentOutOfRangeException)
        {
            throw new ApiException(bad);
        }
    }

    // -- one file --------------------------------------------------------------------------------

    private enum DestKind { None, RegularFile, Link, Other }

    private static DestKind InspectDest(string path, out long size)
    {
        size = 0;
        FileAttributes attr;
        try
        {
            attr = File.GetAttributes(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return DestKind.None;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return DestKind.Other;
        }
        if ((attr & FileAttributes.Directory) != 0) return DestKind.Other;
        var info = new FileInfo(path);
        if ((attr & FileAttributes.ReparsePoint) != 0 || info.LinkTarget is not null) return DestKind.Link;
        size = info.Length;
        return DestKind.RegularFile;
    }

    private static string FileName(DownloadContext ctx, FileEntry entry)
    {
        if (ctx.Timeframe == Timeframe.Day1) return $"{ctx.Symbol}.parquet";
        var d = DateOnly.ParseExact(entry.Date!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        return ctx.Timeframe == Timeframe.Minute1
            ? $"{ctx.Symbol}_1m_{d.ToString("ddMMyyyy", CultureInfo.InvariantCulture)}.parquet"
            : $"{ctx.Symbol}_15m_{d.ToString("MMyyyy", CultureInfo.InvariantCulture)}.parquet";
    }

    /// <summary>The path of a file we named ourselves, proven to sit directly inside the base directory.</summary>
    private static string ConfinedPath(string baseDir, string name)
    {
        var full = Path.GetFullPath(Path.Combine(baseDir, name));
        var parent = Path.GetDirectoryName(full);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (name.IndexOfAny(['/', '\\', ':', '\0']) >= 0 || name.Contains("..", StringComparison.Ordinal)
            || parent is null || !string.Equals(TrimSeparator(parent), baseDir, comparison))
            throw new ApiException("Refused to write outside the destination directory");
        return full;
    }

    private OhlcFile ResultOf(DownloadContext ctx, FileEntry entry, string path, long size, bool existed) => new()
    {
        Path = path,
        Symbol = ctx.Symbol,
        Timeframe = ctx.Timeframe,
        PeriodStart = entry.PeriodStart,
        PeriodEnd = entry.PeriodEnd,
        SizeBytes = size,
        AlreadyExisted = existed,
    };

    private async Task<OhlcFile> DownloadFileAsync(DownloadContext ctx, FileEntry entry, CancellationToken ct)
    {
        var name = FileName(ctx, entry);
        var dest = ConfinedPath(ctx.BaseDir, name);

        var kind = InspectDest(dest, out var existingSize);
        if (kind == DestKind.Other || (kind == DestKind.Link && !ctx.Overwrite))
            throw new ValidationException("A destination path already exists and is not a regular file");
        if (kind == DestKind.RegularFile && !ctx.Overwrite)
            return ResultOf(ctx, entry, dest, existingSize, true);

        using var fileCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        fileCts.CancelAfter(ctx.FileDeadline);

        var link = entry.Link;
        var attempts = 0;
        var reissued = false;
        var needNewLink = false;
        while (true)
        {
            // The deadline covers the whole file, retries and waits included; running out is a final error.
            if (fileCts.IsCancellationRequested && !ct.IsCancellationRequested)
                throw new ApiException("Download timed out");
            attempts++;
            using var logScope = HttpLog.Push(ctx.Seg, ctx.SegCount, ctx.FileOrdinal, ctx.FileCount, attempts);
            try
            {
                if (needNewLink)
                {
                    link = await ReissueLinkAsync(ctx, entry, ct).ConfigureAwait(false);
                    needNewLink = false;
                }
                return await AttemptAsync(ctx, entry, link, name, dest, attempts, fileCts.Token, ct).ConfigureAwait(false);
            }
            catch (RetryableDownloadFailure failure)
            {
                if (attempts >= MaxDownloadAttempts) throw failure.Error;
                TimeSpan wait;
                switch (failure.Kind)
                {
                    case FailureKind.Denied:
                        // 403214: token wrong, expired or used. One fresh link for this file, then give up.
                        if (reissued) throw failure.Error;
                        reissued = true;
                        needNewLink = true;
                        wait = TimeSpan.Zero;
                        break;
                    case FailureKind.Throttled:
                        // 429212: the token is not spent yet, wait and reuse the same link.
                        wait = TimeSpan.FromMilliseconds(failure.WaitMs ?? throw failure.Error);
                        break;
                    default:
                        // 503207 or a broken transfer: the token may be spent, so ask for a new link.
                        needNewLink = true;
                        wait = TimeSpan.FromMilliseconds(RetryBaseWaitMs * (1L << (attempts - 1)));
                        break;
                }
                if (wait > TimeSpan.Zero)
                    await DownloadDelay(wait, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>A new link for ONE file: the same GET data/file, narrowed to the period of that file.</summary>
    private async Task<string> ReissueLinkAsync(DownloadContext ctx, FileEntry entry, CancellationToken ct)
    {
        var list = await FetchEntriesAsync(ctx, entry.PeriodStart, entry.PeriodStart, ct).ConfigureAwait(false);
        foreach (var e in list)
        {
            if (string.Equals(e.Date, entry.Date, StringComparison.Ordinal)) return e.Link;
        }
        throw new ApiException("Could not get a new download link for the file");
    }

    private enum FailureKind { Denied, Throttled, Retry }

    /// <summary>Internal signal of a download failure that may be retried; <see cref="Error"/> is what the caller gets when it is not.</summary>
    private sealed class RetryableDownloadFailure(FailureKind kind, SsiException error, long? waitMs = null) : Exception
    {
        public FailureKind Kind { get; } = kind;
        public SsiException Error { get; } = error;
        public long? WaitMs { get; } = waitMs;
    }

    private async Task<OhlcFile> AttemptAsync(
        DownloadContext ctx, FileEntry entry, string link, string name, string dest, int attempt,
        CancellationToken fileCt, CancellationToken ct)
    {
        var (uri, token) = ValidateDownloadLink(link);

        var logCall = HttpLog.BeginDownload(uri);
        HttpResponseMessage response;
        try
        {
            response = await _rest.SendDownloadAsync(uri, fileCt, logCall).ConfigureAwait(false);
        }
        catch (Exception ex) when (HttpLog.Failure(logCall, ex))
        {
            // The filter only prints the error line and always returns false: nothing is caught here.
            throw;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new ApiException("Download timed out");
        }
        catch (RestClient.DownloadTlsException tls)
        {
            // A TLS failure (certificate, handshake) will not heal by asking again: final error, plain ApiException.
            throw new ApiException(tls.Message);
        }
        catch (ApiException ex)
        {
            throw new RetryableDownloadFailure(FailureKind.Retry, ex);
        }

        using (response)
        {
            var status = (int)response.StatusCode;
            if (status is >= 300 and < 400)
            {
                HttpLog.DownloadResponse(logCall, status, 0);
                throw new ApiException($"Download request was redirected (HTTP {status}); redirects are not followed", status.ToString(CultureInfo.InvariantCulture), status);
            }
            if (status is < 200 or >= 300)
            {
                HttpLog.DownloadResponse(logCall, status, logCall is null ? 0 : response.Content.Headers.ContentLength ?? 0);
                throw await ErrorForDownloadAsync(response, status, attempt, link, token, fileCt, ct).ConfigureAwait(false);
            }

            OhlcFile file;
            try
            {
                file = await WriteBodyAsync(ctx, entry, response, name, dest, fileCt, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (HttpLog.Failure(logCall, ex))
            {
                // The filter only prints the error line and always returns false: nothing is caught here.
                throw;
            }
            HttpLog.DownloadResponse(logCall, status, file.SizeBytes);
            return file;
        }
    }

    private async Task<OhlcFile> WriteBodyAsync(
        DownloadContext ctx, FileEntry entry, HttpResponseMessage response, string name, string dest,
        CancellationToken fileCt, CancellationToken ct)
    {
        var tmp = Path.Combine(ctx.BaseDir, $".{name}.{RandomHex()}.part");
        FileStream? fs = null;
        var done = false;
        try
        {
            try
            {
                fs = new FileStream(tmp, PrivateFileOptions(4096, FileOptions.Asynchronous));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                throw LocalWriteError();
            }

            Stream body;
            try
            {
                body = await response.Content.ReadAsStreamAsync(fileCt).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw new ApiException("Download timed out");
            }
            catch (Exception)
            {
                throw new RetryableDownloadFailure(FailureKind.Retry, new ApiException("Download was interrupted"));
            }

            using (body)
            {
                var buffer = new byte[DownloadChunkBytes];
                long total = 0;
                var idleMs = Math.Max(1, _rest.Config.TimeoutMs);
                while (true)
                {
                    int n;
                    using (var idle = CancellationTokenSource.CreateLinkedTokenSource(fileCt))
                    {
                        idle.CancelAfter(idleMs);
                        try
                        {
                            n = await body.ReadAsync(buffer.AsMemory(), idle.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (OperationCanceledException) when (fileCt.IsCancellationRequested)
                        {
                            throw new ApiException("Download timed out");
                        }
                        catch (OperationCanceledException)
                        {
                            throw new RetryableDownloadFailure(FailureKind.Retry, new ApiException("Download stalled: no data received in time"));
                        }
                        catch (Exception)
                        {
                            throw new RetryableDownloadFailure(FailureKind.Retry, new ApiException("Download was interrupted"));
                        }
                    }

                    if (n == 0) break;
                    total += n;
                    if (total > ctx.MaxFileBytes)
                        throw new ApiException("Downloaded file is larger than the allowed maximum size");
                    try
                    {
                        await fs.WriteAsync(buffer.AsMemory(0, n), fileCt).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (OperationCanceledException) when (fileCt.IsCancellationRequested)
                    {
                        throw new ApiException("Download timed out");
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        throw LocalWriteError();
                    }
                }

                if (total == 0) throw new ApiException("Downloaded file is empty");

                try
                {
                    fs.Flush(flushToDisk: true);
                    fs.Dispose();
                    fs = null;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw LocalWriteError();
                }

                var result = Finalize(ctx, entry, tmp, dest, total);
                done = true;
                return result;
            }
        }
        finally
        {
            fs?.Dispose();
            if (!done) TryDelete(tmp);
        }
    }

    private OhlcFile Finalize(DownloadContext ctx, FileEntry entry, string tmp, string dest, long total)
    {
        try
        {
            if (ctx.Overwrite)
            {
                // Replaces the name itself (a symlink is replaced, not written through).
                File.Move(tmp, dest, overwrite: true);
                return ResultOf(ctx, entry, dest, total, false);
            }

            try
            {
                File.Move(tmp, dest, overwrite: false);
                return ResultOf(ctx, entry, dest, total, false);
            }
            catch (IOException) when (InspectDest(dest, out var size) == DestKind.RegularFile)
            {
                // Another process created it meanwhile: keep theirs, drop ours.
                InspectDest(dest, out size);
                TryDelete(tmp);
                return ResultOf(ctx, entry, dest, size, true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw LocalWriteError();
        }
    }

    private static ApiException LocalWriteError() => new("Could not write the downloaded file to the destination directory");

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex)
        {
            DownloadLog.Debug($"could not delete a temporary file ({ex.GetType().Name})");
        }
    }

    // -- errors from the download host --------------------------------------------------------------

    private async Task<Exception> ErrorForDownloadAsync(
        HttpResponseMessage response, int status, int attempt, string link, string token,
        CancellationToken fileCt, CancellationToken ct)
    {
        var (code, msg) = await ReadErrorBodyAsync(response, fileCt, ct).ConfigureAwait(false);
        msg = Scrub(msg, link, token);
        var shown = code ?? status.ToString(CultureInfo.InvariantCulture);
        var message = $"API error {status}" + (code is not null ? $" [{code}]" : "");
        if (!string.IsNullOrEmpty(msg)) message += $": {msg}";

        switch (status)
        {
            case 401:
                return new AuthenticationException(message, shown, status);
            case 403:
                var forbidden = new ForbiddenException(message, shown, status);
                return code == "403214" ? new RetryableDownloadFailure(FailureKind.Denied, forbidden) : forbidden;
            case 429:
                // Seconds on the wire, decimals allowed; negative, NaN, infinite or a date give null (default wait).
                var retryAfter = RestClient.RetryAfterMs(response);
                var limited = new RateLimitException(message, retryAfter, shown, status);
                return code == "429212"
                    ? new RetryableDownloadFailure(FailureKind.Throttled, limited, RestClient.RateWait(limited, attempt - 1))
                    : limited;
            case 503 when code == "503207":
                return new RetryableDownloadFailure(FailureKind.Retry, new ApiException(message, shown, status));
            default:
                return new ApiException(message, shown, status);
        }
    }

    private static string? Scrub(string? text, string link, string token)
    {
        if (string.IsNullOrEmpty(text)) return text;
        text = text.Replace(link, "***", StringComparison.Ordinal);
        if (token.Length > 0) text = text.Replace(token, "***", StringComparison.Ordinal);
        text = text.Replace("token=", "***", StringComparison.OrdinalIgnoreCase);
        return text.Length > 200 ? text[..200] : text;
    }

    /// <summary>Server code and msg out of an error body (at most 4 KB read); never the raw body.</summary>
    private static async Task<(string? Code, string? Msg)> ReadErrorBodyAsync(
        HttpResponseMessage response, CancellationToken fileCt, CancellationToken ct)
    {
        try
        {
            using var stream = await response.Content.ReadAsStreamAsync(fileCt).ConfigureAwait(false);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(fileCt);
            limit.CancelAfter(TimeSpan.FromSeconds(10));
            var buf = new byte[ErrorBodyMaxBytes];
            var len = 0;
            while (len < buf.Length)
            {
                var n = await stream.ReadAsync(buf.AsMemory(len), limit.Token).ConfigureAwait(false);
                if (n == 0) break;
                len += n;
            }
            using var doc = JsonDocument.Parse(buf.AsMemory(0, len));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return (null, null);
            string? code = null, msg = null;
            if (TryProp(doc.RootElement, "code", out var c))
            {
                code = c.ValueKind == JsonValueKind.Number ? c.GetRawText()
                    : c.ValueKind == JsonValueKind.String ? c.GetString()?.Trim() : null;
                if (code is { Length: > 32 }) code = null;
            }
            foreach (var key in new[] { "msg", "message" })
            {
                if (TryProp(doc.RootElement, key, out var m) && m.ValueKind == JsonValueKind.String)
                {
                    msg = m.GetString();
                    break;
                }
            }
            return (code, msg);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return (null, null);
        }
    }

    // -- the link the server gave us is data: check it before the access token goes anywhere -----------

    private ApiException LinkRejected() => new(
        "The download link from the server was rejected (not an allowed host or format); no request was sent to it");

    private (Uri Uri, string Token) ValidateDownloadLink(string link)
    {
        if (link.Length > MaxLinkLength) throw LinkRejected();
        foreach (var c in link)
        {
            if (c < '!' || c > '~') throw LinkRejected(); // printable ASCII only, no space
        }
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri)) throw LinkRejected();
        if (!Uri.TryCreate(_rest.Config.ApiUrl, UriKind.Absolute, out var api)) throw LinkRejected();

        var schemeOk = uri.Scheme == Uri.UriSchemeHttps
            || (uri.Scheme == Uri.UriSchemeHttp && api.Scheme == Uri.UriSchemeHttp);
        if (!schemeOk || uri.UserInfo.Length > 0 || uri.Fragment.Length > 0
            || !string.Equals(uri.AbsolutePath, DownloadLinkPath, StringComparison.Ordinal))
            throw LinkRejected();

        // host and port as a pair: the API host (port of the API URL) or an entry of Config.DownloadHosts (default port 443).
        // An IP literal is allowed only when it is listed in DownloadHosts (never just because it equals the API host).
        var host = uri.IdnHost.ToLowerInvariant();
        var isIp = uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6;
        var allowed = !isIp && host == api.IdnHost.ToLowerInvariant() && uri.Port == api.Port;
        if (!allowed)
        {
            foreach (var entry in _rest.Config.DownloadHosts)
            {
                if (Uri.TryCreate("https://" + entry + "/", UriKind.Absolute, out var h)
                    && host == h.IdnHost.ToLowerInvariant() && uri.Port == h.Port)
                {
                    allowed = true;
                    break;
                }
            }
        }
        if (!allowed) throw LinkRejected();

        // The query is exactly one key: token=<value>.
        var query = uri.Query.TrimStart('?');
        const string key = "token=";
        if (!query.StartsWith(key, StringComparison.Ordinal) || query.Length == key.Length
            || query[key.Length..].IndexOfAny(['&', '=', ';']) >= 0)
            throw LinkRejected();
        return (uri, query[key.Length..]);
    }
}
