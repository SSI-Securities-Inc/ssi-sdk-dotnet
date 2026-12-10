# Changelog

All notable changes to `SSIDeveloper.FastConnect.Sdk` (.NET). The version lives in `src/SsiSdk/SsiSdk.csproj`
(`<Version>`) and `src/SsiSdk/Version.cs` (`SdkVersion.Value`); the NuGet publish workflow takes the package version from the git tag.

Items marked **BREAKING** change behaviour or signatures callers may depend on; the rest are additive or fixes.
Renamed members keep their old name as an `[Obsolete]` alias (except the 3.3.0 millisecond renames below, which have none).

3.3.0 brings the .NET SDK level with the Python SDK 3.3.0. Python's sync/async pairs collapse into the single async API
(`Task` + `CancellationToken`) .NET already had; numbers that were `double` are now `decimal`.

## 3.4.2 - 2026-12-07

This release changes some **default behaviour** (see "Changed", items marked **DEFAULT CHANGE**) and makes the market
data parsers fail closed. Everything else is additive. Not yet verified against a live server. Statements about the
server come from the FastConnect source code of this version and are not confirmed against the deployed environment.

### Upgrade notes (compatibility)
- **BREAKING (binary, some source): `PortfolioService`.** `GetEquityPositionsAsync`, `GetOpenDerivativePositionsAsync`, `GetClosedDerivativePositionsAsync`, `GetDerivativePositionsAsync`,
  `GetTodayOrdersAsync` and `GetHistoricalOrdersAsync` have new optional parameters after `ct` (see Added). Direct calls still compile, but a method group converted to a delegate of the
  old shape (`Func<string, CancellationToken, Task<List<Order>>> f = svc.GetTodayOrdersAsync;`) fails with CS0123, and a call inside an expression tree that leaves out the optional
  parameters fails with CS0854: use a lambda, or pass every parameter. A DLL built against 3.3.2 and not rebuilt throws `MissingMethodException` when it calls one of these methods: rebuild it.
- **BREAKING: `StreamingType.FCOOrder` changed value** (`"fcoOrderEvent"` to `"fcoEvent"`, see Changed). It is a `const`, so its value is copied into every assembly that uses it: an assembly compiled
  against 3.3.2 and not rebuilt still compares with `"fcoOrderEvent"` and never matches. Rebuild it. Values already stored as `"fcoOrderEvent"` are yours to map.
- **`TreatWarningsAsErrors`:** the six new `[Obsolete]` properties (see Deprecated) give warning CS0618, which is a build error in a project that treats warnings as errors.
  Move to the replacements, or suppress CS0618 where you still read them.
- **GET retry cannot be set back to 3.3.2.** 3.3.2 retried a GET only on timeout (up to `MaxRetries`, default 5, waiting `RetryDelayMs` doubled each time: 2, 4, 8, 16, 32 s) and never on
  502 / 503 / 504 or connection errors. No setting gives that back: 5xx and connection retries cannot be turned off apart from timeout retries, and timeout waits are now capped (5 s each, 15 s in total).
  The closest is `MaxGetRetries = 0`, which turns off every GET retry, **timeouts included** (3.3.2 did retry timeouts).
- **Trading WebSocket `SignatureEncoding = "auto"` no longer falls back.** `auto` (the default) now signs in hex first and only in hex; when the server refuses the
  signature (401006 / 401008 / 401013) the `TradingWsError` is thrown at once and the command is **not resent** in base64 (see Changed). If you relied on the base64-then-hex
  fallback, or on `auto` switching to base64 after a refusal, set `SignatureEncoding` yourself (`"hex"` matches the server; `"base64"` is still accepted and is never resent either).
  The message of the error thrown by `auto` changed (it no longer says "refused with a base64 and a hex signature"); branch on `ErrorCode`, not on the text.
- **BREAKING (source and binary): `DownloadOhlc1MinuteAsync` and `DownloadOhlc1DayAsync` are removed**, with no alias. They never worked (they always threw `NotImplementedException`),
  so no working code depends on them, but code that mentions them no longer compiles and a DLL built against 3.3.2 that calls them throws `MissingMethodException`.
  Use the four download methods under Added. The `(string symbol, CancellationToken ct)` shape is gone too: the new methods take a destination directory.

### Added
- **OHLC file download: four new `MarketDataService` methods** (`data.MarketData`). Each one asks the server for download links (`GET data/file`), downloads the Parquet files one after another into `destDir`
  and returns `Task<List<OhlcFile>>`:
  `DownloadOhlcByDateAsync(symbol, timeframe, date, destDir, overwrite = false, ct = default, options = null)`,
  `DownloadOhlcByRangeAsync(symbol, timeframe, fromDate, toDate, destDir, overwrite = false, ct = default, options = null)`,
  `DownloadOhlcByYearAsync(symbol, timeframe, year, destDir, overwrite = false, ct = default, options = null)` and
  `DownloadOhlcDailyHistoryAsync(symbol, destDir, overwrite = false, ct = default, options = null)`.
  `timeframe` is a `string`, `Timeframe.Minute1` (`"1m"`) or `Timeframe.Minute15` (`"15m"`); the 1d file comes only from `DownloadOhlcDailyHistoryAsync`. Files are whole: a 1m file is one week,
  a 15m file one month, the 1d file the whole history, so a result can hold days outside the range you asked for. The SDK does not read Parquet. **Not verified against a live server**:
  the behaviour comes from the FastConnect source code and from SDK-side checks, not from the deployed environment. Details, limits and errors: API_METHODS.md.
- **`OhlcFile`** (`SsiSdk.Models`): `Path`, `Symbol`, `Timeframe`, `PeriodStart` (`DateOnly?`), `PeriodEnd` (`DateOnly?`, both null for 1d), `SizeBytes` (`long`), `AlreadyExisted` (`bool`).
  It never holds the download link, the file token or a server header.
- **`OhlcDownloadOptions`** (`SsiSdk.Models`): optional per-call limits `MaxFileBytes` (`long?`, default 2 GiB), `MaxRequests` (`int?`, default 60) and `FileDeadline` (`TimeSpan?`, default 30 minutes, for one file with its retries).
- **`Config.DownloadHosts`** (`IReadOnlyList<string>`, default empty): extra hosts, besides the host of `ApiUrl`, that may receive a download request and the access token. Entries are `host` or `host:port`;
  an IP literal is accepted only when listed. A bad value throws `ValidationException` on assignment.
- **`Config.MaxGetRetries`** (see the DEFAULT CHANGE under Changed): integer 0-10, default 3, `0` turns GET retry off.
  A value outside 0-10 throws `ValidationException("MaxGetRetries must be between 0 and 10")` when it is assigned.
- **`ForbiddenException`** (extends `AuthenticationException`): thrown for HTTP 403 on REST (for example `403100`, no scope) and for a 403
  on the stream WebSocket (handshake refused with 403, or a `{"code":403}` refusal frame). Code that catches
  `AuthenticationException` still catches it; 401 stays a plain `AuthenticationException`. The trading WebSocket does **not**
  change: it keeps `TradingWsError` (its `Status` is 403), so existing `catch (TradingWsError)` blocks keep working.
- **`Config.AcceptLanguage` (opt-in)**: one language tag (`"vi"`, `"en"`, `"en-US"`: ASCII letters, digits and `-`, at most 35
  characters). When set, every REST request carries one `Accept-Language` header; the server looks for `vi` and otherwise
  answers in English (a 403 for a missing scope and a 429 are always English). Default `null`: no header; `null` and `""` both mean
  not set. Any other value (spaces, control characters, CR/LF, `,`, `;`, `_`, `*`, non-ASCII) throws `ValidationException` when it is
  assigned and the message never contains the value. The header is read when the REST client is created. Not sent on the stream or trading WebSocket.
- **Close information: `CloseInfo`, `OnClose`, `LastCloseInfo`.** `CloseInfo` (namespace `SsiSdk`, immutable record) has `Code`
  (`int`, `0` = none), `Reason` (never null, at most 120 characters / 123 bytes, control characters removed) and `IsNormal` (1000/1001).
  `OnClose` (`Action<CloseInfo>?`) and `LastCloseInfo` (`CloseInfo?`) exist on `TradingWsClient`, `StreamClient` and
  `StreamingService` (`client.Streaming`). `OnClose` is called once when the server ends the connection.
  - It is **not** called for a close you start yourself (`Disconnect`, `CloseAsync`, token refresh), including a close frame the server
    echoes back to it.
  - It is **not** called when the server refuses the connection at the handshake (HTTP 403, or the `{"code":403}` frame followed by
    close 1008): then the error you get is `AuthenticationException`, `ForbiddenException` or `TradingWsError` (see Known limitations).
  - Without a close frame: a socket that drops with a transport error reports code `1006` (`CloseInfo.AbnormalClosure`, empty reason);
    a close frame that carries no status code reports `0`. (Other SDKs differ in their own "no frame" code; do not compare numbers across SDKs.)
  - The reason is the server's short text; it is informational, not a contract. `LastCloseInfo` is `null` before the first close
    and after each new `ConnectAsync`, and survives an automatic reconnect. Logs: 1000/1001 at info, any other code at warn (code and short
    reason only). An exception thrown by your callback is caught and logged at debug (type name only). Reconnect behaviour is unchanged.
  - A trading command still waiting when the server closes the socket fails with the same `WebSocketException`, now ending in
    `(code 1008, reason "...")`.
- **`TradingWsClient.RequestStreamAsync(method, parameters, ct)`** returns a `TradingWsResponseStream`
  (`IAsyncEnumerable<TradingWsResponse>` + `IAsyncDisposable`) with **every** response frame of one command (the ack and the later
  frames with the same id); `RequestAsync` still returns only the first. The command is sent when the `await` finishes, once, and is
  never retried or replayed (a refused signature throws `TradingWsError`, like `RequestAsync`). Enumerate it once (a second enumeration throws `InvalidOperationException`).
  - It ends when you leave the loop, cancel or dispose it. An error frame throws `TradingWsError`; a closed or refused connection throws
    `WebSocketException` (with the close code and reason) after the frames already queued; only the wait for the first frame times out
    (`RequestTimeoutMs`).
  - **`TradingWsOptions.StreamBufferSize`** (default 256, 1..65536; outside it throws `ValidationException`): frames queue up to this
    number. When the buffer is full the stream delivers what it holds, then throws `WebSocketException` ("the response stream buffer is
    full") and releases itself: frames are never dropped silently; the frame that did not fit and the later ones with the same id go to `OnEvent`.
  - Cancelling the token given to `RequestStreamAsync` releases the registration at once, even if you never enumerate or dispose
    the stream. A cancelled token is observed before every frame: `MoveNextAsync` throws `OperationCanceledException` and the frames still
    in the buffer are dropped (you chose to stop).
- **`SubscribeWithAckAsync`** on the trading WebSocket: `TradingWsClient.SubscribeWithAckAsync(channel, topics, timeoutMs = null, ct)`,
  `TradingWsService.SubscribeOrderEventsWithAckAsync(accountNo, timeoutMs = null, ct)` and
  `SubscribePortfolioEventsWithAckAsync(accountNo, timeoutMs = null, ct)`. They wait for the server's ack and return
  `SubscribeAckResult { Method, Channel, Status, Message, Subscribed, Rejected, Partial, Unparsed }` (namespace `SsiSdk`;
  `Rejected` is a list of `RejectedCategory(Category, Count)`, the names of the categories are the constants of `SubscribeRejectCategory`).
  - `Status` is only `ok` or `error`. An `error` ack, or any other status, throws `TradingWsError` (`ErrorCode` `SUBSCRIBE_ERROR`).
    No ack within `timeoutMs` (default `RequestTimeoutMs`) or a close while waiting throws `WebSocketException` (with the close code and reason when known).
  - `Message` is built by the SDK from the parts it recognised (for example `Subscribed to 2 topic(s). Denied (account): 1 topic(s)`), not the server's
    text, because the server writes topic names (account numbers) into that text. Use `Subscribed`, `Rejected` and `Partial` instead of reading
    `Message`. `Unparsed` is `true` when part of the server text was not recognised and was dropped: treat the result as incomplete.
  - A partly refused subscribe still has `Status = "ok"`: check `Partial` and `Rejected`. Categories: `Invalid`, `Denied (scope)`,
    `Denied (account)`, `Rejected (subscription limit reached)`. Topic names are never in the result, the error or the log.
  - Calls run one after another (the ack has no `id`). The existing `Subscribe*Async` methods are unchanged and do not wait.
    See Known limitations for the ack-matching limit.
- **Trading WebSocket batch with types**: `TradingWsService.PlaceBatchOrdersAsync(orders)` and `CancelBatchOrdersAsync(orders)` return
  `BatchOrderResponse` (`BatchRequestId`, `Results[]`; a cancel item also has `ClientCancelId`). Here `Success` is `true` **only** for the JSON
  boolean `true` (`"true"`, `"false"`, `"yes"`, `1`, `0`, null, `{}` or a missing key all give `false`); an unexpected `result` gives an empty `Results` and no
  exception. `Success = true` only means the server accepted the order; the final state of each order arrives in order events. A rejected
  request (for example 503) throws and sends exactly one frame; nothing is retried. `BatchNewOrdersAsync` / `BatchCancelOrdersAsync` are unchanged and
  still return the raw `TradingWsResponse`. The REST `TradingService` batch methods keep their lenient parsing of `Success`, so there the text `"true"` / `"1"` / `"yes"` is still read as true.
- `ServerErrorCode` constants for six codes: `RefreshTokenWrongType` (401106), `RefreshTokenMissingJti` (401107), `RefreshTokenMissingKeyId` (401108),
  `RequestCancelled` (499), `TokenClientIdMismatch` (500100) and `TokenScopesClaimMissing` (500101); they are also in the table behind `IsKnown`.
  The names come from the English `msg` of the server's error-code mapping. The meaning of these numbers is **not the same on every API**: the mapping files
  of Data.Api and Portal.Api give 401106-401108 the meaning "trading OTP invalid / expired / device token missing", and 500100 / 500101 are "internal error at the trading
  engine / order router" there (even in the Consumer.Api mapping the Vietnamese text of 500100 / 500101 says so). The refresh-token meaning is only confirmed where the
  code is raised (the auth refresh route). Branch on the code number and the API, not on the name alone. 401106-401108 are part of the set that needs a new OTP
  (`Constants.RefreshReauthCodes`, unchanged); 499 and 5001xx do not change how the SDK maps or retries errors. The meaning is not confirmed by the server team.
- **64-bit twins `<Name>Long`** for volumes and totals that were clamped to `int`. The existing `int` properties are unchanged (they still clamp at
  `int.MaxValue` / `int.MinValue`, and are not `[Obsolete]`); the `Long` property keeps the exact value (a JSON number or a numeric string, "123.0" is cut to
  123, null / missing / not a number is 0). Added on: `OrderStatusMessage` (`QuantityLong`, `OsQuantityLong`, `FilledQuantityLong`, `CancelQuantityLong`), `OrderMatchMessage`
  (`MatchQtyLong`), `PortfolioMessage` (`LongQtyLong`, `ShortQtyLong`, `NetLong`), `FCOOrderUpdateMessage`, `IntervalMessage` (`VolumeLong`), `TradeMessage`,
  `ForeignRoomMessage`, `PutMessage`, `OddLotMessage` (and `BidVolumesLong` / `AskVolumesLong` as `List<long>` on `QuoteMessage` and `OddLotMessage`), `OhlcData`
  (`VolumeLong`), `MarketIndexSummary` (`TotalTradeLong`, `TotalMatchLong`, `TotalDealLong`, `TotalPropBuyLong`, `TotalPropSellLong`), `SecuritiesSummary`, `EquityPosition`,
  `DerivativePosition` (`LongLong`, `ShortLong`, `NetLong`), `FCOInfo`, `FCOOrder` (including `OSQuantityLong`), the order book item `Order` (`QuantityLong`, `FilledQuantityLong`,
  `CancelQuantityLong`) and `MaxBuySellResponse` (`MaxBuyQuantityLong`, `MaxSellQuantityLong`). One twin is nullable and stays `null` when the server did not send the value:
  `SecuritiesInfo.ListedSharesLong` (`long?`; large caps can have more than 2,147,483,647 listed shares, so use it instead of `ListedShares`); all the others read 0.
- `TradingWsResponse.ServerProcessingTime` (`double?`, milliseconds, `null` when missing; only on the direct reply to a command, not on pushes, subscribe acks or
  refusals). `TradingEvent` (`Channel`, `Topic`, `Data` as raw JSON, `Kind`), `TradingEvent.FromFrame(frame)` and `TradingEventKind` (`order`, `portfolio`, `unknown`):
  a broadcast frame `{channel, topic, data}` received through `OnEvent` becomes an event. `ToString()` prints only the kind (the topic holds an account number).
- `PortfolioMessage.NotifyId` and `ConnectionId` (text; empty when missing or null).
- `FCOCancelResponse.Username` (text; empty when missing). It is left out of `ToString()`; do not log it.
- `PortfolioService`: the four position methods take a last parameter `querySummary` (default `true`), and `GetTodayOrdersAsync` / `GetHistoricalOrdersAsync` take last parameters `symbol` and `orderStatus`
  (not sent when null or blank). The new parameters come after `ct`, so old positional calls still compile; a build that references an old compiled DLL must be rebuilt. The values go to the server as given.
- `EquityAccountBalance` has five flags: `HasInterestLoan`, `HasOverdueFeeLoan`, `HasAdvanceCashT0`, `HasAdvanceCashT1`, `HasDividend`. For equity accounts the server currently sends
  `interestLoan`, `overdueFeeLoan`, `advancedCashT0`, `advancedCashT1` and `dividend` as `null` (or leaves them out), and the numeric properties then read `0`, the same as a real 0.
  A flag is `true` only when that response carried a number, so use it to tell "0" from "not provided". Types and defaults of the numeric properties are unchanged.
- **DEBUG log of REST requests and responses (masked).** With `Config.LogLevel = "DEBUG"` the SDK prints one request line and one response line for every REST send (method, path, query, headers, body, status, time in ms, size, and the server request / trace id when it comes in an allowed header), for example `--> GET /api/v3/data/indexList query="accountNo=***345" headers={"Authorization":"Bearer [redacted]"} body=- size=0`. Nothing extra is printed, and no masking work is done, at any other level (the default is `INFO`). In an OHLC file download every request is printed on its own with the tags `[seg i/N]` (list step), `[file k/M]` (file `k` of the `M` files of that list step that still have to be downloaded) and ` try=k` (from the second attempt). The list step (`GET data/file`) is printed in full, masked (`dataLink` is always `[redacted]`); the download step (`GET data/download`) prints metadata only (method, path, status, size, time): no query, headers, body, link or file name. Masking happens before anything reaches the logger: headers outside an allowlist show only their name, `Authorization` shows `Bearer [redacted]`; passwords, API key and secret, tokens, OTP / PIN, signatures, cookies, customer identifiers, `clientId`, `deviceId` and `username` become `[redacted]`; account numbers keep the last 3 characters (`***789`); the bodies of the authentication, refresh and request-OTP calls are `[redacted: auth body]`; `code` is masked only in request bodies under `/api/v3/trading`. It fails closed: when masking fails, takes more than 250 ms, or the JSON is nested deeper than 64 levels or is not well-formed, the field prints `[redacted: unable to log body]` (or the headers / query twin) instead of the raw value. Each body, query and header field is cut to 4096 bytes after masking (` [truncated N bytes]`), and a body above 4 MiB is skipped. Business data (prices, quantities, balances, order contents) is not masked. **DEBUG logs contain business data such as order contents and balances even though secrets are masked; do not enable DEBUG in production, and treat DEBUG logs as sensitive.** Masking is best effort; see the known limits in AGENT.md section 2.4 (JSON nested as a string four or more times, or three or more times in a query string; broken JSON embedded in text that does not start with `{` or `[`, an account number in a URL path or a bare token in free text, full-width key names, keys such as `bankAccount` and `myaccount` that are not masked, over-masking such as `tokenType`, and the loss of the body of malformed JSON because of fail closed).

### Changed
- **DEFAULT CHANGE: REST GET requests are retried by default.** A GET is now retried up to 3 times (at most 4 calls) on HTTP 502 / 503 / 504, on network-level connection errors
  (not TLS / certificate errors) and on request timeouts. The wait before a 5xx or connection-error retry grows from 0.5 s with a little jitter; at most 5 s per retry and 15 s in total for one request;
  a valid `Retry-After` on 502 / 503 / 504 is honoured up to 10 s. A **timeout** retry keeps the existing `Config.RetryDelayMs` base (default 2000 ms, doubled each time) with no jitter, now capped at 5 s per wait
  (it was uncapped: 2, 4, 8, 16, 32 s). There is no retry for POST, PUT, DELETE and PATCH (orders, transfers, authentication), for any 4xx, for 500, for 429 (which keeps its own wait) or for a call cancelled by the caller.
  Timeout retries of a GET now share this budget, so `MaxRetries` (default 5) no longer lets a GET retry more than `MaxGetRetries` times, which lowers the default number of GET timeout retries from 5 to 3
  (the GET timeout default was 5 attempts and is now 3). **`MaxGetRetries = 0` turns off all GET retries, timeouts included**, whatever `MaxRetries` says. `MaxRetries = 0` on its own still switches the timeout retry off.
  Each retry goes through the rate limiter and logs `GET retry n/N after HTTP 503: waiting X ms` at warn level. If your application needs a short total timeout, plan for up to 4 calls plus up to 15 s of waiting, or set
  `MaxGetRetries = 0`. A `MaxGetRetries` above 6 will not reach that many retries without a `Retry-After`, because of the 15 s total. A non-GET request that is explicitly marked for retry (the SDK's own services do not do this)
  still replays timeouts only, now also within the 5 s per wait and 15 s total caps.
- `Retry-After` given as a date is accepted only as a real HTTP-date (IMF-fixdate `Sun, 06 Nov 1994 08:49:37 GMT`, the old RFC 850 form or the asctime form); anything else (`12:00:05`, ISO-8601, a date without `GMT`,
  `1.5`, `1e3`) is ignored and the normal wait is used. A whole number of seconds is still accepted. Zero, negative, past, or more than one day ahead is ignored; a valid value is capped at 10 s.
- **DEFAULT CHANGE (fail closed): market data responses with an error `code`.** The market data methods (index list, index summary, securities by board / index, OHLC, securities summary, master data, corporate actions) throw
  `ApiException` when the body is an object whose `code` is not 200 or 204 (compared after trimming), even when `data` holds rows or is empty. For example `{"code":500}` without data used to return an empty list and now throws
  (the message is "Error code in response ..."; the exception carries the trimmed code, not the body). Usually the transport already throws for such a body when it carries `msg` / `message`, so this mostly affects bodies without a message.
  `{}`, `{"data":null}`, `{"data":[...]}`, `{"code":200}`, `{"code":204}`, a bare array and objects with neither `code` nor `data` are unchanged.
- **Stream WebSocket: a 403 is reported as 403.** A `{"code":403}` refusal frame after the upgrade used to be reported as a 401 `AuthenticationException`; it is now a `ForbiddenException` with status 403, like a handshake refused with HTTP 403.
  The message never contains the scope name or the server text. 401 is unchanged.
- **Topic filter `a-b` is a list of symbols, not a range.** `trade.ACB-SSI-HPG@tick` subscribes to ACB, SSI and HPG. A list holds at most 100 distinct symbols, each 1 to 64 letters, digits or `_`,
  and every symbol counts as one of the server's 100 subscriptions per connection. A list cannot be used with the `@*` interval (use one index or board code: `trade.VN30@*`). For `order` and `portfolio` the filter is `*` or one account key
  (letters, digits and `_`, with `-` allowed between parts; no length limit, neither in the SDK nor in the server) and is never split on `-`. The SDK now accepts lists and `_`, and refuses before sending: a 101st symbol, a symbol longer than 64 characters, a character other than letter / digit / `_`, and a list with `@*`.
  A comma is still refused (pass each symbol to `BuildMany`). The error message of an invalid topic filter no longer repeats the filter. Bare `trade.VN30` is only an exact key: use `@tick` for a symbol and `@*` for a basket or board.
- **Subscribe acknowledgements:** when the server answers a subscribe or unsubscribe with `ok` but refused part of it (`Invalid`, `Denied`, or `Rejected (subscription limit reached)`), the SDK logs one warning with the category and count only
  (no topic names, no server text); the category `Rejected (subscription limit reached)` is also recognised on error acks. No new event or callback.
- **`fco.list` takes dates only.** `GetFcoByDateAsync` (REST) and `ListFcoAsync` (WebSocket) accept `yyyy/MM/dd`. A `from` or `to` that carries a time (`2026/12/01 00:00:00`) now throws `ValidationException` before any request or frame
  is sent (the server answers 400213 anyway; the SDK does not cut the time silently). `null` means no filter; an empty string is still rejected. Creating an FCO still needs `yyyy/MM/dd HH:mm:ss`.
- **`TradingWsService.QueryOrderBookAsync`: `fromDate` and `toDate` are required** (`yyyy/MM/dd`, wire `from` / `to`, `fromDate <= toDate`), like the server validator (400004 for a wrong format, 400009 when from > to).
  A missing, empty or blank value now throws `ValidationException` at once and no frame is sent, instead of a 400004 from the server. The signature is unchanged (the `null` defaults stay); `symbol`, `orderStatus`, `pageIndex`
  and `pageSize` stay optional. The REST `GetHistoricalOrdersAsync` already required both dates.
- `GetIndexSummaryHistoricalAsync` and `GetBoardSummaryHistoricalAsync` check `tradingDate` locally and throw `ValidationException` before any request when it is not a real date in `yyyy/MM/dd` form (the server answers 400213). Valid input is unchanged.
- Date validation errors no longer echo the whole value the caller passed: at most 32 characters (then `...`), and control and non-ASCII characters are shown as `?`.
- **`StreamingType.FCOOrder` now has the value `"fcoEvent"` (it was `"fcoOrderEvent"`), and so does the default `FCOOrderUpdateMessage.Type`**, matching the `eventType` the server sends. The constant name is unchanged and parsing is unchanged,
  but code that compared `Type` with the old literal must be updated, and `StreamingType.FromValue("fcoOrderEvent")` now returns `null`.
- **Hidden in `ToString()`:** `FCOInfo.ClientID` (read from the server's `username`) is no longer printed by the default `ToString()`, string interpolation or `string.Format` of the record; the property, JSON serialization and equality are unchanged.
  `FCOCancelResponse.Username` is hidden the same way, and `FCOOrderUpdateMessage.Username` was never printed. This only reduces accidental logging; do not log these values. `AccountNo` is still printed by `FCOInfo.ToString()`.
- Reconnect: after a reconnect the SDK re-sends only what is still subscribed (an unsubscribe without topics clears that channel; channel and topic names that differ only in letter case count as one, the first spelling is kept; at most 100 topics are re-sent,
  the server's per-connection limit, with a warning when more were remembered).
- Retry and reconnect waits cannot overflow: the exponent is clamped in `Reconnect.BackoffDelay`, in `RestClient.RateWait` (the wait after an HTTP 429) and in `GetRetryPolicy.ExponentFor`. Results for normal attempt counts are exactly as before. For input that is not valid
  there is a small difference: a reconnect delay with base 0 and an attempt count of 1024 or more used to be `NaN` and is now the 50 ms floor; a GET retry number of 0 or less (not reachable through the SDK) now gives the first step (500 ms) instead of 5000 ms.
- **Batch limits.** The SDK default `Config.MaxBatchOrders` is **20** (unchanged). The server code default (`OrderConfig.MaxBatchOrderCount`) is **50**, set per environment, and the production value is not confirmed. Set `MaxBatchOrders` yourself if you need another size.
  Whether the SDK default should change is left to the person with authority and has not been decided. The XML docs that said "the server default is 20" were corrected.
- The old note "the server has no `data/file` endpoint" was wrong: the server has `GET data/file` and `GET data/download`. This release uses them for the four new download methods (see Added);
  `DownloadOhlc1MinuteAsync` / `DownloadOhlc1DayAsync` are removed (see Removed).
- Documentation of stream payloads: `OrderStatusMessage.Message` is always `rejectReason` (same as `RejectReason`; the server text of `errorMessage` is in `ErrorMessage`); `OrderStatusMessage.ErrorCode` is always empty on the server side today;
  a candle (`IntervalMessage`) always has `Type = trade`, index candles included. The stream WebSocket does not enforce a frame size limit (the SDK splits requests under 4000 bytes as a precaution); the server does not send `retryAfter`;
  a reconnect does not replay missed messages (the SDK only re-subscribes your topics, and the trading WebSocket does not reconnect or resume, so fetch a snapshot over REST after a reconnect).
- **DEFAULT CHANGE (no resend): trading WebSocket signature encoding `auto`.** `auto` (still the default and still named `auto`) signs every signed command
  (`order.place` / `amend` / `cancel` / `batchNew` / `batchCancel`, `fco.place` / `cancel`) in **hex** first, the form the server verifies. When the server refuses the signature
  (401006 / 401008 / 401013) `RequestAsync` and every `TradingWsService` order / FCO method throw that `TradingWsError` at once (server code and status kept; the message adds a hint,
  never the signature or the key) and send **exactly one** frame: the command is no longer resent with the other encoding, so a refusal can never place the same order twice.
  `auto` no longer remembers an encoding between commands (it is always hex). Before, `auto` signed in base64, resent the command once in hex (new id and timestamp) on those codes,
  and kept hex for the next commands. `SignatureEncoding = "hex"` and `"base64"` are unchanged (one frame, never resent). REST was not affected: it always signs in hex and never re-signs or resends.
- Version: `SsiSdk.csproj` and `Version.cs` are 3.4.2.
- **Security: errors of the OHLC list step (`GET data/file`) carry no link or token.** `ApiException.ResponseBody` of such an error now keeps only `code` and `msg` / `message` (a text value or a number; any other type, the file entries and the links are dropped). In `msg` / `message`, cut to 4096 characters first, every URL (any scheme, also percent-encoded), the download path, `token=...` and `Bearer ...` are masked (`***`, `token=***`, `Bearer ***`). A non-JSON error text and every response header value kept on the exception (`Headers`) are masked the same way. When masking a text fails, that text becomes `[redacted]`; when the reduction of the answer itself fails, or the answer is not a JSON object, `ResponseBody` is null (fail closed). A successful list answer is returned as received. If your code read other fields of `ResponseBody` for this call, they are no longer there.

### Fixed
- A `{"code":403}` refusal frame on the stream WebSocket was reported with status 401 (hard-coded); it is now 403 (see Changed).
- The reconnect delay (`Reconnect.BackoffDelay`) could be `NaN` or `Infinity` for a huge attempt count with base 0, and the wait after a 429 could wrap around for an attempt count of 64 or more; both are clamped (see Changed).
- A trading `RequestAsync` cancelled while it waited for the send lock left an entry in the pending table until the connection closed; it is now removed.
- The market data methods no longer return rows from a body whose `code` is an error (see Changed).
- The wait after a 429 refusal frame on the stream WebSocket (`Reconnect.RateLimitWait`) is now clamped to [30 s, 3 min] (`Constants.WsRateLimitMaxWaitMs = 180_000`); a `retryAfter` / `retry_after` value
  that is negative, NaN or infinite is ignored (30 s). A 429 without `retryAfter` still waits 30 s. Before, a very large value made `TimeSpan.FromSeconds` / `Task.Delay` throw inside the supervisor:
  the stream stopped silently (no `Failed` state, `LastError` null, no reconnect).
- The stream supervisor waited for the token refresh (60 s before the expiry) with no upper bound. A token expiry more than about 49.7 days ahead made `Task.Delay` throw, and an abnormal expiry
  (NaN, infinite, or so far ahead that `TimeSpan.FromSeconds` overflows) threw too: `ConnectAsync` had succeeded, then the stream stopped silently (no `Failed` state, `LastError` null, no reconnect).
  Each wait is now at most 24 h (`Constants.WsTokenRefreshMaxWaitMs = 86_400_000`): a refresh further away is waited for in 24 h steps, and after each step the remaining time is computed
  again from the current expiry (no reconnect and no new token in between). A NaN or infinite expiry counts as unknown, like a missing one: no proactive refresh. A refresh due within 24 h,
  and an expiry already past (refresh now), behave as before.
- The stream supervisor could refresh the token and reconnect in a tight loop when the expiry was still past (or within 60 s) right after a refresh. Two proactive
  refreshes are now at least 30 s apart (`Constants.WsTokenRefreshMinIntervalMs = 30_000`, monotonic clock): the next one waits out the rest, then refreshes. The first refresh after a connect is not delayed.
- The market stream reader no longer stops on a frame whose text cannot be decoded (for example an undecodable `channel`, or an ack whose `status` / `message` / `method` cannot be decoded).
  Before, the listener ended and `OnClose` reported 1006 although the server had not closed; now that one frame is dropped (no handler sees it) with one warning log line
  (frame length and exception type only) and reading goes on. Details under Known limitations.
- The stream supervisor no longer ends silently on a refusal frame (`@error`) whose `code` cannot be decoded: it logs one warning and reconnects, like for a 503 refusal frame;
  an undecodable `retryAfter` / `retry_after` is ignored like a missing one. Before, there was no reconnect, no `Failed` state and `LastError` stayed `null`. Details under Known limitations.
- The trading WebSocket reader no longer dies on undecodable text in a subscribe ack, a refusal frame or the `id` of any frame (no dead connection, no `OnClose`, no pending command failed by mistake).
  Details under Known limitations.

### Deprecated
- `[Obsolete]` (a compiler warning, not an error; an error with `TreatWarningsAsErrors`, see Upgrade notes) on properties the server does not send, which are always empty or `null`: `MarketIndexSummary.Index`, `MarketIndexSummary.Board`, `SecuritiesInfo.Index`,
  `SecuritiesSummary.Ceiling`, `SecuritiesSummary.Floor` and `SecuritiesSummary.RefPrice`. For ceiling, floor and reference price use `GetMasterDataAsync` (`MasterData.Ceiling`, `Floor`, `RefPrice`). Nothing is removed (removal is for a major version).

### Removed
- **BREAKING: `DownloadOhlc1MinuteAsync` and `DownloadOhlc1DayAsync`** (`MarketDataService`). They were in 3.3.2 and earlier but always threw `NotImplementedException`. There is no alias; use
  `DownloadOhlcByDateAsync`, `DownloadOhlcByRangeAsync`, `DownloadOhlcByYearAsync` or `DownloadOhlcDailyHistoryAsync` (see Added and Upgrade notes).
- Nothing else that was in a published release (3.3.2 and earlier). For completeness: while this release was being built, 64-bit twins were first added and then dropped again, so they are **not** part of 3.4.2: `Order.OsQuantityLong`
  (the server order book has no `osQuantity`, so it was always null) and the five `MarketIndexSummary.Total*StockLong` (`TotalAdvanceStockLong`, `TotalDeclineStockLong`, `TotalSteadyStockLong`, `TotalCeilingStockLong`,
  `TotalFloorStockLong`: they count symbols, which cannot exceed `int`). Code written against an unreleased build that used them must switch to the `int` properties (`MarketIndexSummary.TotalAdvanceStock` and so on).
  `OrderStatusMessage.OsQuantityLong` (stream) is kept.

### Known limitations
- Four pairs of `ServerErrorCode` names share one value (400104 `OtpSendFailed` / `SymbolRequired`, 401105 `InvalidApiCredential` / `TokenWithoutOtp`, 401114 `PushApprovalPending` / `SmartOtpPending`,
  401013 `SignatureMismatch` / `SignatureInvalid`): the number means two different things on different servers or endpoints. They are kept as aliases; branch on the number and the API.
- The batch limit: SDK default 20, server code default 50, production not confirmed (see Changed).
- `SubscribeWithAckAsync`: the subscribe ack has no `id`, so it is matched by method and channel. An ack that arrives after a timeout can be taken by the next subscribe on the same channel, and a plain `SubscribeAsync` sent
  in parallel on the same channel can produce an ack that the waiter takes. After a timeout, wait and re-check before subscribing again on the same channel. The result is read from the ack text of the server, which can change between server versions.
  A refusal frame that answers a subscribe is cleaned the same way; the topic names are counted and dropped.
- `OnClose`: when the server sends the `{"code":403}` refusal frame and then closes with 1008, `OnClose` is not called and `LastCloseInfo` may stay `null`; read the error (`ForbiddenException` / `TradingWsError`). A refusal frame that arrives
  after the first 500 ms of a stream connection is reported through the refusal path and not tied to the `ConnectAsync` call that already returned.
- Text that cannot be decoded. A JSON string with a lone surrogate escape (`\ud800`, `\udc00`, a reversed pair) makes `JsonElement.GetString()` throw. The trading WebSocket reader now survives these frames
  (no dead connection, no `OnClose`, no 1006, no pending command failed by mistake), in these places only:
  the subscribe ack (`status`, `message`, `method`, `channel`), the refusal frame that answers a subscribe, the plain refusal frame `{code,msg}`, and the `id` of any frame (fixed in 3.4.2).
  A frame whose `id` cannot be decoded matches no waiting command and no stream, and goes to `OnEvent` like a frame with a non-string `id`; a frame whose `method` or `channel` cannot be decoded is not taken as the ack (it also goes to `OnEvent`).
  An ack whose `status` or `message` cannot be decoded is an unknown ack: `SubscribeWithAckAsync` throws `TradingWsError` `SUBSCRIBE_ERROR`, also when the status was `ok` (the server may have subscribed). A refusal with undecodable text
  has the fixed text `rejection frame could not be decoded` (code `REJECTED`) or `subscribe refused by the server`; the server text is never echoed.
  Not covered: a response that matches a command and has an undecodable string in a field the caller reads (`method`, the error `code` / `message`) makes `RequestAsync` throw an `InvalidOperationException`
  (not a `TradingWsError`); it is thrown from `TradingWsResponse.FromFrame` for `method` and from `TradingWsProtocol.Unwrap` for the error `code` / `message`. Only that call fails, the reader stays alive.
  Documented: `TradingEvent.FromFrame` (new in 3.4.2) can throw an `InvalidOperationException` when `channel` or `topic` has an undecodable string; its doc says so.
  Such a frame reaches `OnEvent` (also a frame whose `id` cannot be decoded); only your handler is affected, the reader catches the error and stays alive. Catch the exception in your handler if you call `FromFrame` there.
  Fixed: the market stream reader (`Transport/WebSocketClient.cs` `ListenAsync`, with `Dispatch.RoutesOf` and `Dispatch.AckErrorCategory`) now also survives these frames. Before, a frame whose `channel` was an undecodable string,
  or an ack whose `status` (or `message`, or `method` in the log line) was, stopped the listener and `OnClose` reported 1006 although the server did not close. With auto-reconnect off, later frames were not read until the connection was restarted; with it on, the supervisor
  opened a new connection, so the stream came back but the data sent in between was lost (the server does not replay).
  Now the reader drops that one frame (fail closed: no handler sees it), writes one `WARN` log line with only the frame length and the exception type (never the frame, the channel or a topic), and keeps reading.
  No `OnClose`, no 1006, and the next valid frame reaches its handler. Only the "text cannot be decoded" errors are caught (`InvalidOperationException`, `ArgumentException`, `FormatException`, the same rule as the trading WebSocket reader);
  cancel, `Disconnect` and `Dispose` still stop the reader as before. The SSI server is not known to send such frames.
  Fixed: the stream supervisor reads the stored refusal frame (`@error`: `code`, `retryAfter` / `retry_after`) after the reader has stopped. A `code` or `retryAfter` / `retry_after` that cannot be decoded made that read throw
  outside any try, so the supervisor task ended without a word: no reconnect even with auto-reconnect on, no `failed` state, `LastError` stayed `null`. Now a frame whose `code` cannot be decoded counts as a transient refusal (like a 5xx): the supervisor writes one `WARN` log line
  (exception type only, never the frame) and reconnects, so `ReconnectCount` goes up and the `reconnected` state is emitted; the data sent in between is lost (the server does not replay). A refusal frame takes this path whatever the auto-reconnect setting is
  (this is how a 503 frame already behaved), so the bad frame behaves exactly like a 503 frame also with auto-reconnect off. A `retryAfter` / `retry_after` that cannot be decoded is ignored like a missing one (no log line;
  `retryAfter` is tried first, then `retry_after`, the first usable value wins), so it never hides the `code`. Frames with a decodable `code` (401/403 retry once then fail, 429 waits at least the rate-limit floor, 5xx and others reconnect) behave as before,
  also when their `retryAfter` / `retry_after` cannot be decoded, and a bad `msg` alone is still never read. Cancel, `Disconnect` and `Dispose` still stop the supervisor (the cancellation exception is not caught).
  Not covered: a REAL lone surrogate character (not a `\ud800` escape) in the text of a frame makes `Dispatch.Decode` throw. This can only happen with an `IWsConnection` other than the built-in `ClientWebSocketConnection` (a custom transport or a test double),
  because the built-in one cannot produce such a string from the wire. The reader then ends and `OnClose` reports 1006 (as before). Not changed.
  Not covered: `StreamingService.ListSubscriptionAsync` handles the `@list_subscription` reply in a handler that reads `trading` / `data`; a frame such as `{"trading":"\ud800","data":"x"}` makes that handler throw (caught per handler, the reader stays alive), but the
  `ListSubscriptionAsync` call then waits until its timeout instead of reporting the error. Not changed.
  The pushed-event reader of the trading WebSocket is covered by the `id` fix above. Other readers (for example a user handler that throws) are not changed: a handler error was already caught and logged per handler.
- A refusal frame is taken as the refusal of a subscribe only when its `method` is readable and is `SUBSCRIBE`; if `method` cannot be decoded it takes the plain refusal path. The subscribe refusal text is rebuilt without topic names (see above), so the server text of such a refusal is not available.
- `SubscribeAckResult.Rejected` has no limit on its number of items, and the warning log line has no length limit (categories and counts only, never topic names). Not changed in 3.4.2; the size is bounded by what the server sends.
- REST order book (`GetHistoricalOrdersAsync`): a missing date is reported with the parameter names `fromDate` / `toDate` (the WebSocket `QueryOrderBookAsync` says `from` / `to`), and the format of the two dates is not checked locally; the server checks it.
- `Order.OsQuantity` (and the stream `OrderStatusMessage.ErrorCode`) are read by the SDK but the server does not send them on this path, so they are always null / empty. A deprecation of `Order.OsQuantity` is recommended but not done (see Notes).
- `int` properties without a `Long` twin (for example `SecuritiesInfo.LotSize`, page sizes and counters) were left out on purpose because their values are small.
- Compatibility: the new optional parameters of `PortfolioService` are placed after `ct`; the source stays compatible but the binary signature changed, so rebuild code that references an old compiled DLL.

### Notes
- Version: `SsiSdk.csproj` and `Version.cs` are 3.4.2. Read the DEFAULT CHANGE items above before upgrading. The NuGet package version still comes from the git tag.
- `Order.OsQuantity` is **not** marked `[Obsolete]` in this release. It is read from a key the server order book does not send, so for server data it is always null; treat it as unused. Marking it deprecated is a recommendation, not a change made here.
- The `Long` twins use `decimal` parsing internally, not `double`: values above 2^53 stay exact. A value larger than `long.MaxValue` reads 0 (or `null` for the nullable twin).

## 3.3.2 - 2026-10-20

### Added
- Corporate actions (`GET /api/v3/data/corporateActions`) as two `MarketData` methods: `GetCorporateActionsAsync(symbol = null, language = "vn")` for today and
  `GetCorporateActionsHistoricalAsync(fromDate, toDate, symbol = null, language = "vn")` for a past range (the server allows at most 5 days per request).
  Both fetch every page and return `List<CorporateAction>` (`Symbol`, `EventTitle`, `ExrightDate`, `RecordDate`, `IssueDate`, `Exchange`, `Ratio`, all
  strings as the server sends them). Checked on the client before any call: date format, `from <= to`, 5-day span, symbol, language.
  Written from the official API doc; not yet run against the live server.

### Changed
- **BREAKING:** Trading WebSocket is no longer experimental. `TradingWs`, `TradingWsOptions`, `TradingWsClient`, `TradingWsService` and
  `TradingWsResponse` moved from the `SsiSdk.Experimental` namespace to the root `SsiSdk` namespace (next to `AuthClient`, `Config`
  and `TradingWsError`). The old namespace was removed without an alias or an `[Obsolete]` forwarder, so code that still says
  `using SsiSdk.Experimental;` no longer compiles. Names, signatures, defaults, signing and timeouts are unchanged, and `TradingClient` /
  `StreamClient` still do not open it for you. The log source is now `ssi_sdk.trading_ws` (was `ssi_sdk.experimental.trading_ws`).
  Migration:
  ```csharp
  // before: using SsiSdk.Experimental;
  using SsiSdk;
  await using TradingWsService ws = await TradingWs.ConnectAsync(auth);
  ```

## 3.3.0 - 2026-10-08

### Security
- Secrets no longer reach logs or exception text: the REST client logs only method and path (before 3.3.0 it also logged the
  request body and the signature); the WebSocket client no longer logs the `Authorization` header, raw frames or URL
  query strings; `Config.ToString()`, `Token` and the request models hide `ApiSecret`, `PrivateKey`, tokens, OTP and
  `TransactionId`; the body kept on an exception (`ResponseBody`) is masked (`Redact`).
- `AuthClient(config)` / `DataClient(...)` etc. no longer mutate the caller's `Config`.
- **Action for the owner:** older versions (3.2.x and below) wrote the Bearer token, the request body and the signature to the
  log. Revoke/rotate any token that was logged, and review log retention for those files.

### Durations are milliseconds
- **BREAKING:** every public duration is an integer number of milliseconds with an `Ms` suffix (no `TimeSpan`, no seconds).
  The old names are removed, there are no aliases: a compile error tells you where to change. Convert old values
  (seconds) by multiplying by 1000. `Retry-After` is still read as seconds on the wire and exposed in ms.

| Before (3.2.x / earlier 3.3.0 drafts) | Now | Type, default |
|---|---|---|
| `Config.TimeoutSeconds` | `Config.TimeoutMs` | `int`, `60000` |
| `Config.RetryDelay` (`double`, s) | `Config.RetryDelayMs` | `int`, `2000` |
| `Config.OtpPollInterval` (`double`, s) | `Config.OtpPollIntervalMs` | `int`, `5000` |
| `Config.OtpPollMaxWait` (`double`, s) | `Config.OtpPollMaxWaitMs` | `int`, `60000` |
| `RateLimitException.RetryAfter` (`double?`, s) | `RateLimitException.RetryAfterMs` | `long?` |
| `EnsureAuthenticatedAsync(pollInterval: TimeSpan?)` | `EnsureAuthenticatedAsync(pollIntervalMs: int?)` | |
| `WaitAsync(TimeSpan? timeout)` (client and streaming) | `WaitAsync(int? timeoutMs)` | |
| `PingAsync(double? intervalSeconds)` | `PingAsync(int? intervalMs)` | |
| `ListSubscriptionAsync(double timeoutSeconds = 5.0)` | `ListSubscriptionAsync(int timeoutMs = 5000)` | |
| `TradingWsOptions.RequestTimeout` (`TimeSpan?`) | `TradingWsOptions.RequestTimeoutMs` | `int?`, null takes `Config.TimeoutMs` |
| `TradingWsOptions.HandshakeGrace` (`TimeSpan`) | `TradingWsOptions.HandshakeGraceMs` | `int`, `500` |
| `TradingWsOptions.MaxRateLimitWait` (`TimeSpan`) | `TradingWsOptions.MaxRateLimitWaitMs` | `int`, `2000` |
| `TradingWsOptions.PingInterval` (`TimeSpan?`) | `TradingWsOptions.PingIntervalMs` | `int?`, `30000` |
| `Constants.DefaultTimeout` | `Constants.DefaultTimeoutMs` | `60000` |
| `Constants.DefaultRetryDelay` | `Constants.DefaultRetryDelayMs` | `2000` |
| `Constants.DefaultOtpPollInterval` / `DefaultOtpPollMaxWait` | `Constants.DefaultOtpPollIntervalMs` / `DefaultOtpPollMaxWaitMs` | `5000` / `60000` |
| `Constants.TokenExpirySkew` | `Constants.TokenExpirySkewMs` | `30000` |
| `Constants.RateLimitDefaultWait` / `RateLimitMaxWait` | `Constants.RateLimitDefaultWaitMs` / `RateLimitMaxWaitMs` | `1000` / `30000` |
| `Constants.WsReconnectMaxDelay` | `Constants.WsReconnectMaxDelayMs` | `60000` |
| `Constants.WsRateLimitBackoff` | `Constants.WsRateLimitBackoffMs` | `30000` |
| `Constants.WsTokenRefreshLead` | `Constants.WsTokenRefreshLeadMs` | `60000` |
| `Constants.WsStableSeconds` | `Constants.WsStableMs` | `10000` |

### Parity with Python 3.3.0
- **BREAKING:** `TradingWsError` moved from `SsiSdk.Experimental` to `SsiSdk` and derives from `WebSocketException`
  (`Code` / `StatusCode` are filled from the server frame).
- **BREAKING:** `TradingWs.ConnectAsync` fills a null `TradingWsOptions.RequestTimeoutMs`
  from `Config.TimeoutMs` (10000 when it is 0) and a blank `UserAgent` from `Config.UserAgent`, also when you pass your own
  options (the caller's object is not changed).
- **BREAKING:** `PortfolioService.GetEquityPositionsAsync` returns `List<EquityPosition>?` and `GetDerivativePositionsAsync`
  returns `AllDerivativePosition?`: null when the account has no such positions (before: an empty list / an empty object), same
  as the balance and PPMMR calls. The Open/Closed derivative calls still return a list.
- **BREAKING:** `Redact.SafeUrl` output (used in log lines) now keeps the path: `scheme://host[:port]/path`; userinfo, query and
  fragment are still dropped.
- `StreamingMethod`, `StreamingChannel`, `DataTopic`, `Constants` and the `Topic` builder (now in namespace `SsiSdk`, was
  `SsiSdk.Internal`) are public.
- Const-string enums (`Board`, `Timeframe`, `OrderSide`, `OrderType`, `OrderStatus`, `AccountType`, `StreamingType`, `FCOType`,
  `FCOOperator`, `FCOStatus`, `DataType`, ...) gained `FromValue(string?)`: matches a value or member name in any case and
  returns the canonical value, or null (Python `from_value`).
- `FCOParams.ToDict()` gives the wire-name dictionary; null and `""` are omitted, `0` is kept.
- `TradingWsService.FcoOrderBookAsync` defaults to `pageIndex = 1`, `pageSize = 10`.
- `Account.AccountType` keeps `""` when the server sends `""` (null only when absent).
- `WebSocketException` accepts `code`, `statusCode`, `responseBody` (masked) and `headers`.
- The streaming handler-error log line carries only the exception type name, not its message.

### Added
- `Config`: `TradingApiDomain` / `TradingApiUrl` (trading and account REST; default `https://api.ssi.com.vn`),
  `TradingWsDomain` / `TradingWsUrl` (default `wss://api.ssi.com.vn/ws/v3/trading`), `UserAgent`, `AutoReconnect`,
  `OtpPollIntervalMs`, `OtpPollMaxWaitMs`, `MaxBatchOrders` (default **20**). Blank or null domains fall back to the defaults.
- Exceptions: `SmartOtpPendingException`, `SmartOtpRejectedException`, `ReauthenticationRequiredException`,
  `DuplicateRequestException`; `RateLimitException` gained `StatusCode`, `RetryAfterMs`, `Limit`, `Remaining`, `Reset`;
  enum `ServerErrorCode` covers the auth/OTP/refresh/signature/trading/data codes the server documents. Any unusable
  refresh-token code (401101-401104, 401106-401108) forces re-authentication.
- `OtpResponse` and `RequestOtpTypedAsync()` (`TransactionId` exists only for Smart OTP).
- Market data: `IterOhlcAsync()` / `GetOhlcAllAsync()`; `securitiesSummary` and `masterdata` follow `pagesCount`;
  foreign-trade fields on `MarketIndexSummary`; `StockType` on `SecuritiesInfo`; optional `Ceiling`/`Floor`/`RefPrice` on
  `SecuritiesSummary`; `Timeframe.Allowed`.
- Trading: `PlaceBatchOrdersAsync()` / `CancelBatchOrdersAsync()` (`POST`/`DELETE /order/batch`, at most
  `Config.MaxBatchOrders`, signed over the whole body; `BatchPlaceOrderItem`, `BatchCancelOrderItem`,
  `BatchOrderResponse`, `BatchOrderResult`); `GetFcoStatusHistoryAsync()`; optional OTP `code` on every `PlaceFco*Async` and `CancelFcoAsync`; `OrderStatus` lists every status the server emits.
- The REST client follows the server's rate-limit headers: `X-RateLimit-Limit` caps the request rate (never above
  `Config.RateLimitPerSecond`; 0 stays unlimited), `X-RateLimit-Remaining: 0` rests one second, and a `429` on a `GET` is waited
  out (`Retry-After`, else 1 s doubling; at most 3 retries, never a wait over 30 s) before `RateLimitException` is thrown.
  Orders, `POST`, `PUT` and `DELETE` are never replayed. The last numbers are on `AuthClient.RateLimit`.
- Streaming: `UnsubscribeOrderStatusAsync` / `UnsubscribePortfolioAsync` / `UnsubscribeAllAsync`; typed handlers `OnMarketFlag`,
  `OnIndexSummary`, `OnOrder`, `OnOrderMatch`, `OnPortfolio` (alongside `OnData`/`OnTrading`, which still receive everything);
  `IsConnected`, `ReconnectCount`, `LastError` and `OnConnection` (`ConnectionEvent`); `ListSubscriptionAsync`,
  `SubscribeMarketAsync`, `SubscribeIndexTradeAsync`, `SubscribeIndexSummaryAsync`; `OrderMatchMessage`, `MarketDataMessage`,
  `IndexSummaryMessage`, `IndexTickMessage`; position fields on `PortfolioMessage`; clearer aliases (`SubscribeOrdersAsync`,
  `SubscribeIndexTicksAsync`, `SubscribeMasterDataAsync`, `SubscribeSessionFlagAsync`, `SubscribeTradesAsync`, ...).
- Streaming connections are supervised: reconnect with capped exponential backoff and jitter, a fresh token on every connect,
  a proactive reconnect before the token expires, the server's `{"code","msg"}` refusal frames honoured (401/403: refresh once;
  429: wait >= 30 s), automatic resubscribe, and the old socket always closed before a new one opens. Subscribe/unsubscribe
  requests are split into frames under 4000 bytes. Topics are validated before sending and upper-cased (accounts untouched).
- EXPERIMENTAL trading WebSocket in `SsiSdk.Experimental` (`TradingWs`, `TradingWsClient`, `TradingWsService`,
  `TradingWsOptions`, `TradingWsError`): signed order/FCO commands over `Config.TradingWsUrl`. Not used by `TradingClient`
  or `StreamClient`; the API may change in any release. Signature encoding defaults to `auto` (base64 first; a refused
  signature, 401006/401008/401013, means the command was not executed and is re-sent once as hex and remembered).
  The refusal frame sent after HTTP 101 throws `TradingWsError` from `ConnectAsync`; the command waits for `resetMs`
  when `remaining == 0` (at most 2 s); a keep-alive ping runs every 30 s. A browser-like `User-Agent` is sent (the gateway
  answers 403 to unknown ones); `Config.UserAgent` wins.
- Tests: a new xUnit project, `tests/SsiSdk.Tests` (redaction, topics, number/price parsing, rate limit, token expiry, batch
  validation, market-data helpers, stream dispatch/reconnect/resubscribe, trading WS protocol and client with a fake socket).
  The package does not include it.
- `ParseDate` also reads `dd/MM/yyyy HH:mm:ss` (FCO status history times).

### Changed
- The token-refresh request now carries the `Authorization` header like every other request (Python does the same; it used to be omitted).
- A response whose JSON body is a bare array is returned as that array, not rewrapped as `{"data": [...]}` (matches Python).
  `GetAccountInfoAsync` reads the bare array (or the `{"code": 204}` marker); an enveloped `{"data": [...]}` is now an `ApiException`.
- **BREAKING** Money, prices and quantities in every model, request and streaming message are `decimal` (were `double`).
- **BREAKING** `AuthenticateAsync(otp, transactionId)` makes one call to the token endpoint and no longer polls; a Smart OTP
  that is not approved yet throws `SmartOtpPendingException` (use `EnsureAuthenticatedAsync(transactionId: ...)`, which polls using `OtpPollIntervalMs`/`OtpPollMaxWaitMs`).
- **BREAKING** `clientRequestId` moved to the end of the parameter list of `PlaceOrderAsync` and the shortcut order methods and is
  optional (generated when null).
- **BREAKING** Only `GET` is retried on timeout. `POST`/`PUT`/`DELETE` (auth, OTP, orders, FCO) are sent exactly once.
- **BREAKING** `ApiException.Code` is the server's error code when the body has one (the HTTP status stays in `StatusCode`).
  HTTP 200 carrying a `code` other than 200/204 now throws `ApiException`; the empty-result marker `{"code": 204}` yields empty
  results instead of parse errors.
- **BREAKING** `EnsureAuthenticatedAsync` treats a token with unknown expiry (`ExpiresAt <= 0`) as expired, expires tokens 30 s
  early, and throws `ReauthenticationRequiredException` when the session cannot be refreshed (401101/401103 clear the stored
  token). Concurrent refreshes make one server call.
- **BREAKING** `Account.AccountType` is null when the server omits it (no default `Cash`) and the raw string for an unknown type.
- **BREAKING** `Order.OsQuantity` is null (the server never sends it); `FilledQuantity` and `CancelQuantity` read `filledQty` /
  `cancelQty`.
- **BREAKING** `SecuritiesInfo.LotSize` and `ListedShares` are nullable; the `availableCash` / `withdrawal` fallbacks are gone
  (balances read `advancedCashT0/T1`, `withdrawableSSI/VSDC`).
- **BREAKING** `FcoPrice` and the order price take `decimal?`; the market words (ATO/ATC/MTL/MP) go out as price `"0"`.
  Prices are plain decimal strings (never an exponent); `quantity` must be a positive integer; a missing price on a limit
  order is rejected instead of being sent as text.
- **BREAKING** FCO list methods take `int?` paging (null: the server's default) and a `from`/`to` date pair; `GetFcoByStatusAsync`
  has a single-status overload and a collection overload. Placing needs dates `yyyy/MM/dd HH:mm:ss` with `from <= to` and a window of
  at most 31 days.
- **BREAKING** `Config.DeviceId` is removed: every order/FCO sends this machine's id read from the OS (raw machine id: Windows
  `MachineGuid`, Linux machine-id, macOS `IOPlatformUUID`, else the MAC address / host name). A missing id can no longer fail an order.
- **BREAKING** `Config.MaxBatchOrders` defaults to 20 (the server's default; it was hard-coded to 50).
- **BREAKING** Streaming: callbacks receive typed messages; `OrderStatusMessage.Price` is `decimal?` (text for ATO/ATC/MP) and
  `ModifyTime` is now `ModifiedTime`; interval topics accept only `tick`/`1m`/`5m`; `trade.index.<code>` ticks are
  `IndexTickMessage`; large values are `long`; `onResponse` callbacks receive acks and no longer replace `OnData`/`OnTrading`/
  `OnHeartbeat`; topic types are matched without regard to case (the server sends `market.FLAG`).
- **BREAKING** Positions send `querySummary=true` explicitly and parse the derivative object; `maxBuySell` reads `purchasingPower`.
- **BREAKING** `GetOhlc1WeekHistoricalAsync` / `GetOhlc1MonthHistoricalAsync` throw `ValidationException` (the server rejects
  those timeframes, 400210). `DownloadOhlc1MinuteAsync` / `DownloadOhlc1DayAsync` throw `NotImplementedException` (no
  `data/file` endpoint yet) and `DownloadData` is removed.
- Validation: `RequireNonEmpty` treats `0`/`false` as present (it still rejects null, blank strings and empty collections).
- Numeric parsing accepts `"1234.0"` and `"2,493,089"` and rejects inf/nan.
- OHLC: a date-only `from`/`to` is completed to `00:00:00` / `23:59:59` (the server answers 400213 to a bare date); minute/hour
  OHLC with a `to` after today is cut to the end of today; `page`/`size` < 1 are refused locally.
- FCO: `fco/cancel` sends `deviceId`; operators given as `0..4` in responses are parsed; response models tolerate unknown
  enum values; `place_fco_stop` operators accept the string form.

### Deprecated
- `MaxBuySellResponse.PurchasePower` -> `PurchasingPower`;
  `DerivativeAccountBalance.CashWithdrawableSSI/VSDC` -> `WithdrawableSSI/VSDC`;
  `OrderStatusMessage.ModifyTime` -> `ModifiedTime`.

### Fixed
- `EquityPosition` now carries `T1BuyQuantity` / `T2BuyQuantity` (the server's `t1BuyQuantity` / `t2BuyQuantity`, added to REST and
  trading-WS `position` next to `t1SellQuantity` / `t2SellQuantity`); they were silently dropped.
- `SubscribeBoardAsync`/`SubscribeIndexAsync` (and their `Unsubscribe*` and the `*ExchangeTrades`/`*IndexConstituents` aliases) now
  send `trade.<code>@*`, `quote.<code>@*` and `room.<code>@*`, one request per type. By the server's routing
  (`ConnectionManager.IsBasketIndexPattern`/`IsExchangePattern`) a basket index or exchange is only fanned out to its symbols
  with the `@*` interval; the bare `trade.VN30`/`trade.HOSE` was acked "ok" but never matched a tick. The topic builder accepts
  `@*` (`Topic.StreamIntervalAll`) for `trade`/`quote`/`room`/`put`/`oddlot` with one concrete code. Based on reading the server
  code (its public docs still show the bare form); not yet confirmed against a live server.
- A comma list in one topic (`VNM,FPT`) is rejected with `ValidationException`: the server never splits on commas, so it was
  acked "ok" and matched nothing. Pass a list of filters instead (one topic each).
- `Sign` raised raw XML/base64 errors for a missing or malformed `PrivateKey`; it now throws `ValidationException` (fail closed,
  no key material in the message).
- A server refusal of a subscription (`Denied (account)`, `Denied (scope)`, `Invalid`) is logged as a warning (category only,
  never the topic or account); a failing user handler is logged with a masked message.
- A WebSocket frame that is not a JSON object no longer crashes the receive loop; the `PING_PONG` ack no longer raises in the
  heartbeat parser.
- The keep-alive loop stops with `Disconnect()`.
- A negative `MaxRetries` no longer breaks the retry loop.
- Malformed token responses are no longer marked with HTTP 202 (which made Smart OTP polling treat them as "pending").
- FCO responses also read the spec's casing (`price_operator`, `Username`, `IsPlaceOrder`, `matchedQuality`, `uniquedId`) as a fallback.

### Not ported from Python 3.3.0 (no .NET counterpart, or by design)
- Python's `TypeError` on an unknown `Config` option: C# object initialisers fail at compile time instead.
- Sync clients and `typing` helpers (`PriceLike`, `NumberLike`, `TypedDict` items, `mypy`): C# has the single async API and real types.
- `MarketIndexes.board_raw` and `DownloadData`/`DownloadDataRequest` (deprecated in Python).
- Awaitable stream callbacks: .NET handlers are plain `Action<T>`.
- `request_stream` / `stream` / `next_response` of the trading WebSocket client (multi-frame replies): only the first-frame `RequestAsync`. (Superseded in 3.4.2: `TradingWsClient.RequestStreamAsync` returns a `TradingWsResponseStream` of every frame with the request id. See 3.4.2 above.)
- The Python integration suite (`tests/integration`) and `tools/gen_api_methods.py`; `API_METHODS.md` is maintained by hand.

### Not implemented (by design, pending decisions)
- Bulk OHLC download (`DownloadOhlc*`: the server has no `data/file` endpoint yet). (Superseded in 3.4.2: the server does have `GET data/file` and `GET data/download`; 3.4.2 adds four download methods for them and removes `DownloadOhlc1MinuteAsync` / `DownloadOhlc1DayAsync`. See 3.4.2 above.)
- `fcoEvent` streaming. (Superseded in 3.4.2: `StreamingType.FCOOrder` exists with the value `fcoEvent` (it was `fcoOrderEvent` before 3.4.2). See 3.4.2 above.)
