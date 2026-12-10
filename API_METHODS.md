# API methods - ssi-sdk-dotnet 3.4.2

Every public method of the package `SSIDeveloper.FastConnect.Sdk` (namespace `SsiSdk`). All I/O methods are
`async` and take an optional trailing `CancellationToken ct` (not repeated below). There is one async API; the
Python sync/async pairs collapse into it. Money and prices are `decimal`.

Clients: `new AuthClient(config)`, then `new DataClient(auth)`, `new TradingClient(auth)`, `new StreamClient(auth)`.

## AuthClient / TokenManager

| Member | Description |
|--------|-------------|
| `AuthenticateAsync(otp?, transactionId?)` | One call to the token endpoint. Smart OTP not yet approved throws `SmartOtpPendingException`; this method never polls (use `EnsureAuthenticatedAsync(transactionId: ...)` to poll) |
| `RefreshAsync()` | Refresh with the refresh token (concurrent callers share one server call) |
| `EnsureAuthenticatedAsync(...)` | A valid access token: current, refresh, OTP login, or Smart OTP polling (`pollIntervalMs`, `pollMaxRetries`, default `Config.OtpPollIntervalMs`/`OtpPollMaxWaitMs`); `ReauthenticationRequiredException` when the session is gone |
| `RequestOtpAsync()` / `RequestOtpTypedAsync()` | Ask for an OTP; the typed form returns `OtpResponse` (`TransactionId` only for Smart OTP) |
| `SetToken(token)` | Use a token you already hold |
| `Token`, `AccessToken`, `IsTokenExpired`, `HasRefreshToken`, `CanRefresh`, `IsRefreshTokenExpired` | State. Unknown expiry counts as expired; tokens expire 30 s early |
| `RateLimit` | Last `X-RateLimit-*` numbers seen by the REST client |

## DataClient.MarketData (`MarketDataService`)

| Method | Description |
|--------|-------------|
| `GetOhlc1MinuteAsync` / `3Minute` / `5Minute` / `15Minute` / `1Hour` (`symbol`) | Today's candles |
| `GetOhlc1MinuteHistoricalAsync` / `3Minute..` / `5Minute..` / `15Minute..` / `1Hour..` / `1DayHistoricalAsync` (`symbol, fromDate, toDate, page, size`) | Candles for a range; a date-only bound becomes `00:00:00` / `23:59:59`; an intraday `to` in the future is cut to today |
| `GetOhlc1WeekHistoricalAsync` / `GetOhlc1MonthHistoricalAsync` | Throw `ValidationException`: the server rejects these timeframes (400210) |
| `IterOhlcAsync(...)` | `IAsyncEnumerable<OhlcData>` over every page |
| `GetOhlcAllAsync(...)` | All pages into one list |
| `DownloadOhlcByDateAsync` / `DownloadOhlcByRangeAsync` / `DownloadOhlcByYearAsync` / `DownloadOhlcDailyHistoryAsync` | Download 1m / 15m / 1d OHLC Parquet files to a directory; return `Task<List<OhlcFile>>`. See "OHLC file download" below |
| `GetIndexesAsync()` / `GetIndexesByBoardAsync(board)` | Market indexes |
| `GetIndexSummaryAsync(index)` / `GetIndexSummaryHistoricalAsync(index, tradingDate)` | Index summary. `tradingDate` is checked locally: a real date in `yyyy/MM/dd`, else `ValidationException` before any request |
| `GetBoardSummaryAsync(board)` / `GetBoardSummaryHistoricalAsync(board, tradingDate)` | Board summary (same `tradingDate` check) |
| `GetSecuritiesInfoAsync(symbol)` / `GetSecuritiesInfoByIndexAsync(index)` / `GetSecuritiesInfoByBoardAsync(board)` | Instrument info (`StockType`, nullable `LotSize`/`ListedShares`; `ListedSharesLong` is the exact `long?`) |
| `GetSecuritiesSummaryAsync(symbol)` / `GetSecuritiesSummaryHistoricalAsync(symbol, from, to)` | Securities summary (follows `pagesCount`) |
| `GetSecuritiesSummaryByIndexAsync(index)` / `GetSecuritiesSummaryByIndexHistoricalAsync(index, from, to)` | Summary of an index's constituents |
| `GetMasterDataAsync()` / `GetMasterDataHistoricalAsync(from, to)` | Ceiling / floor / reference prices (follows `pagesCount`) |
| `GetCorporateActionsAsync(symbol?, language = "vn")` | Today's corporate actions (dividends, bonus shares, rights issues, ...); fetches every page (pageSize 100), `List<CorporateAction>` with all-string fields |
| `GetCorporateActionsHistoricalAsync(from, to, symbol?, language = "vn")` | Same for a past range (`YYYY/MM/DD`, at most 5 days); `ValidationException` on a bad date, range, symbol (alphanumeric, max 20) or language (`vn`/`en`) |

Market data methods that read a response body throw `ApiException` when the body is an object whose `code` is not 200 or 204 (after trimming), even if `data` is present (fail closed).
`MarketIndexSummary.Index` / `Board`, `SecuritiesInfo.Index` and `SecuritiesSummary.Ceiling` / `Floor` / `RefPrice` are `[Obsolete]`: the server does not send them (use `GetMasterDataAsync` for ceiling, floor and reference price).
Volumes and totals have a 64-bit twin `<Name>Long` next to the clamped `int` property (`OhlcData.VolumeLong`, `MarketIndexSummary.TotalMatchLong`, `SecuritiesSummary.TotalBuyLong`, ...).

### OHLC file download (Parquet)

The four methods below ask the server for download links (`GET data/file`), then download the Parquet files into a directory you name. They return `Task<List<OhlcFile>>`.
Common trailing parameters: `bool overwrite = false, CancellationToken ct = default, OhlcDownloadOptions? options = null` (`options` is last).

| Method | Parameters before `overwrite` |
|--------|-------------------------------|
| `DownloadOhlcByDateAsync` | `string symbol, string timeframe, string date, string destDir` |
| `DownloadOhlcByRangeAsync` | `string symbol, string timeframe, string fromDate, string toDate, string destDir` |
| `DownloadOhlcByYearAsync` | `string symbol, string timeframe, int year, string destDir` |
| `DownloadOhlcDailyHistoryAsync` | `string symbol, string destDir` (no timeframe, no dates: the 1d file) |

```csharp
using SsiSdk;
using SsiSdk.Models;

// data is a DataClient created from an authenticated AuthClient (see Clients above)
const string dir = "ohlc-data";

// The 1m file(s) that hold one day
List<OhlcFile> day = await data.MarketData.DownloadOhlcByDateAsync("SSI", Timeframe.Minute1, "2026/11/18", dir);

// The 15m files that cover a range (dates are YYYY/MM/DD, inclusive)
List<OhlcFile> range = await data.MarketData.DownloadOhlcByRangeAsync(
    "SSI", Timeframe.Minute15, "2026/09/01", "2026/11/30", dir);

// A whole year, with a lower size limit and a cancel token
using var cts = new CancellationTokenSource(TimeSpan.FromHours(1));
var options = new OhlcDownloadOptions { MaxFileBytes = 512L * 1024 * 1024, FileDeadline = TimeSpan.FromMinutes(10) };
List<OhlcFile> year = await data.MarketData.DownloadOhlcByYearAsync(
    "SSI", Timeframe.Minute15, 2025, dir, ct: cts.Token, options: options);

// The 1d history file, refreshed even if it is already there
List<OhlcFile> daily = await data.MarketData.DownloadOhlcDailyHistoryAsync("SSI", dir, overwrite: true);

foreach (OhlcFile f in daily)
    Console.WriteLine($"{f.Path} {f.SizeBytes} bytes, from {f.PeriodStart?.ToString() ?? "-"}, existed={f.AlreadyExisted}");
```

**`OhlcFile`** (`SsiSdk.Models`): `Path` (absolute path), `Symbol` (upper case), `Timeframe` (`"1m"`, `"15m"` or `"1d"`), `PeriodStart` / `PeriodEnd` (`DateOnly?`: the first and last day the FILE covers, null for 1d),
`SizeBytes` (`long`), `AlreadyExisted` (`bool`: true when the file was already there and skipped). It never holds the download link, the file token or a server header.
Files are named `<SYMBOL>_1m_<ddMMyyyy>.parquet`, `<SYMBOL>_15m_<MMyyyy>.parquet` and `<SYMBOL>.parquet` (1d).

**What to know**
- `timeframe` is a `string`: `Timeframe.Minute1` (`"1m"`) or `Timeframe.Minute15` (`"15m"`). `"1d"` is refused by the three date methods (`ValidationException`); use `DownloadOhlcDailyHistoryAsync`.
- Files come whole: one week for 1m, one month for 15m, the full history for 1d. A file can hold days outside the range you asked for; filter after you read it. `PeriodStart` / `PeriodEnd` are the days the file covers, not your range.
- No data for the request gives an empty list (not an error).
- Input rules: `symbol` is 1-12 ASCII letters or digits (made upper case); dates are real `YYYY/MM/DD` and `fromDate <= toDate`; a `date` / `toDate` after today (Vietnam time, UTC+7) and a `year` after the current year are refused
  (`ValidationException`). For the current year the range ends today. A 1m range is asked in pieces of at most 2 months, so the default `MaxRequests` of 60 covers about 10 years; a longer range is refused.
- By default an existing file is kept (`AlreadyExisted = true`, nothing is downloaded). That also keeps an old copy of the current week or month: pass `overwrite: true` to refresh it (every file of the call is downloaded again).
- Files are downloaded one after another. On an error the call stops at once and throws; no partial list is returned. Files already finished stay on disk, so running again with `overwrite: false` continues. While a file is being
  written it is a temporary `.<name>.<random>.part` file in `destDir`; if the process is killed it can be left behind, delete it by hand. Cancel with the `CancellationToken` (`OperationCanceledException`; the temporary file is removed).
- `destDir` must not be empty or only spaces; it is created when missing. On Unix a file is created with mode 0600 (no effect on Windows).
- The SDK does not read Parquet. Open the files with a Parquet library for .NET (for example Parquet.Net) and keep the rows you need; for the column names see the schema supplied by the data provider.
- Requires a token, like the other market data methods.

**`OhlcDownloadOptions`** (per call; null property = default; a value that is not positive is a `ValidationException`): `MaxFileBytes` (`long?`, default 2 GiB, a larger file is an `ApiException`),
`MaxRequests` (`int?`, default 60, most `data/file` requests for the call), `FileDeadline` (`TimeSpan?`, default 30 minutes, at most about 24 days: total time for ONE file with its retries and waits; when it runs out the call ends with `ApiException`, no retry).

**`Config.DownloadHosts`** (`IReadOnlyList<string>`, default empty): set it only if the server hands out download links on a host other than the host of `ApiUrl`. With the default, only the host and port of `ApiUrl` are accepted.
Entries are `host` or `host:port` (port 443 when left out; ASCII, no scheme, path, user info or spaces; at most 16 entries). An IP literal is accepted only when it is listed. A bad value throws `ValidationException` on assignment.

```csharp
config.DownloadHosts = new[] { "download.example.com" };   // placeholder: use the host that appears in your environment
```

**Security.** A download link contains a file token, so the SDK never prints or logs it, and it is not in `OhlcFile` or in exception messages. The access token is sent only to a link that passes the checks (`https`, or `http` only when `ApiUrl` is itself `http`, as in local testing; path `/api/v3/data/download`,
at most 4096 printable ASCII characters, no user info, host and port equal to `ApiUrl` or listed in `DownloadHosts`); another link is rejected without a request. Redirects are never followed. Do not build or log links yourself.

**Errors**

| Situation | You get |
|-----------|---------|
| Bad argument or option, unusable `destDir`, an existing destination that is not a regular file | `ValidationException` |
| Server refuses the file list, bad reply, rejected link, redirect, TLS error, file too large or empty, cannot write the file, per-file deadline reached | `ApiException` (generic message; TLS error and deadline are final, no retry) |
| Server code `403214` (token wrong, expired or used) | One fresh link for that file and one more try; if it fails again, `ForbiddenException` |
| Server code `429212` (too many downloads) | Waits `Retry-After` (seconds, decimals accepted; else 1 s doubling, at most 30 s) and reuses the link; at most 3 tries per file, then `RateLimitException` |
| Server code `503207`, broken or stalled transfer | New link and retry (0.5 s doubling), at most 3 tries per file, then `ApiException` |
| Server code `404214` | `ApiException` with `Code` `"404214"`, no retry |
| Other 401 / 403 / 429 / HTTP error from the download host | `AuthenticationException` / `ForbiddenException` / `RateLimitException` / `ApiException`, no retry |
| No data for the request (server says "No data in requested range") | Empty list |

**Errors of the list step (`GET data/file`).** The exception is built from a reduced copy of the answer so that no link or token is in it: `ApiException.ResponseBody` keeps only `code` and `msg` / `message` (a text value or a number; any other type is dropped). In `msg` / `message` (cut to 4096 characters first) every URL, the download path, `token=...` and `Bearer ...` are masked (`***`, `token=***`, `Bearer ***`); a non-JSON error text and every value in `Headers` are masked the same way. If masking a text fails, that text becomes `[redacted]`; if the reduction of the answer itself fails, or the answer is not a JSON object, `ResponseBody` is null (fail closed). A successful list answer is returned as received.

Not verified against a live server: these rules come from the SDK and the FastConnect source code, not from the deployed environment.

## TradingClient.Account (`AccountService`)

| Method | Description |
|--------|-------------|
| `GetAccountInfoAsync()` | Accounts of the user; `AccountType` is null when the server omits it |

## TradingClient.Portfolio (`PortfolioService`)

| Method | Description |
|--------|-------------|
| `GetEquityBalanceAsync(accountNo)` / `GetDerivativeBalanceAsync(accountNo)` | Balances (`WithdrawableSSI/VSDC`; `CashWithdrawable*` are `[Obsolete]` aliases). `EquityAccountBalance` has `HasInterestLoan`, `HasOverdueFeeLoan`, `HasAdvanceCashT0`, `HasAdvanceCashT1`, `HasDividend`: `true` only when the response carried a number (the server sends these five as null for equity accounts, so the numeric property reads 0) |
| `GetEquityPositionsAsync(accountNo)` | Positions (sends `querySummary=true` by default); `List<EquityPosition>?`, null when there are none. Optional last parameter `querySummary` (after `ct`), passed to the server as given |
| `GetOpenDerivativePositionsAsync` / `GetClosedDerivativePositionsAsync` (`accountNo`) | Derivative positions (empty list when none); same optional `querySummary` |
| `GetDerivativePositionsAsync(accountNo)` | Open and closed; `AllDerivativePosition?`, null when there are none; same optional `querySummary` |
| `GetTodayOrdersAsync(accountNo)` / `GetHistoricalOrdersAsync(accountNo, from, to)` | Order book (`OsQuantity` is null: the server never sends it). Optional last parameters `symbol` and `orderStatus` (after `ct`; not sent when null or blank, passed as given). `from` / `to` are required for the historical call; the format is checked by the server |
| `GetEquityPpmmrAsync(accountNo)` / `GetDerivativePpmmrAsync(accountNo)` | PPMMR |

## TradingClient.Trading (`TradingService`)

| Method | Description |
|--------|-------------|
| `PlaceOrderAsync(accountNo, symbol, side, quantity, price?, orderType, clientRequestId?)` | Place an order. `clientRequestId` is the idempotency key, generated when null |
| `PlaceLimitOrderAsync` / `PlaceMarketOrderAsync` / `PlaceAtoOrderAsync` / `PlaceAtcOrderAsync` | Shortcuts; market-priced types send price `"0"` |
| `ModifyOrderPriceAsync` / `ModifyOrderPriceByOrderIdAsync` / `ModifyOrderQuantityAsync` / `ModifyOrderQuantityByOrderIdAsync` | Amend |
| `CancelOrderAsync(accountNo, clientRequestId)` / `CancelOrderByOrderIdAsync(accountNo, orderId)` | Cancel |
| `PlaceBatchOrdersAsync(IReadOnlyCollection<BatchPlaceOrderItem>)` | `POST /order/batch`, at most `Config.MaxBatchOrders` (default 20: the SDK default; the server code default is 50, set per environment, production not confirmed), signed over the whole body; one bad order rejects the batch before sending |
| `CancelBatchOrdersAsync(IReadOnlyCollection<BatchCancelOrderItem>)` | `DELETE /order/batch` |
| `GetMaxBuySellAsync(accountNo, symbol, price)` / `GetMaxBuySellAtMarketPriceAsync(accountNo, symbol)` | Max buy/sell (`PurchasingPower`) |
| `PlaceFcoGtdAsync` / `PlaceFcoStopAsync` / `PlaceFcoStopLimitAsync` / `PlaceFcoTrailingStopAsync` / `PlaceFcoTrailingStopLimitAsync` / `PlaceFcoOcoAsync` / `PlaceFcoBullBearAsync` | FCO placement; prices are `FcoPrice` (a `decimal` or a market word such as `"MTL"`); optional OTP `code`; dates `yyyy/MM/dd HH:mm:ss`, `from <= to`, window <= 31 days |
| `CancelFcoAsync(fcoId, code?)` | Cancel an FCO |
| `GetFcoByAccountNoAsync` / `GetFcoBySymbolAsync` / `GetFcoByStatusAsync` / `GetFcoByDateAsync` | FCO lists (`int?` paging; the server's own default applies when null). `GetFcoByDateAsync` takes dates only (`yyyy/MM/dd`); a bound with a time throws `ValidationException` before any request, `null` means no filter |
| `GetFcoByIdAsync(accountNo, fcoId)` | One FCO |
| `GetFcoOrderBookAsync(fcoId, pageIndex, pageSize)` | Orders spawned by an FCO |
| `GetFcoStatusHistoryAsync(fcoId)` | Status history of an FCO |

## StreamClient / StreamingService

Handlers are plain `Action<T>` and run on the receive thread: keep them short. Frames the SDK cannot read are dropped.

| Member | Description |
|--------|-------------|
| `ConnectAsync()` / `DisconnectAsync()` / `Disconnect()` / `WaitAsync(timeoutMs?)` | Lifecycle. The connection is supervised: capped exponential backoff with jitter, fresh token per connect, proactive reconnect before token expiry (two proactive token refreshes at least 30 s apart, `Constants.WsTokenRefreshMinIntervalMs`; the first one after `ConnectAsync` is not delayed), 401/403 refresh once, 429 wait >= 30 s, automatic resubscribe |
| `IsConnected`, `ReconnectCount`, `LastError` | State |
| `OnData`, `OnTrading`, `OnHeartbeat` | Catch-all handlers (still receive everything) |
| `OnMarketFlag`, `OnIndexSummary`, `OnOrder`, `OnOrderMatch`, `OnPortfolio` | Typed handlers |
| `OnConnection` (`ConnectionEvent`) | connected / reconnected / disconnected / failed |
| `OnClose` (`Action<CloseInfo>?`), `LastCloseInfo` (`CloseInfo?`) | Close code and short reason when the server ends the connection (also on `StreamingService`). Called once per close; not called for a close you start (`Disconnect`, `DisconnectAsync`, token refresh) and not when the server refuses the connection at the handshake (403 / 1008). A socket that drops with a transport error reports 1006; a close frame without a status reports 0. The reason is informational, not a contract. Reconnect is unchanged |
| `PingAsync(intervalMs?)` / `StopPingLoop()` | Keep-alive |
| `SubscribeSymbolTradeAsync` / `Quote` / `Room` / `PutThrough` / `OddLot` / `Ohlcv(interval)` | Per-symbol topics (aliases: `SubscribeTradesAsync`, `SubscribeQuotesAsync`, `SubscribeForeignRoomAsync`, `SubscribePutThroughAsync`, `SubscribeOddLotAsync`, `SubscribeCandlesAsync`) |
| `SubscribeMarketAsync`, `SubscribeMarketFlagAsync`, `SubscribeIndexTradeAsync(indices, interval?)`, `SubscribeIndexSummaryAsync` | Market / index topics (aliases: `SubscribeMasterDataAsync`, `SubscribeSessionFlagAsync`, `SubscribeIndexTicksAsync`) |
| `SubscribeSymbolAsync`, `SubscribeBoardAsync`, `SubscribeIndexAsync`, `SubscribeExchangeTradesAsync`, `SubscribeIndexConstituentsAsync` | Combined / board / index-constituent topics; board and index send `trade.<code>@*`, `quote.<code>@*`, `room.<code>@*` (one request per type, unsubscribe uses the same topics) |
| `SubscribeOrderStatusAsync(accountNo)` / `SubscribeFcoOrderStatusAsync` / `SubscribePortfolioAsync` | Account topics (aliases: `SubscribeOrdersAsync`, `SubscribePositionsAsync`) |
| `Unsubscribe...Async` for every subscribe above | Mirror of each subscribe |
| `ListSubscriptionAsync(timeoutMs = 5000)` | Topics the server holds for this connection |
| `UnsubscribeAllAsync()` | Drops every subscription and clears the resubscribe book |

Interval topics accept only `tick`, `1m`, `5m`; `trade.index` with an interval needs one concrete index.
The interval `*` (`Topic.StreamIntervalAll`) is for `trade`/`quote`/`room`/`put`/`oddlot` with one concrete index or exchange code
(`trade.VN30@*`, `quote.HOSE@*`). A topic filter is one of `*`, a code or a list of codes joined with `-` (`trade.ACB-SSI-HPG@tick`
subscribes to ACB, SSI and HPG; it is a list, not an alphabetical range). A list holds at most 100 distinct codes, each 1 to 64
letters, digits or `_`; every code counts as one of the server's 100 subscriptions per connection; a list cannot be used with `@*`.
For `order` and `portfolio` the filter is `*` or one account key and is never split on `-`. A comma list (`VNM,FPT`) is rejected,
pass several filters (`Topic.BuildMany`) instead.
Subscribe requests are split into frames under 4000 bytes.

## SsiSdk (trading WebSocket)

Needs `Config.PrivateKey` for commands that change state. Not used by `TradingClient` / `StreamClient`.

| Type / member | Description |
|---------------|-------------|
| `TradingWs.ConnectAsync(auth, options?)` | Connect and return a `TradingWsService` |
| `TradingWsOptions` | `RequestTimeoutMs` (`int?` ms, null takes `Config.TimeoutMs`), `SignatureEncoding` (`auto`/`base64`/`hex`; default `auto` signs in hex; a refused signature, 401006/401008/401013, throws `TradingWsError` at once and the command is never resent, in every mode), `HandshakeGraceMs`, `RespectRateLimit`, `MaxRateLimitWaitMs`, `PingIntervalMs`, `UserAgent`, `StreamBufferSize` (frames queued by `RequestStreamAsync`, default 256, 1..65536, else `ValidationException`) |
| `TradingWsClient` | `ConnectAsync`, `CloseAsync`, `RequestAsync(method, params)`, `RequestStreamAsync(method, params)`, `SubscribeAsync`, `SubscribeWithAckAsync(channel, topics, timeoutMs?)`, `UnsubscribeAsync`, `PingAsync`, `OnEvent`, `OnClose`, `LastCloseInfo`, `RateLimit`, `Rejection`, `IsConnected`. No reconnect: create a new one after a drop |
| `TradingWsResponseStream` (from `RequestStreamAsync`) | `IAsyncEnumerable<TradingWsResponse>` + `IAsyncDisposable`, `RequestId`. Every response frame of one command (the ack and later frames with the same id); `RequestAsync` returns only the first. The command is sent once when the `await` finishes and is never retried. Enumerate once (`await foreach (var r in stream.WithCancellation(ct))`); leave the loop, cancel or dispose to release it. Only the wait for the first frame times out (`RequestTimeoutMs`). An error frame throws `TradingWsError`; a closed or refused connection throws `WebSocketException` (with the close code and reason) after the queued frames. A full buffer (`StreamBufferSize`) throws `WebSocketException` after the queued frames and the frame that did not fit and the later ones go to `OnEvent` (nothing is dropped silently). A cancelled token is observed before every frame (`OperationCanceledException`; the frames left in the buffer are dropped). Use `RequestAsync` when you only need the ack |
| `TradingWsService` (also `Client`, `CloseAsync`, `DisposeAsync`) orders | `PlaceOrderAsync`, `AmendOrderAsync`, `CancelOrderAsync`, `PlaceBatchOrdersAsync(orders)` / `CancelBatchOrdersAsync(orders)` (typed `BatchOrderResponse`: `BatchRequestId`, `Results[]`; `Success` is true only for the JSON boolean `true` and only means the server accepted the order, the final state arrives in order events; never retried), `BatchNewOrdersAsync` / `BatchCancelOrdersAsync` (raw `TradingWsResponse`), `CommandAsync` |
| `TradingWsService` FCO | `PlaceFcoGtd/Stop/StopLimit/TrailingStop/TrailingStopLimit/Oco/BullBearAsync`, `CancelFcoAsync`, `ListFcoAsync` (one `processStatus`), `FcoOrderBookAsync`, `FcoStatusHistoryAsync` |
| `TradingWsService` events | `SubscribeOrderEventsAsync(accountNo)`, `SubscribePortfolioEventsAsync`, `Unsubscribe...`, `UnsubscribeAllEventsAsync` (one explicit account: no `*`, no `,`) |
| `TradingWsService` events with ack | `SubscribeOrderEventsWithAckAsync(accountNo, timeoutMs?)`, `SubscribePortfolioEventsWithAckAsync(accountNo, timeoutMs?)` (and `TradingWsClient.SubscribeWithAckAsync`): wait for the server ack, return `SubscribeAckResult` (`Method`, `Channel`, `Status`, `Message`, `Subscribed`, `Rejected`, `Partial`, `Unparsed`; namespace `SsiSdk`) |
| `TradingWsService` queries | `QueryPositionAsync`, `QueryMaxBuySellAsync`, `QueryAccountBalanceAsync`, `QueryPpmmrAccountAsync`, `QueryOrderBookAsync` (`fromDate` and `toDate` are required, `yyyy/MM/dd`, `fromDate <= toDate`: missing, empty or blank throws `ValidationException` and sends no frame; `symbol`, `orderStatus`, `pageIndex`, `pageSize` optional). `ListFcoAsync` takes dates only (`yyyy/MM/dd`) |
| `TradingWsResponse`, `TradingEvent` | `TradingWsResponse.ServerProcessingTime` (`double?` ms; only on the direct reply to a command). `TradingEvent.FromFrame(frame)` turns a broadcast frame `{channel, topic, data}` from `OnEvent` into a `TradingEvent` (`Channel`, `Topic`, `Data`, `Kind` from `TradingEventKind`: `order` / `portfolio` / `unknown`); its `ToString()` prints only the kind |
| `SsiSdk.TradingWsError` (a `WebSocketException`) | Carries `Status`, `ErrorCode`, `ServerMessage`; never the signed params. A 403 refusal on this WebSocket stays a `TradingWsError` with `Status` 403 (it is not a `ForbiddenException`) |

`SubscribeWithAckAsync` details: `Status` is only `ok` or `error` (any other value, or an `error` ack, throws `TradingWsError` with `ErrorCode` `SUBSCRIBE_ERROR`); no ack in `timeoutMs`
(default `RequestTimeoutMs`) or a close while waiting throws `WebSocketException`. `Message` is built by the SDK, not the server text; topic names never appear. A partly refused subscribe still has `Status = "ok"`:
check `Partial` and `Rejected` (`RejectedCategory(Category, Count)`; categories `Invalid`, `Denied (scope)`, `Denied (account)`, `Rejected (subscription limit reached)`); `Unparsed = true` means part of the text was dropped,
so the result is incomplete. Calls run one after another; an ack that arrives after a timeout can be taken by the next subscribe on the same channel.

## Config options and errors added in 3.4.2

| Member | Description |
|--------|-------------|
| `Config.MaxGetRetries` | `int`, 0..10, default 3 (outside the range: `ValidationException` on assignment). REST GET is retried that many times on HTTP 502 / 503 / 504, connection errors (not TLS) and timeouts; `0` turns off all GET retry, timeouts included. Waits: 0.5 s doubling with jitter for 5xx and connection errors, `RetryDelayMs` doubling without jitter for timeouts; at most 5 s per wait and 15 s in total; `Retry-After` (seconds or a real HTTP-date) honoured up to 10 s. Never for POST / PUT / DELETE / PATCH, 4xx, 500, 429 or a cancelled call. `MaxRetries = 0` on its own still turns off the timeout retry |
| `Config.AcceptLanguage` | `string?`, default null (no header). One language tag (`vi`, `en`, `en-US`: ASCII letters, digits, `-`, at most 35 characters); sent as `Accept-Language` on REST only. Another value throws `ValidationException` on assignment (the message does not contain the value) |
| `Config.DownloadHosts` | `IReadOnlyList<string>`, default empty: extra hosts (`host` or `host:port`) that may receive an OHLC file download request besides the host of `ApiUrl`; see "OHLC file download" |
| `ForbiddenException` (an `AuthenticationException`) | HTTP 403 on REST and 403 on the stream WebSocket (handshake or refusal frame); 401 stays `AuthenticationException` |
| `ServerErrorCode` | Added `RefreshTokenWrongType` (401106), `RefreshTokenMissingJti` (401107), `RefreshTokenMissingKeyId` (401108), `RequestCancelled` (499), `TokenClientIdMismatch` (500100), `TokenScopesClaimMissing` (500101). Names follow the English `msg` of the server mapping; the number can mean something else on another API (Data.Api / Portal.Api map 401106-401108 to trading OTP errors and 500100 / 500101 to internal errors at the trading engine / order router), so branch on the number and the API. Four pairs of names share one value (400104, 401105, 401114, 401013) |
| `CloseInfo` | `Code` (`int`, 0 = none), `Reason` (at most 120 characters / 123 bytes, cleaned), `IsNormal` (1000 / 1001) |
| `PortfolioMessage.NotifyId` / `ConnectionId`, `FCOCancelResponse.Username` | New text properties (empty when missing). `FCOInfo.ClientID` and `FCOCancelResponse.Username` are left out of `ToString()`; do not log them |
| `StreamingType.FCOOrder` | Now `"fcoEvent"` (was `"fcoOrderEvent"`); `StreamingType.FromValue("fcoOrderEvent")` returns null |

Quantity twins: the `int` properties of the stream messages, positions, FCO and order book models still clamp at `int.MaxValue`; read the `<Name>Long` property for the exact value
(`OrderStatusMessage.QuantityLong`, `OrderMatchMessage.MatchQtyLong`, `PortfolioMessage.LongQtyLong`, `EquityPosition.QuantityLong`, `Order.QuantityLong`, `FCOOrder.OSQuantityLong`, `MaxBuySellResponse.MaxBuyQuantityLong`, ...). Missing or null reads 0; `SecuritiesInfo.ListedSharesLong` is `long?`.

## DEBUG log of REST calls

**WARNING: DEBUG logs contain business data such as order contents and balances even though secrets are masked; do not enable DEBUG in production, and treat DEBUG logs as sensitive.**

`Config.LogLevel = "DEBUG"` (any case; process-wide; standard error) prints, for every REST send, one request line and one response line. With any other level (default `INFO`) nothing extra is printed and no masking work is done.
Full guide, with the list of masked names and the known limits: AGENT.md section 2.4.

| Line | Format |
|------|--------|
| Request | `--> [tags]METHOD path query=... headers={...} body=... size=N [try=k]` (`path` without query; `query` and `body` are `-` when empty) |
| Response | `<-- [tags]METHOD path status=S ms=T size=N headers={...} body=... [try=k]` |
| Failure before a response | `<-- [tags]METHOD path error=<exception type name> ms=T [try=k]` |

Example (fake values; each line is one log line, after the prefix `yyyy-MM-dd HH:mm:ss DEBUG [ssi_sdk.transport.rest]: `):

```text
--> GET /api/v3/data/indexList query="indexCode=VN30&accountNo=***345" headers={"Accept":"application/json","Authorization":"Bearer [redacted]","User-Agent":"Mozilla/5.0, (Macintosh; Intel Mac OS X 10_15_7), AppleWebKit/537.36, (KHTML, like Gecko), Chrome/120.0.0.0, Safari/537.36","X-Api-Key":"[redacted]"} body=- size=0
<-- GET /api/v3/data/indexList status=200 ms=42 size=57 headers={"Content-Length":"57","Content-Type":"application/json; charset=utf-8","X-Request-ID":"req-77"} body={"code":200,"data":[{"symbol":"VN30F1M","price":1234.5}]}
```

- **OHLC download tags:** `[seg i/N]` = list step `i` of `N` (1m: pieces of at most 2 months; 15m and 1d: one step); `[file k/M]` = file `k` of the `M` files that this list step still has to download (files already done by an earlier step are not counted; `?` only when unknown); ` try=k` = attempt `k` for that file (from 2).
  The list step is printed in full, masked (`dataLink` is always `[redacted]`, any URL in the answer is replaced whole). The download step prints metadata only (`--> [seg 1/3][file 1/1] GET /api/v3/data/download`, then `<-- ... status=200 ms=830 size=5242880`): no query, headers, body, link or file name.
- **Masked:** header values except an allowlist (an unknown header shows its name and `[redacted]`; `Authorization` shows `Bearer [redacted]`); passwords, API key / secret, tokens, OTP / PIN, signatures, cookies, customer identifiers, `clientId`, `deviceId`, `username` (`[redacted]`); account numbers keep the last 3 characters (`***789`; a short value or an array prints `[redacted]`); URL query and user info; the authentication, refresh and request-OTP bodies (`[redacted: auth body]`); `code` only in request bodies under `/api/v3/trading` (orders and FCO). Business data is not masked.
- **Fail closed:** `[redacted: unable to log body]` (also `... headers]`, `... query]`) when masking fails, takes more than 250 ms, JSON nests deeper than 64 levels, or a JSON body is not well-formed. Each of body, query and headers is cut to 4096 UTF-8 bytes after masking (` [truncated N bytes]`); a body above 4 MiB prints `[body skipped: N bytes]`.
- **Known limits:** JSON nested as a string four or more times (three or more times in a query string); broken JSON embedded in text that does not start with `{` or `[`; account number in a URL path; bare token or account number in free text; full-width key names; keys such as `bankAccount` and `myaccount` (not masked); over-masking by part of the name (`tokenType`, `keyword`, `shipping`); malformed JSON bodies are not printed at all.
