# AGENT.md - Integration Guide for AI Coding Assistants: ssi-sdk-dotnet 3.4.2

This guide is for AI coding assistants and for people who write code against `SSIDeveloper.FastConnect.Sdk` 3.4.2 (namespace `SsiSdk`). It is meant to be complete enough that you never have to guess a name, a default or a behaviour. Every name in backticks exists in the SDK source (folder src/SsiSdk), except standard .NET and HTTP names (for example `Task`, `CancellationToken`, `JsonElement`, `TaskCanceledException`, `MissingMethodException`, `TreatWarningsAsErrors`), which are marked as standard where it matters.

Source of truth: the code in folder src/SsiSdk. If this guide and the code ever disagree, the code wins. Statements about the server come from the SDK code and its comments; nothing here was checked against the live server.

Contents:
1. Installation, version, runtime
2. Configuration
3. Authentication
4. Public API reference (every public method)
5. Models and fields
6. Enums, constants, error codes
7. Streaming and Trading WebSocket behaviour
8. Safety rules for generated integration code
9. Code examples
10. Upgrading from 3.3.2, and known limitations

---

## 1. Installation, version, runtime

```bash
dotnet add package SSIDeveloper.FastConnect.Sdk --version 3.4.2
```

| Item | Value |
|------|-------|
| Package id | `SSIDeveloper.FastConnect.Sdk` |
| Assembly / root namespace | `SsiSdk` (models in `SsiSdk.Models`, services in `SsiSdk.Services`) |
| Version | 3.4.2 (`SdkVersion.Value` = `"3.4.2"`) |
| TargetFramework | `net8.0` (.NET 8 or later), `Nullable` enabled |
| External dependencies | none (only the .NET base library) |
| Async model | every I/O method is `async` and returns `Task`/`Task<T>`/`IAsyncEnumerable<T>`; nearly all take an optional `CancellationToken ct` |
| Durations | always `int` milliseconds with an `Ms` suffix (`TimeoutMs`, `RetryDelayMs`, `RetryAfterMs`, `timeoutMs`, `intervalMs`, `RequestTimeoutMs` ...); there is no `TimeSpan` in the public API |
| Money and prices | `decimal` everywhere (never `double`) |

Build the SDK itself:

```bash
dotnet build src/SsiSdk/SsiSdk.csproj
```

---

## 2. Configuration

### 2.1 `Config` (namespace `SsiSdk`)

`new Config()` or `new Config(clientId)`. All properties are settable. The REST client reads the config when `AuthClient` is created (header values such as `AcceptLanguage`, `UserAgent`, `Proxy`, `TimeoutMs`, `LogLevel` are fixed at that moment).

| Property | Type | Default | Valid values and behaviour |
|----------|------|---------|----------------------------|
| `ClientId` | `string` | `""` | Your FastConnect client id. Sent as `clientId` on balance and position queries (REST and Trading WS). |
| `ApiKey` | `string` | `""` | Required for every token call; missing throws `AuthenticationException`. |
| `ApiSecret` | `string` | `""` | Required with `ApiKey`. Secret: read from a vault or environment. |
| `PrivateKey` | `string` | `""` | Base64 text of an XML RSA private key (elements `Modulus`, `Exponent`, `D`). Needed only for calls that change state (orders, FCO). Missing: REST throws `ValidationException` ("private_key is required ..."), Trading WS throws `WebSocketException`. Not a valid key: `ValidationException`. Secret. |
| `ApiUrl` | `string` | `https://api.ssi.com.vn` (`Constants.DefaultApiUrl`) | REST base URL. Blank resets to the default; value is trimmed. |
| `StreamingUrl` | `string` | `wss://stream.ssi.com.vn/ws/v3` (`Constants.DefaultStreamingUrl`) | Market data stream URL. Must be `wss://`, otherwise `ConnectAsync` throws `WebSocketException`. Blank resets to default. |
| `TradingApiDomain` | `string` | `Constants.DefaultApiUrl` | Host or URL for trading and account REST paths (`/api/v3/trading`, `/api/v3/account`). Left at default, they go to `ApiUrl`. |
| `TradingApiUrl` | `string` (read-only) | derived | Resolved `scheme://host[:port]` of `TradingApiDomain` (adds `https://` to a bare host). Not http(s) or no host: `ValidationException` when read. |
| `TradingWsDomain` | `string` | `wss://api.ssi.com.vn/ws/v3/trading` (`Constants.DefaultTradingWsUrl`) | Host or URL of the trading WebSocket. |
| `TradingWsUrl` | `string` (read-only) | derived | Resolved URL: adds `wss://` to a bare host and `/ws/v3/trading` (`Constants.DefaultTradingWsPath`) when there is no path. Must end up `wss://`, else `TradingWsClient` throws `WebSocketException`. |
| `TimeoutMs` | `int` | `60000` (`Constants.DefaultTimeoutMs`) | HTTP request timeout and WebSocket connect timeout. Also the default `TradingWsOptions.RequestTimeoutMs` when you open the trading socket with `TradingWs.ConnectAsync`. |
| `MaxRetries` | `int` | `5` (`Constants.DefaultMaxRetries`) | Timeout replays of a request marked replayable (a GET never goes above `MaxGetRetries` in total); `0` turns timeout replay off. The stream also uses it as the number of attempts of the FIRST connect before `ConnectAsync` fails (at least 1). |
| `MaxGetRetries` | `int` | `3` | `0..10`; outside throws `ValidationException("MaxGetRetries must be between 0 and 10")` when assigned. See 2.2. `0` turns off every GET retry, timeouts included. |
| `RetryDelayMs` | `int` | `2000` (`Constants.DefaultRetryDelayMs`) | Base delay: GET timeout retry waits `RetryDelayMs * 2^(n-1)` capped at 5 s; stream reconnect backoff base (capped at 60 s). |
| `RateLimitPerSecond` | `int` | `10` (`Constants.DefaultRateLimitPerSecond`) | Client-side REST limiter. Lowered to the server's `X-RateLimit-Limit` when sent; `X-RateLimit-Remaining: 0` pauses 1 s. |
| `LogLevel` | `string` | `"INFO"` | `DEBUG`, `INFO`, `WARN`/`WARNING`, `ERROR` (any case); anything else is `INFO`. Process-wide; the SDK writes to standard error. `DEBUG` also prints masked REST request and response lines: read 2.4 first (never in production). |
| `Proxy` | `string?` | `null` | Proxy URL used for REST and both WebSockets. |
| `UserAgent` | `string?` | `null` | `User-Agent` for REST and the trading WebSocket; null/blank uses `Constants.DefaultUserAgent`. Order and FCO payloads carry a `userAgent` field: this value, or `SSI .NET SDK/{SdkVersion.Value}` when null. |
| `AcceptLanguage` | `string?` | `null` | Opt-in `Accept-Language` header on REST only. One tag of ASCII letters, digits and `-`, at most 35 characters (`vi`, `en`, `en-US`). `""` means null. Anything else throws `ValidationException` when assigned (the message never echoes the value). The server answers in `vi` or otherwise English; 403 (missing scope) and 429 messages are always English. |
| `DownloadHosts` | `IReadOnlyList<string>` | empty | Extra hosts (`host` or `host:port`, port 443 when left out, ASCII, no scheme/path/user info/spaces, at most 16) that may receive an OHLC file download request and the access token, besides the host and port of `ApiUrl`. An IP literal is accepted only when listed. Set it only when the server's download links use another host. Bad value: `ValidationException` on assignment (the message does not repeat it). Null is empty. |
| `AutoReconnect` | `bool` | `true` | Stream client reconnects after the server closes or drops the socket. Does not apply to `TradingWsClient` (it never reconnects). |
| `OtpPollIntervalMs` | `int` | `5000` (`Constants.DefaultOtpPollIntervalMs`) | Wait between Smart OTP polls in `EnsureAuthenticatedAsync(transactionId: ...)`. |
| `OtpPollMaxWaitMs` | `int` | `60000` (`Constants.DefaultOtpPollMaxWaitMs`) | Total Smart OTP polling budget (attempts = ceil(max / interval), at least 1). |
| `MaxBatchOrders` | `int` | `20` (`Constants.MaxBatchOrders`) | Max orders per batch call (REST and Trading WS). Values below 1 reset to 20. The server code default is 50 and the production limit is not confirmed. |

`Config.ToString()` masks `ApiKey` and prints `ApiSecret` and `PrivateKey` as `***`. Since 3.3.0 `Config` has no device id setting: every order payload carries a device id read from the operating system.

### 2.2 REST retry and rate limits

- GET is retried up to `MaxGetRetries` times (default 3, so at most 4 calls) on HTTP 502, 503, 504, on network connection errors (not TLS or certificate errors) and on timeouts. Wait: from 0.5 s, doubling, with up to 25% jitter, at most 5 s per wait and 15 s in total per request. A valid `Retry-After` on 502/503/504 is honoured up to 10 s. Each retry logs `GET retry n/N after ...` at warn level.
- Never retried: POST, PUT, DELETE (orders, cancels, FCO, authentication), any 4xx, HTTP 500, and a call you cancelled.
- HTTP 429: a GET waits (server `Retry-After`, else 1 s doubling) up to 3 times (`Constants.RateLimitMaxRetries`) while each wait is at most 30 s (`Constants.RateLimitMaxWaitMs`), then throws `RateLimitException`. A POST/PUT/DELETE that gets 429 throws `RateLimitException` at once.
- `AuthClient.RateLimit` (`RateLimitInfo(Limit, Remaining)`) holds the numbers of the last response.

### 2.3 `TradingWsOptions` (trading WebSocket only)

| Property | Type | Default | Valid values and behaviour |
|----------|------|---------|----------------------------|
| `RequestTimeoutMs` | `int?` | `null` | Wait for the FIRST response frame of a command. `TradingWs.ConnectAsync` fills null with `Config.TimeoutMs` (or 10000 when that is not above 0); a `TradingWsClient` you construct yourself uses 10000 for null. Timeout throws `WebSocketException` ("timed out waiting for a response (not retried)"). |
| `SignatureEncoding` | `string` | `"auto"` | `"auto"` (signs in hex), `"hex"`, `"base64"`. Anything else throws `ValidationException` in the constructor. Base64 is used only when you set it explicitly. No mode ever resends a command. |
| `HandshakeGraceMs` | `int` | `500` | After the upgrade, how long `ConnectAsync` waits for a refusal frame. |
| `RespectRateLimit` | `bool` | `true` | When the server reports `remaining == 0`, hold the next command until the quota resets. |
| `MaxRateLimitWaitMs` | `int` | `2000` | Upper bound of that hold. |
| `StreamBufferSize` | `int` | `256` | Frames a `TradingWsResponseStream` queues, `1..65536`; outside throws `ValidationException`. |
| `PingIntervalMs` | `int?` | `30000` | Keep-alive `PING_PONG` interval; null or 0 turns it off. |
| `UserAgent` | `string?` | `null` | Null takes `Config.UserAgent` (through `TradingWs.ConnectAsync`), then `Constants.DefaultUserAgent`. |

---

### 2.4 DEBUG log of REST calls

**WARNING: DEBUG logs contain business data such as order contents and balances even though secrets are masked; do not enable DEBUG in production, and treat DEBUG logs as sensitive.**

- **Enable:** `Config.LogLevel = "DEBUG"` (any case; process-wide; written to standard error). With any other level nothing extra is printed and no masking work is done.
- **Format:** every REST send prints one request line and one response line, after the usual prefix `yyyy-MM-dd HH:mm:ss DEBUG [ssi_sdk.transport.rest]: `.
  - Request: `--> METHOD path query=... headers={...} body=... size=N`. `path` has no query string; `query` is `-` when there is none, `body` is `-` when empty; `size` is the UTF-8 byte count of the body.
  - Response: `<-- METHOD path status=S ms=T size=N headers={...} body=...` (`size` and `body` come from the text the SDK already read). A send that fails before any response prints `<-- METHOD path error=<exception type name> ms=T`.
  - Every retry of the same call prints a new pair, with ` try=k` at the end of both lines from the second send on. The request / trace id of the server shows only when it comes in an allowed header (`X-Request-Id`, `X-Correlation-Id`, `X-Trace-Id`, `Request-Id`, `Traceparent`).
  - Headers are one JSON object on one line, sorted by name.

Example (fake values; line breaks added for reading, each line is one log line):

```text
2026-12-09 10:15:30 DEBUG [ssi_sdk.transport.rest]: --> GET /api/v3/data/indexList query="indexCode=VN30&accountNo=***345" headers={"Accept":"application/json","Authorization":"Bearer [redacted]","User-Agent":"Mozilla/5.0, (Macintosh; Intel Mac OS X 10_15_7), AppleWebKit/537.36, (KHTML, like Gecko), Chrome/120.0.0.0, Safari/537.36","X-Api-Key":"[redacted]"} body=- size=0
2026-12-09 10:15:30 DEBUG [ssi_sdk.transport.rest]: <-- GET /api/v3/data/indexList status=200 ms=42 size=57 headers={"Content-Length":"57","Content-Type":"application/json; charset=utf-8","X-Request-ID":"req-77"} body={"code":200,"data":[{"symbol":"VN30F1M","price":1234.5}]}
```

- **OHLC file download (many requests).** Each request is printed, with tags in front of the method: `[seg i/N]` = list step `i` of `N` (a 1m range is asked for in pieces of at most 2 months; 15m and 1d have one step), `[file k/M]` = file `k` of the `M` files that this list step still has to download (a file already downloaded by an earlier step is not counted; `?` only when `M` is unknown), and ` try=k` = attempt `k` for that file (shown from 2).
  - The list step (`GET data/file`) is printed in full, masked. `dataLink` is always `[redacted]`, and any URL in that answer is replaced whole, not only its query.
  - The download step (`GET data/download`) prints metadata only: no query, headers, body, link or file name. `size` is the bytes written for a success, otherwise the announced length (0 when unknown).

```text
2026-12-09 10:20:01 DEBUG [ssi_sdk.transport.rest]: --> [seg 1/3] GET /api/v3/data/file query="symbol=ABC&timeFrame=1m&fromDate=2026%2F01%2F01&toDate=2026%2F03%2F01" headers={"Accept":"application/json","Authorization":"Bearer [redacted]","User-Agent":"Mozilla/5.0, (Macintosh; Intel Mac OS X 10_15_7), AppleWebKit/537.36, (KHTML, like Gecko), Chrome/120.0.0.0, Safari/537.36"} body=- size=0
2026-12-09 10:20:02 DEBUG [ssi_sdk.transport.rest]: <-- [seg 1/3] GET /api/v3/data/file status=200 ms=120 size=168 headers={"Content-Length":"168","Content-Type":"application/json; charset=utf-8"} body={"code":200,"files":[{"date":"2026/01/05","dataLink":"[redacted]"}]}
2026-12-09 10:20:02 DEBUG [ssi_sdk.transport.rest]: --> [seg 1/3][file 1/1] GET /api/v3/data/download
2026-12-09 10:20:03 DEBUG [ssi_sdk.transport.rest]: <-- [seg 1/3][file 1/1] GET /api/v3/data/download status=200 ms=830 size=5242880
```

- **What is masked** (before anything reaches the logger):
  - Headers: only these show a value: `Content-Type`, `Content-Length`, `Content-Encoding`, `Accept`, `Accept-Language`, `Accept-Encoding`, `User-Agent`, `Retry-After`, `Date`, `X-RateLimit-Limit`, `X-RateLimit-Remaining`, `X-RateLimit-Reset`, `X-Request-Id`, `X-Correlation-Id`, `X-Trace-Id`, `Request-Id`, `Traceparent`. Any other header shows its name and `[redacted]`. `Authorization` shows `Bearer [redacted]`.
  - Values of keys whose name (case and `_` / `-` ignored) contains `password`, `passwd`, `pwd`, `secret`, `token`, `key`, `signature`, `otp`, `pin`, `session`, `authorization`, `cookie`, `datalink`, `bearer`, `transactionid`, `username`, `clientid`, `deviceid`, `idnumber`, `identity`, `idcard`, `passport`, `cccd` or `cmnd` become `[redacted]`. This covers passwords, API key and secret, tokens, OTP / PIN, signatures, cookies, customer identifiers, `clientId`, `deviceId` and `username`.
  - Account numbers (keys containing `accountno`, `accountnumber`, `accountid`, `acctno`, `custody`, or named exactly `account` / `accounts`) keep the last 3 characters: `***789`. This applies only to a value of letters and digits longer than 3 characters; any other value (a short value, an array) prints `[redacted]`.
  - In any text: `Bearer <token>` becomes `Bearer [redacted]`, a JWT-like string becomes `[redacted]`, and a URL keeps scheme, host and path but its query, fragment and user info become `[redacted]`. Escaped forms (`\u0074oken`, `%2520`, a name written with escapes, JSON inside a JSON string up to a few levels) are decoded and masked too.
  - Body of the authentication, refresh and request-OTP calls (both directions): `[redacted: auth body]`.
  - `code` is masked only in request bodies under `/api/v3/trading` (orders and FCO).
  - Business data (symbols, prices, quantities, balances, order contents) is **not** masked.
- **Fail closed and limits:** if masking fails, the field prints a fixed text instead of the raw value: `[redacted: unable to log body]` (also `[redacted: unable to log headers]` and `[redacted: unable to log query]`). This happens when masking throws, when one line spends more than 250 ms on masking, when JSON nests deeper than 64 levels, and when a body that is JSON (by media type, or starting with `{` / `[`) is not well-formed JSON (nothing of a broken JSON body is printed). After masking, each of body, query and headers is cut to 4096 UTF-8 bytes and ends with ` [truncated N bytes]`. A body above 4 MiB is skipped (`[body skipped: N bytes]`); a non-text body prints `[binary N bytes]`. A failure while logging never reaches your call.
- **Known limits (masking is best effort):**
  - JSON nested as a string four or more times is not fully masked (three or more times in a query string): a secret can still show.
  - Broken JSON embedded in text that does not start with `{` or `[` (for example a `text/plain` error such as `Error: {"token"::"x"}`) can still show a value.
  - An account number inside a URL path, and a bare token or account number in free text (no key name), are not masked.
  - Full-width key names (for example `ｔｏｋｅｎ`) are not recognised.
  - A key is masked only when its name contains one of the words listed above: `bankAccount` and `myaccount` are not masked.
  - Masking by part of the name hides more than needed: `tokenType`, `keyword`, `shipping`, `tradingSession` print `[redacted]`.
  - Fail closed removes the body of malformed JSON from the log, so that diagnosis is lost.

---

## 3. Authentication

### 3.1 Flow

1. `var auth = new AuthClient(config);`
2. Get a token:
   - Market data only: `await auth.AuthenticateAsync();` (no OTP).
   - Trading, portfolio, streaming of trading events: an OTP is required.
     - OTP code: `await auth.AuthenticateAsync(otp: code);` When the OTP has to be requested first, call `await auth.RequestOtpTypedAsync();` (returns `Message` and, for Smart OTP, `TransactionId`).
     - Smart OTP (push approval): `var r = await auth.RequestOtpTypedAsync();` gives `r.TransactionId`; then `await auth.EnsureAuthenticatedAsync(transactionId: r.TransactionId);` polls until the user approves (interval `OtpPollIntervalMs`, budget `OtpPollMaxWaitMs`).
3. Before each batch of REST work, call `await auth.EnsureAuthenticatedAsync(ct: ct);` It returns the current token, or refreshes it, or fails. **The REST client does not refresh on its own**: a 401 from a REST call is thrown to you.
4. Restore a stored token with `auth.SetToken(token)` (only if your storage is protected; tokens are secrets).

### 3.2 Rules the code enforces

- `AuthenticateAsync(otp, transactionId)` makes exactly one call to `/api/v3/auth/token` (never retried). Pass at most one of `otp` / `transactionId`; both throws `AuthenticationException`. Missing `ApiKey`/`ApiSecret` throws `AuthenticationException`.
- A Smart OTP that is not approved yet throws `SmartOtpPendingException` (code `401114`, status 202). Rejected, not found or foreign transaction (`401113`, `401115`, `401116`) throws `SmartOtpRejectedException` (terminal).
- `EnsureAuthenticatedAsync` order: valid token, then refresh (when the refresh token is usable), then `otp`, then Smart OTP polling with `transactionId`. With a token that cannot be refreshed and no OTP it throws `ReauthenticationRequiredException`; with no token and no OTP it throws `AuthenticationException`. After the polling budget it throws `SmartOtpPendingException`.
- A token counts as expired 30 s before `ExpiresAt` (`Constants.TokenExpirySkewMs`). A refresh token is usable until 30 s before `RefreshTokenExpiresAt` (0 = unknown = usable).
- `RefreshAsync` forces one refresh call (never retried). Concurrent refreshes are merged (one call). Refresh codes `401101`-`401104` and `401106`-`401108` (`Constants.RefreshReauthCodes`) clear the token and throw `ReauthenticationRequiredException`: a new OTP is needed.
- The stream client asks the auth client for a token on every connect and reconnect. After a 401/403 at the handshake or in a refusal frame it forces **one** refresh and tries again; a second 401/403 stops the stream (`ConnectionState.Failed`, `LastError` set, `ConnectAsync` throws when it is the first connect).

### 3.3 401 vs 403

| Case | Exception |
|------|-----------|
| REST 401 (token missing, expired, rejected) | `AuthenticationException` (`StatusCode` 401) |
| REST 403 (valid token, no permission or scope, for example `403100`) | `ForbiddenException`, a subclass of `AuthenticationException` |
| Stream WebSocket 403 (handshake or `{"code":403}` frame, after the one refresh) | `ForbiddenException` |
| Trading WebSocket 401/403 refusal | `TradingWsError` with `Status` 401/403 (not `ForbiddenException`) |

Catch `ForbiddenException` before `AuthenticationException` when you need to tell them apart. Retrying a 403 does not help: the API key needs the permission.

---

## 4. Public API reference

Conventions for every table below:
- `ct` is an optional `CancellationToken ct = default` unless shown. Cancelling throws `OperationCanceledException` (standard .NET).
- Validation runs before any request and throws `ValidationException` (nothing is sent).
- Any REST call can also throw: `AuthenticationException` (401), `ForbiddenException` (403), `RateLimitException` (429), `DuplicateRequestException` (409, a reused id), `ApiException` (other HTTP errors, a body whose `code` is an error, or an unexpected body shape), and standard .NET `TaskCanceledException` (timeout after the retries) or `HttpRequestException` (connection failure after the retries; for POST/PUT/DELETE at the first failure).
- Dates: `yyyy/MM/dd` (date only) or `yyyy/MM/dd HH:mm:ss` (date and time) as stated per method. The SDK parses them with the invariant culture.

### 4.1 Clients

**`AuthClient(Config config)`** - `IDisposable`; entry point.

| Member | Signature | Notes |
|--------|-----------|-------|
| `AuthenticateAsync` | `Task<Token> AuthenticateAsync(string? otp = null, string? transactionId = null, CancellationToken ct = default)` | See 3.2. |
| `RefreshAsync` | `Task<Token> RefreshAsync(CancellationToken ct = default)` | No refresh token: `AuthenticationException`; expired: `ReauthenticationRequiredException`. |
| `EnsureAuthenticatedAsync` | `Task<string> EnsureAuthenticatedAsync(string? otp = null, string? transactionId = null, int? pollIntervalMs = null, int? pollMaxRetries = null, CancellationToken ct = default)` | Returns the access token. `pollMaxRetries` overrides the attempt count. |
| `RequestOtpAsync` | `Task<JsonElement> RequestOtpAsync(CancellationToken ct = default)` | Raw response (standard `JsonElement`). |
| `RequestOtpTypedAsync` | `Task<OtpResponse> RequestOtpTypedAsync(CancellationToken ct = default)` | `Message`, `TransactionId` (Smart OTP). |
| `SetToken` | `void SetToken(Token token)` | Use a token obtained elsewhere. |
| `AccessToken` | `string` | Current access token or `""`. Secret. |
| `RateLimit` | `RateLimitInfo` | Last REST rate-limit headers. |
| `TokenManager` | `TokenManager` | Lower-level token state (below). |
| `Dispose` | `void Dispose()` | Disposes the HTTP client. |

**`TokenManager`** (from `auth.TokenManager`; not constructible): `Token? Token`, `string AccessToken`, `bool IsTokenExpired`, `bool HasRefreshToken`, `bool CanRefresh`, `bool IsRefreshTokenExpired`, and the same `AuthenticateAsync`, `RefreshAsync`, `EnsureAuthenticatedAsync`, `RequestOtpAsync`, `RequestOtpTypedAsync`, `SetToken` as `AuthClient`.

**`DataClient(AuthClient auth)`** - property `MarketData` (`MarketDataService`).

**`TradingClient(AuthClient auth)`** - properties `Trading` (`TradingService`), `Account` (`AccountService`), `Portfolio` (`PortfolioService`).

**`StreamClient(AuthClient auth)`** - `IDisposable`; real-time market data and trading events.

| Member | Signature | Notes |
|--------|-----------|-------|
| `Streaming` | `StreamingService` | Subscriptions and callbacks (4.6). |
| `ConnectAsync` | `Task ConnectAsync(CancellationToken ct = default)` | Starts the supervised socket; returns when the first connection is up. Second call while running does nothing. Throws `WebSocketException` (not `wss://`, or all first attempts failed), `AuthenticationException` / `ForbiddenException` / `ReauthenticationRequiredException` (token problems). |
| `DisconnectAsync` / `Disconnect` | `Task DisconnectAsync()` / `void Disconnect()` | Stops the ping loop and the supervisor, closes the socket, forgets subscriptions. |
| `IsConnected` | `bool` | |
| `LastError` | `Exception?` | The error that stopped the stream for good; null while healthy. |
| `ReconnectCount` | `int` | Re-opens after the first connect. |
| `OnConnection` | `Action<ConnectionEvent>?` | States `connected`, `reconnected`, `disconnected`, `failed` (`ConnectionState`). |
| `OnClose` | `Action<CloseInfo>?` | See 7.1. |
| `LastCloseInfo` | `CloseInfo?` | Last close sent by the server; null before any and after a new `ConnectAsync`. |
| `WaitAsync` | `Task WaitAsync(int? timeoutMs = null)` | Blocks until the stream stops (or the timeout); never throws for the stream's own failure (read `LastError`). |
| `Dispose` | `void Dispose()` | Same as `Disconnect`. |

### 4.2 Market data: `MarketDataService` (`data.MarketData`)

Market data needs a token (OTP not required). Boards on REST: `HOSE`, `HNX`, `UPCOM` (any case); `DERIVATIVES` is valid on the stream and master data only, and REST methods taking a board throw `ValidationException` for it. All list methods return an empty list for "no data"; a body with an error `code` (not 200/204) throws `ApiException` (fail closed).

| Method | Signature | Returns / notes |
|--------|-----------|-----------------|
| `GetOhlc1MinuteAsync`, `GetOhlc3MinuteAsync`, `GetOhlc5MinuteAsync`, `GetOhlc15MinuteAsync`, `GetOhlc1HourAsync` | `(string symbol, CancellationToken ct = default)` | `Task<List<OhlcData>>`: today's candles (00:00:00 to 23:59:59 today), page 1, size 1000. |
| `GetOhlc1MinuteHistoricalAsync`, `GetOhlc3MinuteHistoricalAsync`, `GetOhlc5MinuteHistoricalAsync`, `GetOhlc15MinuteHistoricalAsync`, `GetOhlc1HourHistoricalAsync`, `GetOhlc1DayHistoricalAsync` | `(string symbol, string fromDate, string toDate, int page = 1, int size = 1000, CancellationToken ct = default)` | `Task<List<OhlcData>>`: one page. Dates `yyyy/MM/dd` or `yyyy/MM/dd HH:mm:ss` (a date-only `from` becomes `00:00:00`, `to` becomes `23:59:59`). `from <= to`. `page`, `size` > 0. Symbol: letters and digits only. For intraday timeframes, when the range contains today and `to` is in the future, `to` is cut to today 23:59:59. Order: newest first. |
| `IterOhlcAsync` | `IAsyncEnumerable<OhlcData> IterOhlcAsync(string symbol, string timeframe, string? fromDate = null, string? toDate = null, int size = 1000, CancellationToken ct = default)` | Every page until a short page. `timeframe` must be in `Timeframe.Allowed` (`1m`, `3m`, `5m`, `15m`, `1h`, `1d`). Null dates = today. |
| `GetOhlcAllAsync` | `Task<List<OhlcData>> GetOhlcAllAsync(string symbol, string timeframe, string? fromDate = null, string? toDate = null, int size = 1000, bool ascending = false, CancellationToken ct = default)` | All pages in one list; `ascending: true` gives oldest first. |
| `GetOhlc1WeekHistoricalAsync`, `GetOhlc1MonthHistoricalAsync` | same as historical | `[Obsolete]`; always throw `ValidationException` (server error 400210). Request `1d` and aggregate yourself. |
| `DownloadOhlcByDateAsync` | `(string symbol, string timeframe, string date, string destDir, bool overwrite = false, CancellationToken ct = default, OhlcDownloadOptions? options = null)` | `Task<List<OhlcFile>>`: the 1m or 15m Parquet file(s) that hold `date`. See "OHLC file download" below. |
| `DownloadOhlcByRangeAsync` | `(string symbol, string timeframe, string fromDate, string toDate, string destDir, bool overwrite = false, CancellationToken ct = default, OhlcDownloadOptions? options = null)` | `Task<List<OhlcFile>>`: files that cover the range (inclusive). |
| `DownloadOhlcByYearAsync` | `(string symbol, string timeframe, int year, string destDir, bool overwrite = false, CancellationToken ct = default, OhlcDownloadOptions? options = null)` | `Task<List<OhlcFile>>`: files of a calendar year (the current year ends today, Vietnam time). |
| `DownloadOhlcDailyHistoryAsync` | `(string symbol, string destDir, bool overwrite = false, CancellationToken ct = default, OhlcDownloadOptions? options = null)` | `Task<List<OhlcFile>>`: the single 1d file (whole history). The only way to get 1d. |
| `GetIndexesAsync` | `Task<List<MarketIndexes>> GetIndexesAsync(CancellationToken ct = default)` | All indexes. |
| `GetIndexesByBoardAsync` | `(string board, CancellationToken ct = default)` | `Task<List<MarketIndexes>>`. |
| `GetIndexSummaryAsync` | `(string index, CancellationToken ct = default)` | `Task<MarketIndexSummary?>`: first row or null. |
| `GetIndexSummaryHistoricalAsync` | `(string index, string tradingDate, CancellationToken ct = default)` | `tradingDate` must be a real date `yyyy/MM/dd`. |
| `GetBoardSummaryAsync` | `(string board, CancellationToken ct = default)` | `Task<MarketIndexSummary?>`. |
| `GetBoardSummaryHistoricalAsync` | `(string board, string tradingDate, CancellationToken ct = default)` | `tradingDate` `yyyy/MM/dd`. |
| `GetSecuritiesInfoAsync` | `(string symbol, CancellationToken ct = default)` | `Task<SecuritiesInfo?>`: first row or null. |
| `GetSecuritiesInfoByIndexAsync` | `(string index, CancellationToken ct = default)` | `Task<List<SecuritiesInfo>>`. |
| `GetSecuritiesInfoByBoardAsync` | `(string board, CancellationToken ct = default)` | `Task<List<SecuritiesInfo>>`. |
| `GetSecuritiesSummaryAsync` | `(string symbol, CancellationToken ct = default)` | `Task<List<SecuritiesSummary>>`: today, all pages. |
| `GetSecuritiesSummaryHistoricalAsync` | `(string symbol, string fromDate, string toDate, CancellationToken ct = default)` | Dates `yyyy/MM/dd` only, `from <= to`; all pages. |
| `GetSecuritiesSummaryByIndexAsync` | `(string index, CancellationToken ct = default)` | Today, all pages. |
| `GetSecuritiesSummaryByIndexHistoricalAsync` | `(string index, string fromDate, string toDate, CancellationToken ct = default)` | Dates `yyyy/MM/dd` only. |
| `GetMasterDataAsync` | `Task<List<MasterData>> GetMasterDataAsync(CancellationToken ct = default)` | Today's ceiling, floor, reference price; all pages. |
| `GetMasterDataHistoricalAsync` | `(string fromDate, string toDate, CancellationToken ct = default)` | Dates `yyyy/MM/dd` only; all pages. |
| `GetCorporateActionsAsync` | `Task<List<CorporateAction>> GetCorporateActionsAsync(string? symbol = null, string language = "vn", CancellationToken ct = default)` | Today; all pages. `language` is `vn` or `en` (any case). `symbol` letters/digits, at most 20 characters. |
| `GetCorporateActionsHistoricalAsync` | `(string fromDate, string toDate, string? symbol = null, string language = "vn", CancellationToken ct = default)` | Dates `yyyy/MM/dd`, `from <= to`, span at most 5 days (`Constants.CorporateActionsMaxDays`); all pages. |

**OHLC file download (the four `DownloadOhlc...` methods).** The SDK asks the server for download links (`GET data/file`) and downloads the Parquet files itself, one after another, into `destDir`.
- `timeframe` is a `string`: `Timeframe.Minute1` or `Timeframe.Minute15` for the three date methods (`"1d"` there is a `ValidationException`); 1d only through `DownloadOhlcDailyHistoryAsync`.
- Files come whole: a 1m file is one week, a 15m file one month, the 1d file the full history. A file can hold days outside your range; the caller filters. `OhlcFile.PeriodStart` / `PeriodEnd` are the days the file covers (null for 1d). No data gives an empty list.
- Refused with `ValidationException` before any request: bad `symbol` (1-12 ASCII letters/digits), a date that is not a real `YYYY/MM/DD`, `fromDate > toDate`, a `date` / `toDate` after today (Vietnam time, UTC+7) or a `year` after the current year, an empty or whitespace `destDir`, a non-positive option, and a 1m range that needs more than `MaxRequests` (default 60, 2-month pieces, about 10 years). The current year ends today.
- `overwrite = false` (default) keeps an existing file and reports `AlreadyExisted = true`; that also keeps an old copy of the current week or month. Use `overwrite: true` to refresh (all files of the call are downloaded again).
- An error stops the call at once; no partial list is returned. Finished files stay, so running again with `overwrite: false` continues. A killed process can leave a `.<name>.<random>.part` file in `destDir`. Cancel with `CancellationToken`. On Unix files are created with mode 0600.
- Limits per call: `OhlcDownloadOptions` (`MaxFileBytes` 2 GiB, `MaxRequests` 60, `FileDeadline` 30 minutes per file; running out of time is a final `ApiException`). Extra download hosts: `Config.DownloadHosts` (empty by default: only the host of `ApiUrl`).
- Errors: `ValidationException` for bad input or an unusable destination; `ApiException` for most other failures that end the call (TLS error and deadline are not retried); a 401, 403 or 429 from the download host without the codes below is `AuthenticationException`, `ForbiddenException` or `RateLimitException` with no retry (none of these three is an `ApiException`, so catch them separately); server `403214` gets one fresh link then `ForbiddenException`; `429212` waits `Retry-After` and gives `RateLimitException` when it cannot; `503207` and broken transfers retry with a new link, at most 3 tries per file; `404214` is an `ApiException` with no retry.
- Errors of the list step (`GET data/file`) are rebuilt from a reduced copy so that no link or token reaches the exception: `ApiException.ResponseBody` keeps only `code` and `msg` / `message` (a text value or a number; any other type is dropped, and so is the rest of the answer, where the file entries and links are). In `msg` / `message` (cut to 4096 characters first) every URL (any scheme, also percent-encoded), the download path, `token=...` and `Bearer ...` are masked (`***`, `token=***`, `Bearer ***`). A non-JSON error text is cut and masked the same way, and every response header value in `Headers` is masked too (never `Authorization` or `set-cookie`). If masking a text fails, that text becomes `[redacted]`; if the reduction of the answer itself fails, or the answer is not a JSON object, `ResponseBody` is null (fail closed). A successful list answer is not changed.
- The link holds a token: the SDK never prints or logs it, sends the access token only to `ApiUrl`'s host or a `DownloadHosts` entry, and never follows redirects. The SDK does not read Parquet; use a library such as Parquet.Net and see the schema supplied by the data provider for column names.
- Not verified against a live server.

### 4.3 Account and portfolio

**`AccountService`** (`trading.Account`)

| Method | Signature | Returns / notes |
|--------|-----------|-----------------|
| `GetAccountInfoAsync` | `Task<List<Account>> GetAccountInfoAsync(CancellationToken ct = default)` | Sub-accounts of the client. Empty list for no content. |

**`PortfolioService`** (`trading.Portfolio`). `accountNo` is required (blank throws `ValidationException`). The new 3.4.2 parameters come **after** `ct`; pass them by name.

| Method | Signature | Returns / notes |
|--------|-----------|-----------------|
| `GetEquityBalanceAsync` | `(string accountNo, CancellationToken ct = default)` | `Task<EquityAccountBalance?>`: null when the response has no equity part. |
| `GetDerivativeBalanceAsync` | `(string accountNo, CancellationToken ct = default)` | `Task<DerivativeAccountBalance?>`. |
| `GetEquityPositionsAsync` | `(string accountNo, CancellationToken ct = default, bool querySummary = true)` | `Task<List<EquityPosition>?>`: null when none. `querySummary` is sent as given. |
| `GetDerivativePositionsAsync` | `(string accountNo, CancellationToken ct = default, bool querySummary = true)` | `Task<AllDerivativePosition?>`: open and closed; null when none. |
| `GetOpenDerivativePositionsAsync` | `(string accountNo, CancellationToken ct = default, bool querySummary = true)` | `Task<List<DerivativePosition>>` (empty when none). |
| `GetClosedDerivativePositionsAsync` | `(string accountNo, CancellationToken ct = default, bool querySummary = true)` | `Task<List<DerivativePosition>>`. |
| `GetTodayOrdersAsync` | `(string accountNo, CancellationToken ct = default, string? symbol = null, string? orderStatus = null)` | `Task<List<Order>>`: today's order book (page 1, size 1000). `symbol`/`orderStatus` are sent only when not blank. |
| `GetHistoricalOrdersAsync` | `(string accountNo, string fromDate, string toDate, CancellationToken ct = default, string? symbol = null, string? orderStatus = null)` | Both dates required (blank throws `ValidationException`); their format is checked by the server, not locally. |
| `GetEquityPpmmrAsync` | `(string accountNo, CancellationToken ct = default)` | `Task<EquityPPMMR?>`. |
| `GetDerivativePpmmrAsync` | `(string accountNo, CancellationToken ct = default)` | `Task<DerivativePPMMR?>`. |

### 4.4 Orders over REST: `TradingService` (`trading.Trading`)

Every call that changes state is signed with `Config.PrivateKey` (RSA SHA-256, hex, header `X-Signature`) and sent **once**. A timeout or connection error on these calls leaves the order state unknown: check the order book, do not resend blindly (see section 8).

Common checks: `accountNo`, `symbol`, `side` not blank; `quantity` > 0; `price` >= 0 when given; `clientRequestId` when given is not blank and at most 20 characters (`Constants.MaxClientRequestIdLength`); when null the SDK generates a random one. Side: `OrderSide.Buy` / `OrderSide.Sell`.

| Method | Signature | Returns / notes |
|--------|-----------|-----------------|
| `PlaceOrderAsync` | `Task<PlaceOrderResponse> PlaceOrderAsync(string accountNo, string symbol, string side, int quantity, decimal? price, string orderType, string? clientRequestId = null, CancellationToken ct = default)` | `price` required for `LO` and `PLO`; null sends price `0` (market types). |
| `PlaceLimitOrderAsync` | `(string accountNo, string symbol, string side, int quantity, decimal price, string? clientRequestId = null, CancellationToken ct = default)` | `LO`; `price` > 0. |
| `PlaceMarketOrderAsync` | `(string accountNo, string symbol, string side, int quantity, string? clientRequestId = null, CancellationToken ct = default)` | `MTL`, price 0. |
| `PlaceAtoOrderAsync` | same as market | `ATO`. |
| `PlaceAtcOrderAsync` | same as market | `ATC`. |
| `ModifyOrderPriceAsync` | `Task<ModifyOrderResponse> ModifyOrderPriceAsync(string accountNo, string clientRequestId, decimal price, CancellationToken ct = default)` | By your `clientRequestId`; `price` > 0. |
| `ModifyOrderPriceByOrderIdAsync` | `(string accountNo, string orderId, decimal price, CancellationToken ct = default)` | By server `orderId`. |
| `ModifyOrderQuantityAsync` | `(string accountNo, string clientRequestId, int quantity, CancellationToken ct = default)` | `quantity` > 0. |
| `ModifyOrderQuantityByOrderIdAsync` | `(string accountNo, string orderId, int quantity, CancellationToken ct = default)` | Price and quantity can never change in one request. |
| `CancelOrderAsync` | `Task<CancelOrderResponse> CancelOrderAsync(string accountNo, string clientRequestId, CancellationToken ct = default)` | |
| `CancelOrderByOrderIdAsync` | `(string accountNo, string orderId, CancellationToken ct = default)` | |
| `PlaceBatchOrdersAsync` | `Task<BatchOrderResponse> PlaceBatchOrdersAsync(IReadOnlyCollection<BatchPlaceOrderItem> orders, CancellationToken ct = default)` | 1..`MaxBatchOrders` items, each validated like `PlaceOrderAsync` (one bad item rejects the whole batch before sending). Fresh `batchRequestId` each call. `Success` is read leniently (`true`, non-zero number, `"true"`/`"1"`/`"yes"`). |
| `CancelBatchOrdersAsync` | `Task<BatchOrderResponse> CancelBatchOrdersAsync(IReadOnlyCollection<BatchCancelOrderItem> orders, CancellationToken ct = default)` | Each item: `AccountNo` and exactly one of `OrderId` / `ClientRequestId`. |
| `GetMaxBuySellAsync` | `Task<MaxBuySellResponse> GetMaxBuySellAsync(string accountNo, string symbol, decimal price, CancellationToken ct = default)` | `price` > 0; symbol upper-cased. |
| `GetMaxBuySellAtMarketPriceAsync` | `(string accountNo, string symbol, CancellationToken ct = default)` | No price. |

### 4.5 Conditional orders (FCO) over REST: `TradingService` (`trading.Trading`)

Create rules: `fromDate` and `toDate` **must** be `yyyy/MM/dd HH:mm:ss`, `from <= to`, window at most 31 days (`Constants.MaxFcoWindowDays`). `operatorType` must be an `FCOOperator` value (any case). Price arguments of type `FcoPrice` accept a `decimal` (or `int`/`long`) or a word (`"MTL"`, `"ATO"`, `"ATC"`, `"MP"`, `"MOK"`, `"MAK"`); in `PlaceFcoGtdAsync` and `PlaceFcoBullBearAsync` a market word sends the matching slip as 0, the other methods send the slip you pass. `code` is an optional OTP code sent as `code` when not empty. Quantity is not checked locally for FCO. All create/cancel calls are signed and sent once.

| Method | Signature | Notes |
|--------|-----------|-------|
| `PlaceFcoGtdAsync` | `Task<FCOPlaceResponse> PlaceFcoGtdAsync(string accountNo, string symbol, string side, int quantity, FcoPrice price, decimal priceSlip, string fromDate, string toDate, string? code = null, CancellationToken ct = default)` | Good till date. |
| `PlaceFcoStopAsync` | `(string accountNo, string symbol, string side, int quantity, decimal stopPrice, string operatorType, string fromDate, string toDate, string? code = null, CancellationToken ct = default)` | Stop market (price sent as `MTL`). |
| `PlaceFcoStopLimitAsync` | `(string accountNo, string symbol, string side, int quantity, FcoPrice price, decimal priceSlip, decimal stopPrice, string operatorType, string fromDate, string toDate, string? code = null, CancellationToken ct = default)` | Stop limit. |
| `PlaceFcoTrailingStopAsync` | `(string accountNo, string symbol, string side, int quantity, decimal activePrice, decimal trailingAmount, string fromDate, string toDate, string? code = null, CancellationToken ct = default)` | Trailing stop market. |
| `PlaceFcoTrailingStopLimitAsync` | `(string accountNo, string symbol, string side, int quantity, decimal activePrice, decimal trailingAmount, decimal priceSlip, string fromDate, string toDate, string? code = null, CancellationToken ct = default)` | Trailing stop limit. |
| `PlaceFcoOcoAsync` | `(string accountNo, string symbol, string side, int quantity, decimal tpActivePrice, decimal slActivePrice, FcoPrice tpPrice, FcoPrice slPrice, decimal tpSlip, decimal slSlip, string fromDate, string toDate, string? code = null, CancellationToken ct = default)` | One-cancels-the-other. |
| `PlaceFcoBullBearAsync` | `(string accountNo, string symbol, string side, int quantity, FcoPrice price, decimal priceSlip, decimal tpActivePrice, decimal slActivePrice, FcoPrice tpPrice, FcoPrice slPrice, decimal tpSlip, decimal slSlip, string fromDate, string toDate, string? code = null, CancellationToken ct = default)` | Bull/bear. |
| `CancelFcoAsync` | `Task<FCOCancelResponse> CancelFcoAsync(string fcoId, string? code = null, CancellationToken ct = default)` | |
| `GetFcoByAccountNoAsync` | `Task<FCOListResponse> GetFcoByAccountNoAsync(string accountNo, int? pageIndex = null, int? pageSize = null, CancellationToken ct = default)` | Null page values are not sent (server default). |
| `GetFcoBySymbolAsync` | `(string accountNo, string symbol, int? pageIndex = null, int? pageSize = null, CancellationToken ct = default)` | |
| `GetFcoByStatusAsync` | `(string accountNo, string processStatus, int? pageIndex = null, int? pageSize = null, CancellationToken ct = default)` and `(string accountNo, IReadOnlyCollection<string> processStatus, ...)` | `FCOStatus` values; several statuses are sent as repeated `processStatus` keys. |
| `GetFcoByDateAsync` | `(string accountNo, string fromDate, string toDate, int? pageIndex = null, int? pageSize = null, CancellationToken ct = default)` | Dates **only** `yyyy/MM/dd`; a value with a time throws `ValidationException`. |
| `GetFcoByIdAsync` | `Task<FCOInfo?> GetFcoByIdAsync(string accountNo, string fcoId, CancellationToken ct = default)` | First match or null. |
| `GetFcoOrderBookAsync` | `Task<FCOOrderBookResponse> GetFcoOrderBookAsync(string fcoId, int pageIndex = 1, int pageSize = 10, CancellationToken ct = default)` | Orders an FCO produced. |
| `GetFcoStatusHistoryAsync` | `Task<List<FCOStatusHistoryItem>> GetFcoStatusHistoryAsync(string fcoId, CancellationToken ct = default)` | |

### 4.6 Streaming: `StreamingService` (`stream.Streaming`)

Connect with `StreamClient.ConnectAsync` first (`StreamingService` has no connect method). Subscribe calls validate the topics (`ValidationException`) and send without waiting for an ack; sending while not connected throws `WebSocketException`. The optional `onResponse` (`Action<JsonElement>?`) receives acks. Every subscription is remembered and re-sent after a reconnect.

Symbol arrays: each item is a code (1-64 letters, digits, `_`) or a `-` joined LIST of codes (`ACB-SSI-HPG` = three symbols, not a range), at most 100 distinct codes per item; a comma is rejected. Codes are upper-cased; `UPCOMINDEX` becomes `HNXUPCOMINDEX`.

Callbacks (properties; run on the receive loop, keep them short; an exception in one is logged and never stops the stream):

| Property | Type | Receives |
|----------|------|----------|
| `OnData` | `Action<object>?` | Every DATA message parsed into its model (`TradeMessage`, `IntervalMessage`, `IndexTickMessage`, `QuoteMessage`, `ForeignRoomMessage`, `MarketFlagMessage`, `IndexSummaryMessage`, `MarketDataMessage`, `MarketStatusMessage`, `PutMessage`, `OddLotMessage`), or the raw `JsonElement` when unknown. |
| `OnTrading` | `Action<object>?` | Every TRADING message: `OrderStatusMessage`, `OrderMatchMessage`, `PortfolioMessage`, `FCOOrderUpdateMessage`, or raw `JsonElement`. |
| `OnHeartbeat` | `Action<HeartbeatMessage>?` | Ping replies. |
| `OnMarketFlag` | `Action<MarketFlagMessage>?` | Session flags (does not subscribe by itself). |
| `OnIndexSummary` | `Action<IndexSummaryMessage>?` | |
| `OnOrder` | `Action<OrderStatusMessage>?` | `orderEvent`. |
| `OnOrderMatch` | `Action<OrderMatchMessage>?` | `orderMatchEvent`. |
| `OnPortfolio` | `Action<PortfolioMessage>?` | `clientPortfolioEvent` (derivative accounts). |
| `OnConnection`, `OnClose`, `LastCloseInfo`, `IsConnected`, `LastError`, `ReconnectCount` | | Same as on `StreamClient`. |

Setter methods: `SetOnData`, `SetOnTrading`, `SetOnHeartbeat`. `WaitAsync(int? timeoutMs = null)` as on `StreamClient`.

Subscribe methods (all return `Task`; parameters `(string[] symbols, CancellationToken ct = default, Action<JsonElement>? onResponse = null)` unless shown). The alias in the second column is the same method under a clearer name.

| Method | Alias | Topic sent |
|--------|-------|-----------|
| `SubscribeSymbolTradeAsync` | `SubscribeTradesAsync` | `trade.<CODE>` |
| `SubscribeSymbolQuoteAsync` | `SubscribeQuotesAsync` | `quote.<CODE>` |
| `SubscribeSymbolRoomAsync` | `SubscribeForeignRoomAsync` | `room.<CODE>` |
| `SubscribeSymbolPutThroughAsync` | `SubscribePutThroughAsync` | `put.<CODE>` |
| `SubscribeSymbolOddLotAsync` | `SubscribeOddLotAsync` | `oddlot.<CODE>` |
| `SubscribeSymbolOhlcvAsync(string[] symbols, string interval, ...)` | `SubscribeCandlesAsync` | `trade.<CODE>@<interval>`; interval `tick`, `1m` or `5m` only |
| `SubscribeMarketAsync` | `SubscribeMasterDataAsync` | `market.<CODE>` (ceiling, floor, reference) |
| `SubscribeMarketFlagAsync(CancellationToken ct = default, Action<JsonElement>? onResponse = null)` | `SubscribeSessionFlagAsync` | `market.flag` |
| `SubscribeIndexTradeAsync(string[] indices, string? interval = null, ...)` | `SubscribeIndexTicksAsync` | `trade.index.<CODE>[@interval]`; an interval needs a concrete index |
| `SubscribeIndexSummaryAsync(string[] indices, ...)` | | `indexsummary.<CODE>` |
| `SubscribeSymbolAsync` | | trade + quote + room |
| `SubscribeBoardAsync(string[] boards, ...)` | `SubscribeExchangeTradesAsync` | `trade.<CODE>@*`, `quote.<CODE>@*`, `room.<CODE>@*` (one exchange code per item, no list) |
| `SubscribeIndexAsync(string[] indices, ...)` | `SubscribeIndexConstituentsAsync` | `trade.<CODE>@*`, `quote.<CODE>@*`, `room.<CODE>@*` (basket members of an index; for the index itself use `SubscribeIndexTradeAsync`) |
| `SubscribeOrderStatusAsync(string accountNo = "*", ...)` | `SubscribeOrdersAsync`, `SubscribeFcoOrderStatusAsync` | `order.<account>`; `*` or empty = every account of the token; FCO events also arrive here |
| `SubscribePortfolioAsync(string accountNo = "*", ...)` | `SubscribePositionsAsync` | `portfolio.<account>` |

Unsubscribe methods mirror them without `onResponse`: `UnsubscribeSymbolTradeAsync`/`UnsubscribeTradesAsync`, `UnsubscribeSymbolQuoteAsync`/`UnsubscribeQuotesAsync`, `UnsubscribeSymbolRoomAsync`/`UnsubscribeForeignRoomAsync`, `UnsubscribeSymbolPutThroughAsync`/`UnsubscribePutThroughAsync`, `UnsubscribeSymbolOddLotAsync`/`UnsubscribeOddLotAsync`, `UnsubscribeSymbolOhlcvAsync`/`UnsubscribeCandlesAsync` (same interval), `UnsubscribeMarketAsync`/`UnsubscribeMasterDataAsync`, `UnsubscribeMarketFlagAsync`/`UnsubscribeSessionFlagAsync`, `UnsubscribeIndexTradeAsync`/`UnsubscribeIndexTicksAsync` (same interval), `UnsubscribeIndexSummaryAsync`, `UnsubscribeSymbolAsync`, `UnsubscribeBoardAsync`/`UnsubscribeExchangeTradesAsync`, `UnsubscribeIndexAsync`/`UnsubscribeIndexConstituentsAsync`, `UnsubscribeOrderStatusAsync`/`UnsubscribeOrdersAsync`, `UnsubscribePortfolioAsync`/`UnsubscribePositionsAsync`.

Other methods:

| Method | Signature | Notes |
|--------|-----------|-------|
| `PingAsync` | `Task PingAsync(int? intervalMs = null, CancellationToken ct = default, Action<JsonElement>? onResponse = null)` | Null sends one ping; a value > 0 starts a background loop; <= 0 throws `ValidationException`. |
| `StopPingLoop` | `void StopPingLoop()` | |
| `ListSubscriptionAsync` | `Task<Dictionary<string, List<string>>> ListSubscriptionAsync(int timeoutMs = 5000, CancellationToken ct = default)` | Keys `trading` and `data`, as the server sees them. Timeout: `WebSocketException`. |
| `UnsubscribeAllAsync` | `Task<Dictionary<string, List<string>>> UnsubscribeAllAsync(CancellationToken ct = default)` | Unsubscribes everything listed; returns what was removed. |

Topic helper (`Topic`, public static): `Build(string topicType, string filter = "*", string? interval = null)`, `BuildMany(string topicType, IEnumerable<string>? filters, string? interval = null)`, `TopicTypes` (`trade`, `quote`, `room`, `put`, `oddlot`, `market`, `order`, `portfolio`, `trade.index`, `indexsummary`), `StreamIntervals` (`tick`, `1m`, `5m`), `StreamIntervalAll` (`*`), `MaxSymbolsPerTopic` (100), `MaxSymbolLength` (64).

### 4.7 Trading WebSocket

Prefer the REST `TradingClient` unless the user asks for the WebSocket.

**`TradingWs.ConnectAsync`** - `static Task<TradingWsService> ConnectAsync(AuthClient auth, TradingWsOptions? options = null, CancellationToken ct = default)`. Opens `Config.TradingWsUrl` with the token from `auth.EnsureAuthenticatedAsync` (authenticate with OTP first). Throws `TradingWsError` (refusal right after the upgrade: `Status` 401/403/429/500), `WebSocketException` (not `wss://`, connect failure), `ValidationException` (bad options), auth exceptions.

**`TradingWsService`** (`IAsyncDisposable`). Builds the same payloads as the REST `TradingService` (same validation). Each call sends one frame and returns the first response frame; nothing is retried. Signed methods need `Config.PrivateKey`.

| Method | Signature | Wire method / notes |
|--------|-----------|---------------------|
| `Client` | `TradingWsClient` | Underlying client. |
| `CloseAsync` / `DisposeAsync` | `Task CloseAsync()` / `ValueTask DisposeAsync()` | |
| `CommandAsync` | `Task<TradingWsResponse> CommandAsync(string method, object? parameters, CancellationToken ct = default)` | Any command (signed when the method changes state). |
| `PlaceOrderAsync` | `Task<PlaceOrderResponse> PlaceOrderAsync(string accountNo, string symbol, string side, int quantity, decimal? price, string orderType, string? clientRequestId = null, CancellationToken ct = default)` | `order.place` (signed). |
| `AmendOrderAsync` | `Task<ModifyOrderResponse> AmendOrderAsync(string accountNo, decimal? price = null, int? quantity = null, string? orderId = null, string? clientRequestId = null, CancellationToken ct = default)` | `order.amend` (signed). Exactly one of price/quantity and one of orderId/clientRequestId. |
| `CancelOrderAsync` | `Task<CancelOrderResponse> CancelOrderAsync(string accountNo, string? orderId = null, string? clientRequestId = null, CancellationToken ct = default)` | `order.cancel` (signed). Exactly one id. |
| `BatchNewOrdersAsync` | `Task<TradingWsResponse> BatchNewOrdersAsync(IReadOnlyCollection<BatchPlaceOrderItem> orders, CancellationToken ct = default)` | `order.batchNew` (signed); raw response. |
| `BatchCancelOrdersAsync` | `Task<TradingWsResponse> BatchCancelOrdersAsync(IReadOnlyCollection<BatchCancelOrderItem> orders, CancellationToken ct = default)` | `order.batchCancel` (signed); raw response. |
| `PlaceBatchOrdersAsync` | `Task<BatchOrderResponse> PlaceBatchOrdersAsync(IReadOnlyCollection<BatchPlaceOrderItem> orders, CancellationToken ct = default)` | Typed. `Success` is true only for the JSON boolean `true` and only means "accepted"; the final state arrives as order events. Never throws on an odd `results` (empty list). |
| `CancelBatchOrdersAsync` | `Task<BatchOrderResponse> CancelBatchOrdersAsync(IReadOnlyCollection<BatchCancelOrderItem> orders, CancellationToken ct = default)` | Typed, same rules; items also carry `ClientCancelId`. |
| `PlaceFcoGtdAsync`, `PlaceFcoStopAsync`, `PlaceFcoStopLimitAsync`, `PlaceFcoTrailingStopAsync`, `PlaceFcoTrailingStopLimitAsync`, `PlaceFcoOcoAsync`, `PlaceFcoBullBearAsync` | same parameters as the REST methods in 4.5 | `fco.place` (signed); `Task<FCOPlaceResponse>`. |
| `CancelFcoAsync` | `Task<FCOCancelResponse> CancelFcoAsync(string fcoId, string? code = null, CancellationToken ct = default)` | `fco.cancel` (signed). |
| `ListFcoAsync` | `Task<TradingWsResponse> ListFcoAsync(string accountNo, string? fcoId = null, string? type = null, string? processStatus = null, string? symbol = null, string? side = null, string? fromDate = null, string? toDate = null, int? pageIndex = null, int? pageSize = null, CancellationToken ct = default)` | `fco.list`. Dates only `yyyy/MM/dd` (a time throws `ValidationException`); one status. |
| `FcoOrderBookAsync` | `Task<TradingWsResponse> FcoOrderBookAsync(string fcoId, int? pageIndex = null, int? pageSize = null, CancellationToken ct = default)` | `fco.orderbook`; defaults page 1, size 10. |
| `FcoStatusHistoryAsync` | `Task<TradingWsResponse> FcoStatusHistoryAsync(string fcoId, CancellationToken ct = default)` | `fco.statusHistory`. |
| `QueryPositionAsync` | `Task<TradingWsResponse> QueryPositionAsync(string accountNo, bool querySummary = true, CancellationToken ct = default)` | `query.position`. |
| `QueryMaxBuySellAsync` | `Task<TradingWsResponse> QueryMaxBuySellAsync(string accountNo, string symbol, decimal? price = null, CancellationToken ct = default)` | `query.maxBuySell`; price >= 0 when given. |
| `QueryAccountBalanceAsync` | `Task<TradingWsResponse> QueryAccountBalanceAsync(string accountNo, CancellationToken ct = default)` | `query.accountBalance`. |
| `QueryPpmmrAccountAsync` | `Task<TradingWsResponse> QueryPpmmrAccountAsync(string accountNo, CancellationToken ct = default)` | `query.ppmmrAccount`. |
| `QueryOrderBookAsync` | `Task<TradingWsResponse> QueryOrderBookAsync(string accountNo, string? fromDate = null, string? toDate = null, string? symbol = null, string? orderStatus = null, int? pageIndex = null, int? pageSize = null, CancellationToken ct = default)` | `query.orderBook`. `fromDate` and `toDate` are REQUIRED despite the null defaults: `yyyy/MM/dd`, `from <= to`; missing throws `ValidationException` and sends nothing. |
| `SubscribeOrderEventsAsync` / `UnsubscribeOrderEventsAsync` | `Task (string accountNo, CancellationToken ct = default)` | Topic `order.<account>` on channel `TRADING`; one account, no `*` and no list. Does not wait for the ack. |
| `SubscribePortfolioEventsAsync` / `UnsubscribePortfolioEventsAsync` | same | `portfolio.<account>`. |
| `SubscribeOrderEventsWithAckAsync` | `Task<SubscribeAckResult> SubscribeOrderEventsWithAckAsync(string accountNo, int? timeoutMs = null, CancellationToken ct = default)` | Waits for the ack (see 7.3). |
| `SubscribePortfolioEventsWithAckAsync` | same shape | |
| `UnsubscribeAllEventsAsync` | `Task UnsubscribeAllEventsAsync(CancellationToken ct = default)` | Drops every trading subscription. |

**`TradingWsClient`** (`IAsyncDisposable`). Constructor `TradingWsClient(Config config, Func<CancellationToken, Task<string>> tokenProvider, TradingWsOptions? options = null)`; usually created for you by `TradingWs.ConnectAsync`.

| Member | Signature | Notes |
|--------|-----------|-------|
| `ConnectAsync` | `Task ConnectAsync(CancellationToken ct = default)` | Waits `HandshakeGraceMs` for a refusal; a refusal closes and throws `TradingWsError`. |
| `CloseAsync` / `DisposeAsync` | `Task CloseAsync()` / `ValueTask DisposeAsync()` | Commands still waiting fail with `WebSocketException`. |
| `IsConnected` | `bool` | |
| `Rejection` | `TradingWsError?` | The refusal received after the upgrade; once set every later request throws it (create a new client). |
| `RequestAsync` | `Task<TradingWsResponse> RequestAsync(string method, object? parameters, CancellationToken ct = default)` | One command, first response frame. Error frame: `TradingWsError`. Timeout: `WebSocketException`. |
| `RequestStreamAsync` | `Task<TradingWsResponseStream> RequestStreamAsync(string method, object? parameters, CancellationToken ct = default)` | Every response frame of one command (7.3). |
| `SubscribeAsync` / `UnsubscribeAsync` | `Task (string channel, IEnumerable<string> topics, CancellationToken ct = default)` | No ack wait. |
| `SubscribeWithAckAsync` | `Task<SubscribeAckResult> SubscribeWithAckAsync(string channel, IEnumerable<string> topics, int? timeoutMs = null, CancellationToken ct = default)` | Validation: channel not blank, topics non-empty, `timeoutMs` > 0. |
| `PingAsync` | `Task PingAsync(CancellationToken ct = default)` | Reply goes to `OnEvent`. |
| `OnEvent` | `Action<JsonElement>?` | Frames no command waits for: pushed events, acks, late frames. Use `TradingEvent.FromFrame(frame)` to read an event. |
| `OnClose` / `LastCloseInfo` | `Action<CloseInfo>?` / `CloseInfo?` | See 7.1. |
| `RateLimit` | `IReadOnlyDictionary<string, JsonElement>` | Quota from the last response (`limit`, `remaining`, `resetMs`). |

**`TradingWsResponseStream`**: `IAsyncEnumerable<TradingWsResponse>`, `IAsyncDisposable`; `RequestId` (random, safe to log); `GetAsyncEnumerator(CancellationToken cancellationToken = default)`; `DisposeAsync()`.

**`TradingEvent`**: `Channel`, `Topic`, `Data` (`JsonElement`), `Kind` (`TradingEventKind.Order`, `TradingEventKind.Portfolio`, `TradingEventKind.Unknown`); `static TradingEvent? FromFrame(JsonElement frame)` (null for frames that are not events; can throw `InvalidOperationException` for undecodable text, so catch it in your handler); `static string KindOf(string? topic)`. `ToString()` prints only the kind.

### 4.8 Other public helpers

- `FromValue(string? raw)` on every constant class in section 6 (`Board`, `Timeframe`, `OrderSide`, `OrderType`, `OrderStatus`, `AccountType`, `StreamingMethod`, `StreamingChannel`, `StreamingType`, `FCOType`, `FCOOperator`, `FCOStatus`, `DataTopic`, `DataType`): canonical value for a value or member name in any case, or null.
- `ServerErrorCode.IsKnown(int code)`.
- `HttpStatus.IsAuthError(int)`, `HttpStatus.IsRateLimit(int)`, `HttpStatus.IsClientError(int)`, `HttpStatus.IsServerError(int)`.
- `SdkVersion.Value`.

---

## 5. Models and fields

Namespaces: models in `SsiSdk.Models`; `TradingWsResponse`, `TradingEvent`, `SubscribeAckResult`, `RejectedCategory`, `CloseInfo`, `ConnectionEvent` in `SsiSdk`; `RateLimitInfo` in `SsiSdk.Transport`. Text fields default to `""` and numbers to 0 when the server omits them, unless the type is nullable (`?`), in which case null means "not sent".

**Int clamp and `Long` twins.** Many volume and quantity fields are `int` and clamp at `int.MaxValue`. A twin named `<Name>Long` (`long`) keeps the exact value (0 when missing). **Prefer the `Long` twin** for quantities and volumes. `SecuritiesInfo.ListedSharesLong` is `long?` (null when not sent).

**Raw payload.** `IndexTickMessage.Raw` (`Dictionary<string, JsonElement>`) holds the payload as sent. `IndexSummaryMessage.Data` holds the server's own keys. Unknown stream messages arrive as `JsonElement`.

### 5.1 Auth

| Model | Fields |
|-------|--------|
| `Token` | `AccessToken`, `TokenType` (default `Bearer`), `ExpiresAt` (`long`, epoch seconds, 0 = unknown), `RefreshToken`, `RefreshTokenExpiresAt` (`long`), `EffectiveExpiresAt` (earliest known of the two), `CanRefresh` (`bool`). `ToString()` hides both tokens. |
| `OtpResponse` | `Message`, `TransactionId` (`string?`). `ToString()` hides `TransactionId`. |
| `TokenRequest`, `OtpRequest`, `RefreshTokenRequest` | Request bodies used internally (`ApiKey`, `ApiSecret`, `Otp`, `TransactionId`, `RefreshToken`); `ToString()` masks them. You do not need them. |

### 5.2 Market data

| Model | Fields (type) |
|-------|---------------|
| `OhlcData` | `Symbol`, `TradingDate` (string); `OpenPrice`, `HighPrice`, `LowPrice`, `ClosePrice`, `Value` (decimal); `Volume` (int), `VolumeLong` (long). |
| `OhlcFile` | `Path`, `Symbol`, `Timeframe` (`"1m"`, `"15m"`, `"1d"`) (string); `PeriodStart`, `PeriodEnd` (`DateOnly?`, the days the FILE covers, null for 1d); `SizeBytes` (long); `AlreadyExisted` (bool). No link, no token. |
| `OhlcDownloadOptions` | Per-call limits, all nullable (null = default): `MaxFileBytes` (`long?`, 2 GiB), `MaxRequests` (`int?`, 60), `FileDeadline` (`TimeSpan?`, 30 minutes, for one file with retries). Not positive: `ValidationException`. |
| `MarketIndexes` | `Index`, `IndexName` (string); `Board` (string?). |
| `MarketIndexSummary` | `TradingDate`; `TotalTrade`, `TotalMatch`, `TotalDeal`, `TotalPropBuy`, `TotalPropSell` (int) with `TotalTradeLong`, `TotalMatchLong`, `TotalDealLong`, `TotalPropBuyLong`, `TotalPropSellLong`; `TotalTradeValue`, `TotalMatchValue`, `TotalDealValue`, `TotalPropBuyValue`, `TotalPropSellValue`, `IndexChange`, `IndexChangePercent`, `IndexValue` (decimal); `TotalAdvanceStock`, `TotalDeclineStock`, `TotalSteadyStock`, `TotalCeilingStock`, `TotalFloorStock` (int, symbol counts); `TotalBuyForeign`, `TotalBuyForeignValue`, `TotalSellForeign`, `TotalSellForeignValue`, `NetPurchasesForeignVolume`, `NetPurchasesForeignValue` (decimal?). Obsolete, always `""`: `Index`, `Board`. |
| `SecuritiesInfo` | `Symbol`, `SymbolNameVi`, `SymbolNameEn` (string); `Board`, `MaturityDate`, `FirstTradingDate`, `LastTradingDate`, `CwUnderlyingSymbol`, `IcbCode`, `IcbName`, `StockType` (string?); `LotSize`, `ListedShares` (int?), `ListedSharesLong` (long?, use this one); `CwExercisePrice`, `CwExecutionRatio`, `IIndex`, `INav`, `OpenInterest`, `SettlementPrice` (decimal?). Obsolete, always `""`: `Index`. |
| `SecuritiesSummary` | `Symbol`, `TradingDate`; `PriceChange`, `PriceChangePercent`, `OpenPrice`, `HighPrice`, `LowPrice`, `ClosePrice`, `AveragePrice`, `TotalMatchValue`, `TotalTradeBuy`, `TotalTradeSell`, `TotalForeignBuyValue`, `TotalForeignSellValue`, `TotalDealValue`, `OpenInterest`, `SettlementPrice` (decimal); `TotalMatch`, `TotalBuy`, `TotalSell`, `TotalForeignBuy`, `TotalForeignSell`, `RemainForeignRoom`, `TotalForeignRoom`, `TotalDeal` (int) each with a `Long` twin (`TotalMatchLong`, `TotalBuyLong`, `TotalSellLong`, `TotalForeignBuyLong`, `TotalForeignSellLong`, `RemainForeignRoomLong`, `TotalForeignRoomLong`, `TotalDealLong`). Obsolete, always null: `Ceiling`, `Floor`, `RefPrice` (use `MasterData`). |
| `MasterData` | `Board` (string?), `Symbol`, `TradingDate`; `Ceiling`, `Floor`, `RefPrice` (decimal). |
| `CorporateAction` | `Symbol`, `EventTitle`, `ExrightDate`, `RecordDate`, `IssueDate`, `Exchange`, `Ratio`: all strings exactly as sent (dates stay `YYYY/MM/DD` text, `Ratio` not parsed). |

### 5.3 Account and portfolio

| Model | Fields (type) |
|-------|---------------|
| `Account` | `AccountNo` (string), `AccountType` (string?: an `AccountType` value, the raw text for an unknown type, null when absent). |
| `EquityAccountBalance` | `AccountNo`; decimals `AccountBalance`, `TotalDebt`, `InterestLoan`, `OverdueFeeLoan`, `Withdrawable`, `OnHoldCash`, `SellUnmatched`, `SellT0`, `SellT1`, `SellT2`, `BuyUnmatched`, `BuyT0`, `BuyT1`, `BuyT2`, `AdvanceCashT0`, `AdvanceCashT1`, `HoldSubscription`, `Dividend`. Flags `HasInterestLoan`, `HasOverdueFeeLoan`, `HasAdvanceCashT0`, `HasAdvanceCashT1`, `HasDividend` (bool): false means "not provided" (the decimal then reads 0). The server currently sends these five as null for equity accounts. |
| `DerivativeAccountBalance` | `AccountNo`; decimals `AccountBalance`, `Fee`, `Commission`, `Interest`, `ExtInterest`, `Loan`, `DeliveryAmount`, `FloatingPL`, `TradingPL`, `TotalPL`, `Withdrawable`, `CashSSI`, `ValidNonCashSSI`, `WithdrawableSSI`, `CashVSDC`, `ValidNonCashVSDC`, `WithdrawableVSDC`. Obsolete: `CashWithdrawableSSI` (use `WithdrawableSSI`), `CashWithdrawableVSDC` (use `WithdrawableVSDC`). |
| `EquityPosition` | `AccountNo`, `Symbol`, `CostPrice` (decimal); ints `Quantity`, `BlockQuantity`, `DividendQuantity`, `BuyingQuantity`, `BoughtQuantity`, `SellingQuantity`, `SoldQuantity`, `T1SellQuantity`, `T2SellQuantity`, `T1BuyQuantity`, `T2BuyQuantity`, `MortgageQuantity`, `SellableQuantity`, `RestrictedQuantity`, each with a `Long` twin (`QuantityLong`, `BlockQuantityLong`, `DividendQuantityLong`, `BuyingQuantityLong`, `BoughtQuantityLong`, `SellingQuantityLong`, `SoldQuantityLong`, `T1SellQuantityLong`, `T2SellQuantityLong`, `T1BuyQuantityLong`, `T2BuyQuantityLong`, `MortgageQuantityLong`, `SellableQuantityLong`, `RestrictedQuantityLong`). |
| `DerivativePosition` | `AccountNo`, `Symbol`; `Long`, `Short`, `Net` (int) with `LongLong`, `ShortLong`, `NetLong`; `BidAvgPrice`, `AskAvgPrice`, `TradePrice`, `FloatingPL`, `TradingPL` (decimal). |
| `AllDerivativePosition` | `OpenPositions`, `ClosedPositions` (`List<DerivativePosition>`), `AccountNo`. |
| `Position` | `Equity` (`List<EquityPosition>?`), `Derivative` (`AllDerivativePosition?`). |
| `Order` | `AccountNo`, `ClientRequestId`, `OrderId`, `Symbol`, `InputTime`, `ModifyTime`, `Message` (string); `Side`, `OrderType`, `Status` (string?: known code, raw text, or null); `Price` (decimal, 0 when the server sent a word), `PriceMarker` (string?, the word such as `ATO`), `AvgPrice` (decimal); `Quantity`, `FilledQuantity`, `CancelQuantity` (int) with `QuantityLong`, `FilledQuantityLong`, `CancelQuantityLong`; `OsQuantity` (int?, always null for server data: the order book does not send it). |
| `OrderBook` | `Orders` (`List<Order>`), `TotalOrders` (int). |
| `EquityPPMMR` | `AccountNo`; decimals `Dividend`, `LoanValue`, `TotalDebt`, `Debt`, `Liability`, `LiabilitySSI`, `NetLiability`, `Fees`, `InterestSSI`, `InterestSPV`, `Withdrawable`, `EE`, `EE50`, `EE60`, `EE70`, `EE80`, `EE90`, `Action`, `ActionSSI`, `Equity`, `EquitySSI`, `EECash`, `HoldSubscription`, `BankBalance`, `OnHoldCash`, `Doverdue`, `DoverdueSSI`, `AccountBalance`, `D`, `DSpv`, `DSsi`, `Cia`, `CollateralAsset`, `CollateralAssetSSI`, `TotalAssets`, `TotalEquity`, `TotalEquitySSI`, `Lmv`, `LmvMargin`, `LmvMarginSSI`, `CallLmv`, `ForceLmv`, `CallLmvSSI`, `ForceLmvSSI`, `LmvNonMarginable`, `LmvNonMarginableSSI`, `PreLoan`, `MarginRatio`, `MarginRatioSSI`, `PurchasingPower`, `EeOrigin`, `BuyUnmatched`, `SellUnmatched`, `BuyT0`, `BuyT1`, `BuyT2`, `SellT0`, `SellT1`, `SellT2`, `CreditLimit`, `MarginCallLmvSold`, `MarginCallLmvSoldSSI`, `MarginCall`, `MarginCallSSI`, `CollateralA`, `CollateralNon`, `CollateralASSI`, `CollateralNonSSI`, `CallMargin`, `CallForceSell`, `CallMarginSSI`, `CallForceSellSSI`, `Ar`. |
| `DerivativePPMMR` | `AccountNo`; decimals `AccountBalance`, `Fee`, `Commission`, `Interest`, `Loan`, `DeliveryAmount`, `FloatingPL`, `TradingPL`, `TotalPL`, `Marginable`, `Depositable`, `RcCall`, `Withdrawable`, `NonCashDrawableRcCall`, `CashSSI`, `ValidNonCashSSI`, `TotalAssetSSI`, `WithdrawableSSI`, `EeSSI`, `CashVSDC`, `ValidNonCashVSDC`, `TotalAssetVSDC`, `WithdrawableVSDC`, `EeVSDC`, `SpreadMarginSSI`, `DeliveryMarginSSI`, `MarginReqSSI`, `AccountRatioSSI`, `UsedLimitWarningLevel1SSI`, `UsedLimitWarningLevel2SSI`, `UsedLimitWarningLevel3SSI`, `MarginCallSSI`, `SpreadMarginVSDC`, `DeliveryMarginVSDC`, `MarginReqVSDC`, `AccountRatioVSDC`, `UsedLimitWarningLevel1VSDC`, `UsedLimitWarningLevel2VSDC`, `UsedLimitWarningLevel3VSDC`, `MarginCallVSDC`, `TotalEquity`, `ExtInterest`. |

### 5.4 Orders and FCO

| Model | Fields (type) |
|-------|---------------|
| `PlaceOrderResponse` | `OrderId`, `ClientRequestId`, `Status`. |
| `ModifyOrderResponse` | `ClientModifyId`, `OrderId`, `ClientRequestId`, `Status`. |
| `CancelOrderResponse` | `ClientCancelId`, `OrderId`, `ClientRequestId`, `Status`. |
| `MaxBuySellResponse` | `AccountNo`, `Symbol`; `MaxBuyQuantity`, `MaxSellQuantity` (int) with `MaxBuyQuantityLong`, `MaxSellQuantityLong`; `MarginRatio` (string?); `PurchasingPower` (long?, VND; null when not returned). Obsolete: `PurchasePower` (use `PurchasingPower`). |
| `BatchPlaceOrderItem` | record `(string AccountNo, string Symbol, string Side, int Quantity, decimal? Price, string OrderType, string? ClientRequestId = null)`. |
| `BatchCancelOrderItem` | record `(string AccountNo, string? OrderId = null, string? ClientRequestId = null)`. |
| `BatchOrderResult` | `ClientRequestId`, `OrderId`, `Status`, `Success` (bool), `ErrorCode`, `ErrorMessage`, `ClientCancelId`. |
| `BatchOrderResponse` | `BatchRequestId`, `Results` (`List<BatchOrderResult>`). |
| `FcoPrice` | readonly record struct: `Number` (decimal?) or `Word` (string?); implicit from `decimal`, `int`, `long`, `string`. |
| `FCOParams` | `StopPrice`, `ActivePrice`, `TrailingAmount`, `TPActivePrice`, `SLActivePrice`, `TPSlip`, `SLSlip` (decimal?); `Side`, `TPPrice`, `SLPrice`, `Operator` (string?). |
| `FCOInfo` | `FCOID`, `ClientID`, `AccountNo`, `Price`, `Symbol`, `FromDate`, `ToDate`, `Detail` (string); `Quantity`, `MatchedQuantity` (int) with `QuantityLong`, `MatchedQuantityLong`; `PriceSlip` (decimal?); `Type`, `Status`, `OrderType` (string?); `IsPlaceOrder` (bool); `Params` (`FCOParams?`). `ToString()` hides `ClientID` (read from the server's `username`) but still prints `AccountNo`. |
| `FCOListResponse` | `PageIndex`, `PageSize`, `ItemsCount`, `PagesCount` (int), `FCOList` (`List<FCOInfo>`). |
| `FCOOrder` | `FCOID`, `AccountNo`, `Price`, `Symbol`, `CreatedTime`, `UpdatedTime`, `UniqueID`, `OrderID`, `Detail` (string); `Side`, `OrderType`, `Status`, `Type` (string?); `IsMainOrder`, `IsAttachedOrder` (bool); `Quantity`, `MatchedQuantity`, `OSQuantity` (int) with `QuantityLong`, `MatchedQuantityLong`, `OSQuantityLong`; `AvgPrice` (decimal). |
| `FCOOrderBookResponse` | `PageIndex`, `PageSize`, `ItemsCount`, `PagesCount`, `OrderBook` (`List<FCOOrder>`). |
| `FCOPlaceResponse` | `FCOID`. |
| `FCOCancelResponse` | `FCOID`, `Username` (hidden from `ToString()`; do not log). |
| `FCOStatusHistoryItem` | `State`, `Time`, `Detail` (string), `Code` (string?). |

### 5.5 Stream messages

| Model | Fields (type) |
|-------|---------------|
| `HeartbeatMessage` | `Method`, `Channel`, `Status`, `Message`. |
| `TradeMessage` | `Type`, `TradingTime`, `Symbol`, `Side` (string); `Price` (decimal); `Quantity`, `TotalVolume` (int) with `QuantityLong`, `TotalVolumeLong`; `Open`, `High`, `Low`, `Avg` (decimal?). |
| `IntervalMessage` | candle from `trade.X@1m`/`@5m` (also index candles): `Type` (always `trade`), `IntervalTime`, `TradingTime`, `Symbol`; `Open`, `High`, `Low`, `Close` (decimal); `Volume` (int), `VolumeLong`. |
| `IndexTickMessage` | `trade.index.X` tick: `Type`, `Symbol`, `Board`, `Status`, `TradingTime` (string); decimal? `Value`, `Change`, `ChangePercent`, `Advances`, `Declines`, `NoChange`, `Ceilings`, `Floors`, `TotalMatchValue`, `TotalMatchQuantity`, `TotalPutValue`, `TotalPutQuantity`, `TotalQuantity`, `TotalValue`; `Raw`. |
| `QuoteMessage` | `Type`, `TradingTime`, `Symbol`; `BidPrices`, `AskPrices` (`List<decimal>`); `BidVolumes`, `AskVolumes` (`List<int>`) with `BidVolumesLong`, `AskVolumesLong` (`List<long>`). |
| `MarketStatusMessage` | `Market`, `Status`, `TradingDate`. |
| `MarketFlagMessage` | `Board`, `TradingTime`, `Flag`. |
| `IndexSummaryMessage` | `Index` (string), `Data` (`Dictionary<string, JsonElement>`). |
| `MarketDataMessage` | `Symbol`, `Board`, `TradingTime`; `Ceiling`, `Floor`, `RefPrice` (decimal?). |
| `ForeignRoomMessage` | `Type`, `TradingTime`, `Symbol`; `TotalRoom`, `CurrentRoom`, `BuyQuantity`, `SellQuantity` (int) with `TotalRoomLong`, `CurrentRoomLong`, `BuyQuantityLong`, `SellQuantityLong`; `BuyValue`, `SellValue` (long). |
| `PutMessage` | `Type`, `TradingTime`, `Symbol`; `Price` (decimal); `Quantity`, `TotalQuantity` (int) with `QuantityLong`, `TotalQuantityLong`; `TotalValue` (long). |
| `OddLotMessage` | `Type`, `TradingTime`, `Symbol`; `Price` (decimal); `Quantity` (int), `QuantityLong`; `BidPrices`, `AskPrices`, `BidVolumes`, `AskVolumes`, `BidVolumesLong`, `AskVolumesLong`. |
| `OrderStatusMessage` | `Type`, `AccountNo`, `ClientRequestId`, `OrderId`, `Symbol`, `InputTime`, `ModifiedTime`, `Message`, `RejectReason`, `SystemRequestId`, `ErrorCode`, `ErrorMessage`, `NotifyId`, `ConnectionId` (string); `Side`, `OrderType`, `Status`, `PriceMarker` (string?); `Price`, `AvgPrice` (decimal); `Quantity`, `OsQuantity`, `FilledQuantity`, `CancelQuantity` (int) with `QuantityLong`, `OsQuantityLong`, `FilledQuantityLong`, `CancelQuantityLong`. `Message` always equals `RejectReason`; the server's `errorMessage` is in `ErrorMessage`; `ErrorCode` is empty today. Obsolete: `ModifyTime` (use `ModifiedTime`). |
| `OrderMatchMessage` | `Type`, `NotifyId`, `ConnectionId`, `ClientRequestId`, `OrderId`, `Symbol`, `AccountNo`, `MatchTime` (string); `Side` (string?); `MatchPrice` (decimal); `MatchQty` (int), `MatchQtyLong`. |
| `PortfolioMessage` | `Type`, `AccountNo`, `Symbol`, `PositionType`, `NotifyId`, `ConnectionId` (string); `LongQty`, `ShortQty`, `Net` (int) with `LongQtyLong`, `ShortQtyLong`, `NetLong`; decimal? `BidAvgPrice`, `AskAvgPrice`, `TradePrice`, `MarketPrice`, `FloatingPL`, `TradingPL`; deprecated and always null: `TotalAsset`, `CashBalance`, `StockValue`. |
| `FCOOrderUpdateMessage` | `Type` (default `fcoEvent`), `FCOID`, `Symbol`, `Price`, `AccountNo`, `UpdatedTime`, `Status`, `Message`, `Username`, `EventType` (string); `ProcessStatus`, `FCOType` (string?); `MatchedQuantity`, `Quantity` (int) with `MatchedQuantityLong`, `QuantityLong`; `IsPlaceOrder` (bool). Do not log `Username`. |

### 5.6 Trading WebSocket and connection types

| Type | Fields |
|------|--------|
| `TradingWsResponse` | `Id`, `Method` (string), `Status` (int, default 200), `Result` (`JsonElement`, undefined when absent), `RateLimit` (`IReadOnlyDictionary<string, JsonElement>`), `ReceivedTime` (long?), `ServerProcessingTime` (double?, ms; only on direct replies). |
| `SubscribeAckResult` | `Method`, `Channel`, `Status` (`ok` for a returned result), `Message` (built by the SDK, not server text; do not branch on it), `Subscribed` (int?), `Rejected` (`IReadOnlyList<RejectedCategory>`), `Partial` (bool), `Unparsed` (bool). |
| `RejectedCategory` | record `(string Category, int? Count)`; `Category` is a `SubscribeRejectCategory` value. |
| `CloseInfo` | `Code` (int, 0 = none), `Reason` (string, never null, cleaned, at most `MaxReasonChars` = 120 characters / `MaxReasonBytes` = 123 bytes), `IsNormal` (1000 or 1001); `AbnormalClosure` = 1006. |
| `ConnectionEvent` | record `(string State, int ReconnectCount = 0, Exception? Error = null)`. |
| `RateLimitInfo` | record `(int? Limit, int? Remaining)`. |

### 5.7 Hidden from `ToString()` and sensitive fields

Hidden by the SDK: `Config` (`ApiSecret`, `PrivateKey`, masked `ApiKey`), `Token` (both tokens), `TokenRequest`, `OtpRequest`, `RefreshTokenRequest`, `OtpResponse.TransactionId`, `FCOInfo.ClientID`, `FCOCancelResponse.Username`, `TradingEvent` (prints only the kind). Still printed or reachable and sensitive: `AccountNo` everywhere (records such as `FCOInfo` and `FCOOrder` print it), `FCOOrderUpdateMessage.Username`, `TradingEvent.Topic` (holds an account number). Do not log whole models.

---

## 6. Enums, constants, error codes

All constant classes are `public static class` in namespace `SsiSdk` with `string` constants (not C# `enum`).

| Class | Members = value |
|-------|-----------------|
| `Board` | `HOSE`, `HNX`, `UPCOM`, `DERIVATIVES` (stream and master data only) |
| `Timeframe` | `Minute1` = `1m`, `Minute3` = `3m`, `Minute5` = `5m`, `Minute15` = `15m`, `Hour1` = `1h`, `Day1` = `1d`, `Week1` = `1w`, `Month1` = `1M`; `Allowed` = the set the server accepts (no `1w`, `1M`) |
| `OrderSide` | `Buy` = `B`, `Sell` = `S` |
| `OrderType` | `ATO`, `ATC`, `LO`, `MTL`, `MP`, `MOK`, `MAK`, `PLO` |
| `OrderStatus` | `Pending` = `PD`, `PendingApproval` = `WA`, `Ready` = `RS`, `Sent` = `SD`, `Queued` = `QU`, `Filled` = `FF`, `PartialFilled` = `PF`, `PartialCancelled` = `FFPC`, `PendingModify` = `WM`, `PendingCancel` = `WC`, `Cancelled` = `CL`, `Rejected` = `RJ`, `Expired` = `EX`, `PreSession` = `IAV`, `Soi` = `SOI`, `Pas` = `PAS`, `Cpl` = `CPL`, `Requested` = `RQ`, `Error` = `ERR` |
| `AccountType` | `Equity` = `Cash`, `EquityMargin` = `Margin`, `Derivative` = `Derivative` |
| `FCOType` | `GTD` = `gtd`, `Stop` = `stop`, `StopLimit` = `stop_limit`, `TrailingStop` = `trailing_stop`, `TrailingStopLimit` = `trailing_stop_limit`, `OCO` = `oco`, `BullBear` = `bullbear` |
| `FCOOperator` | `Greater` = `greater`, `GreaterOrEqual` = `greater_or_equal`, `Lesser` = `lesser`, `LesserOrEqual` = `lesser_or_equal`, `Equal` = `equal` |
| `FCOStatus` | `Init` = `INIT`, `Wait` = `WAIT`, `Tri` = `TRI`, `Trit` = `TRIT`, `Ter` = `TER`, `Fis` = `FIS`, `Wc` = `WC`, `Exp` = `EXP`, `Err` = `ERR` |
| `StreamingMethod` | `Subscribe` = `subscribe`, `Unsubscribe` = `unsubscribe`, `PingPong` = `ping_pong`, `ListSubscription` = `list_subscription` |
| `StreamingChannel` | `Data` = `DATA`, `Heartbeat` = `HEARTBEAT`, `Trading` = `TRADING` |
| `StreamingType` | `Order` = `orderEvent`, `OrderMatch` = `orderMatchEvent`, `Portfolio` = `clientPortfolioEvent`, `FCOOrder` = `fcoEvent` (was fcoOrderEvent before 3.4.2) |
| `DataTopic` | `Quote` = `quote.`, `Trade` = `trade.`, `OddLot` = `oddlot.`, `Market` = `market.`, `Room` = `room.`, `Put` = `put.`, `IndexSummary` = `indexsummary.` |
| `DataType` | `Quote` = `quote`, `Trade` = `trade`, `OddLot` = `oddlot`, `Market` = `market`, `Room` = `room`, `Put` = `put`, `IndexSummary` = `indexsummary` |
| `ConnectionState` | `Connected` = `connected`, `Reconnected` = `reconnected`, `Disconnected` = `disconnected`, `Failed` = `failed` |
| `TradingEventKind` | `Order` = `order`, `Portfolio` = `portfolio`, `Unknown` = `unknown` |
| `SubscribeRejectCategory` | `Invalid` = `Invalid`, `DeniedScope` = `Denied (scope)`, `DeniedAccount` = `Denied (account)`, `LimitReached` = `Rejected (subscription limit reached)` |

### 6.1 `Constants` (public)

| Group | Members (value) |
|-------|-----------------|
| Defaults | `DefaultTimeoutMs` (60000), `DefaultMaxRetries` (5), `DefaultRetryDelayMs` (2000), `DefaultRateLimitPerSecond` (10), `DefaultSize` (1000), `DefaultPage` (1), `WsThreadJoinTimeoutMs` (5000), `DefaultOtpPollIntervalMs` (5000), `DefaultOtpPollMaxWaitMs` (60000) |
| URLs | `DefaultApiUrl`, `DefaultStreamingUrl`, `DefaultTradingWsPath`, `DefaultTradingWsUrl`, `TradingApiPathPrefixes` |
| Headers | `HeaderContentType`, `HeaderAccept`, `HeaderAuthorization`, `HeaderRetryAfter`, `HeaderRateLimitLimit`, `HeaderRateLimitRemaining`, `HeaderRateLimitReset`, `HeaderSignature` (`X-Signature`), `HeaderUserAgent`, `DefaultUserAgent`, `ContentTypeJson`, `AuthSchemeBearer` |
| Auth | `SmartOtpPendingStatus` (202), `SmartOtpPendingCode` (401114), `SmartOtpTerminalCodes` (401113, 401115, 401116), `RefreshReauthCodes` (401101-401104, 401106-401108), `TokenExpirySkewMs` (30000), `HttpStatusConflict` (409), `HttpStatusTooManyRequests` (429) |
| REST limits | `RateLimitMaxRetries` (3), `RateLimitDefaultWaitMs` (1000), `RateLimitMaxWaitMs` (30000), `MaxClientRequestIdLength` (20), `MaxBatchOrders` (20), `MaxFcoWindowDays` (31), `CorporateActionsMaxDays` (5), `CorporateActionsPageSizes` (10, 20, 50, 100), `CorporateActionsLanguages` (`vn`, `en`) |
| WebSocket | `WsReconnectMaxDelayMs` (60000), `WsRateLimitBackoffMs` (30000), `WsRateLimitMaxWaitMs` (180000), `WsTokenRefreshLeadMs` (60000), `WsTokenRefreshMaxWaitMs` (86400000 = 24 h), `WsTokenRefreshMinIntervalMs` (30000), `WsServerMaxConnections` (10), `WsMaxFrameBytes` (4000), `WsStableMs` (10000), `WsRouteAck`, `WsRouteError`, `WsRouteListSubscription`, `WsRouteId`, `WsKeyChannel`, `TopicMarketFlag` (`market.flag`) |
| Endpoints | `EpAccessToken`, `EpRefreshToken`, `EpRequestOtp`, `EpDataOhlc`, `EpDataOhlcDownload` (not used by the `DownloadOhlc...` methods), `EpDataIndexList`, `EpDataIndexSummary`, `EpDataSecuritiesByBoard`, `EpDataSecuritiesSummary`, `EpDataMasterData`, `EpDataCorporateActions`, `EpTradingOrder`, `EpTradingOrderBatch`, `EpTradingMaxBuySell`, `EpTradingFcoOrder`, `EpTradingFcoList`, `EpTradingFcoOrderBook`, `EpTradingFcoStatusHistory`, `EpAccountInfo`, `EpAccountBalance`, `EpAccountPpmmr`, `EpPositions`, `EpOrderHistory` |

### 6.2 Exceptions

| Exception | Base | When | Useful members |
|-----------|------|------|----------------|
| `SsiException` | standard `Exception` | Base of all SDK errors | `Code` (server code such as `"401114"`, or HTTP status, or SDK code), `StatusCode`, `ResponseBody` (secrets masked; for `GET data/file` errors only `code` and `msg` / `message`, see 4.2), `Headers` (never `Authorization` or `set-cookie`) |
| `AuthenticationException` | `SsiException` | 401, missing credentials, token problems | |
| `ForbiddenException` | `AuthenticationException` | 403 on REST or the stream WebSocket | default `StatusCode` 403 |
| `SmartOtpPendingException` | `AuthenticationException` | Smart OTP not approved yet | `Code` `401114`, `StatusCode` 202 |
| `SmartOtpRejectedException` | `AuthenticationException` | Smart OTP rejected / not found / foreign (terminal) | |
| `ReauthenticationRequiredException` | `AuthenticationException` | Refresh no longer possible: new OTP needed | |
| `ApiException` | `SsiException` | Other HTTP errors, error `code` in body, odd body | |
| `DuplicateRequestException` | `ApiException` | HTTP 409: id already used | |
| `RateLimitException` | `SsiException` | HTTP 429 | `RetryAfterMs`, `Limit`, `Remaining`, `Reset` |
| `ValidationException` | `SsiException` | Bad input, checked before sending | |
| `WebSocketException` | `SsiException` | WebSocket failures (send, timeout, closed, buffer full) | message ends with `(code N, reason "...")` when the server closed |
| `TradingWsError` | `WebSocketException` | Trading WS error frame or refusal | `Status`, `ErrorCode` (server code, or `SUBSCRIBE_ERROR`, `REJECTED`), `ServerMessage` |

Catch order: `ForbiddenException`, then `ReauthenticationRequiredException` / `SmartOtpPendingException` / `SmartOtpRejectedException`, then `AuthenticationException`; `DuplicateRequestException` before `ApiException`; `TradingWsError` before `WebSocketException`; `SsiException` last.

### 6.3 `ServerErrorCode` (public `int` constants)

| Name | Value | Meaning (taken from the constant name and SDK comments; not confirmed by the server team) |
|------|-------|-------------------------------|
| `CredentialNotLinkedToClient` | 400101 | Credential not linked to the client |
| `TwoFaInfoError` | 400102 | 2FA information error |
| `TwoFaInfoMissing` | 400103 | 2FA information missing |
| `OtpSendFailed` | 400104 | OTP could not be sent (same number as `SymbolRequired`) |
| `SymbolRequired` | 400104 | Symbol required (same number as `OtpSendFailed`) |
| `PushApprovalCreateFailed` | 400171 | Smart OTP push could not be created |
| `OtpVerificationFailed` | 401100 | OTP verification failed |
| `RefreshTokenInvalid` | 401101 | Refresh token invalid (new OTP needed) |
| `RefreshClientMissing` | 401102 | Refresh: client missing (new OTP needed) |
| `RefreshTokenRevokedOrExpired` | 401103 | Refresh token revoked or expired (new OTP needed) |
| `RefreshApiKeyGone` | 401104 | Refresh: API key gone (new OTP needed) |
| `InvalidApiCredential` | 401105 | Invalid API credential (same number as `TokenWithoutOtp`) |
| `TokenWithoutOtp` | 401105 | Token without OTP (same number as `InvalidApiCredential`) |
| `RefreshTokenWrongType` | 401106 | "Invalid token type: expected refresh token" (meaning differs on other APIs) |
| `RefreshTokenMissingJti` | 401107 | "Refresh token missing jti claim" (meaning differs on other APIs) |
| `RefreshTokenMissingKeyId` | 401108 | "Refresh token missing key_id claim" (meaning differs on other APIs) |
| `PushApprovalNotFound` | 401113 | Smart OTP push not found (terminal) |
| `PushApprovalPending` | 401114 | Smart OTP push pending (same number as `SmartOtpPending`) |
| `SmartOtpPending` | 401114 | Same as above |
| `PushApprovalRejected` | 401115 | Smart OTP push rejected (terminal) |
| `PushApprovalForeignTransaction` | 401116 | Smart OTP push of another transaction (terminal) |
| `NoScopeGranted` | 403100 | API key has no scope for this call (`ForbiddenException`) |
| `SignatureMissing` | 401006 | Signature missing |
| `SignatureBodyEmpty` | 401008 | Signed body empty |
| `SignatureMismatch` | 401013 | Signature does not match (same number as `SignatureInvalid`) |
| `SignatureInvalid` | 401013 | Same as above |
| `ModifyPriceAndQuantity` | 400107 | Price and quantity changed in one request |
| `ReplayWindowExceeded` | 400111 | Request outside the replay window |
| `SymbolInvalidCharacters` | 400006 | Symbol has invalid characters |
| `FromAfterTo` | 400202 | `from` after `to` |
| `BoardNotAllowed` | 400208 | Board not allowed |
| `TimeframeNotSupported` | 400210 | Timeframe not supported (1w, 1M) |
| `DateFormatInvalid` | 400213 | Date format invalid |
| `IndexSummaryNeedsOneOf` | 504207 | Index summary request is missing a required filter |
| `SecuritiesInfoNeedsOneOf` | 504208 | Securities info request is missing a required filter |
| `SecuritiesSummaryNeedsSymbolXorIndex` | 504209 | Securities summary needs symbol or index, not both |
| `RequestCancelled` | 499 | Request cancelled |
| `TokenClientIdMismatch` | 500100 | "Token verification failed: client_id mismatch" (on trading APIs: internal error at the trading engine) |
| `TokenScopesClaimMissing` | 500101 | "Token verification failed: scopes claim missing" (on trading APIs: internal error at the order router) |

Some numbers have two names and the meaning of 401106-401108 and 500100/500101 differs between APIs: branch on the number plus the API you called, never on the name alone. `ServerErrorCode.IsKnown(code)` tells whether a number is in this table; an unknown code is never an error by itself.

---

## 7. Streaming and Trading WebSocket behaviour

### 7.1 Close information (both sockets)

- `OnClose` (`Action<CloseInfo>?`) is called once each time the **server** ends the connection: a close frame, or a drop without one (`Code` 1006, `CloseInfo.AbnormalClosure`). A close frame without a status gives `Code` 0.
- Not called for a close you start (`Disconnect`, `DisconnectAsync`, `CloseAsync`, the SDK's own token-refresh reconnect), nor when the server refuses at the handshake (HTTP 403, or a `{"code":403}` frame followed by close 1008): you get the exception instead.
- `Reason` is informational server text, cleaned and cut. **Do not branch on `Reason`**; use `Code`.
- `LastCloseInfo` is null before the first close and after each new `ConnectAsync`, and survives an automatic reconnect.
- An exception thrown by your `OnClose` is caught and logged (type name only).

### 7.2 Stream client (`StreamClient` / `StreamingService`)

- **Channels and topics:** channel `DATA` for market topics, `TRADING` for `order.*` / `portfolio.*`, `HEARTBEAT` for ping. Topic types and limits in 4.6. The server allows 100 subscriptions per connection (each symbol of a list counts once); `Constants.WsServerMaxConnections` records a server connection limit of 10.
- **Subscribe:** fire-and-forget; acks go to `onResponse`. When the server answers `ok` but refused part of the request, the SDK logs one warning with categories and counts only. Outgoing frames above 4000 bytes are split.
- **Reconnect (`Config.AutoReconnect`, default true):** after the server closes or the socket drops, the supervisor waits an exponential backoff from `RetryDelayMs` with jitter (between 50 ms and 60 s; the attempt count resets when the connection had lasted more than 10 s), opens a new socket with a fresh token, re-sends what is still subscribed (at most 100 topics, warning when more were remembered), raises `ConnectionState.Reconnected` and increments `ReconnectCount`. With `AutoReconnect = false` the stream stops after the server closes it.
- **First connect:** up to `Config.MaxRetries` attempts (at least 1) with the same backoff, then `ConnectAsync` throws `WebSocketException`.
- **Refusal frames and handshake statuses** (handled whatever `AutoReconnect` says):
  - 401/403: one forced token refresh and a new attempt; a second refusal stops the stream: `ConnectionState.Failed`, `LastError` = `AuthenticationException` or `ForbiddenException`.
  - 429: wait the server's `retryAfter`, clamped to **at least 30 s and at most 3 minutes** (`WsRateLimitBackoffMs`, `WsRateLimitMaxWaitMs`); the server does not send `retryAfter` today, so the wait is 30 s. A 429 at the handshake also waits 30 s.
  - any other code: normal backoff and reconnect. A refusal frame whose `code` cannot be decoded is treated as transient (one warning, reconnect).
- **Token refresh:** the supervisor re-opens the socket with a fresh token 60 s before the earliest known expiry (`Token.EffectiveExpiresAt`). Each single wait is at most **24 h** (`WsTokenRefreshMaxWaitMs`; a further refresh is waited for in 24 h steps), and two proactive refreshes are at least **30 s** apart (`WsTokenRefreshMinIntervalMs`). An unknown expiry means no proactive refresh. If the refresh token is no longer usable, the stream fails with `ReauthenticationRequiredException`: authenticate again with an OTP and reconnect.
- **No replay:** messages sent while the socket was down are lost. After `reconnected`, fetch a snapshot over REST (order book, positions, balances).
- **Bad frames:** a frame that is not a JSON object, or whose text cannot be decoded, is **dropped** (one warning with its length and the exception type only, never the content); no handler sees it and the connection stays up.
- **Callbacks** run on the receive loop: keep them short and hand work to your own queue. Their exceptions are logged by type name and never stop the stream.

### 7.3 Trading WebSocket (`TradingWsClient` / `TradingWsService`)

- **No reconnect, no resume.** After a drop or a refusal, create a new client with `TradingWs.ConnectAsync`. Commands waiting at that moment fail with `WebSocketException` (with the close code and reason when known).
- **Refusal after the upgrade** (`{"code": 401|403|429|500}`): `ConnectAsync` throws it as `TradingWsError`; later, it fails every waiting command and is kept in `Rejection`, so every following request throws it.
- **Signing:** state-changing methods (`order.place`, `order.amend`, `order.cancel`, `order.batchNew`, `order.batchCancel`, `fco.place`, `fco.cancel`) carry an RSA SHA-256 signature of the exact `params` text. `SignatureEncoding = "auto"` (default) signs in **hex**, like `"hex"`; base64 is used only when you set `"base64"`.
- **Refused signature** (`401006`, `401008`, `401013`): `TradingWsError` is thrown at once. The command is **never resent**, with any encoding, in any mode, so a refusal can never place an order twice. If every signed command is refused, check that `Config.PrivateKey` is the key registered for the API key.
- **One frame per command, no retry:** `RequestAsync` and every `TradingWsService` method send exactly one frame. A timeout (`RequestTimeoutMs`) throws `WebSocketException` "... (not retried)"; the command may still have been executed. Reconcile with `QueryOrderBookAsync` or REST `GetTodayOrdersAsync` before doing anything else.
- **Rate limit:** with `RespectRateLimit`, when the server reports `remaining == 0` the next command waits up to `MaxRateLimitWaitMs`.
- **Keep-alive:** `PING_PONG` every `PingIntervalMs` (30 s by default).
- **`RequestStreamAsync`:** returns every frame carrying the command id (ack and later frames). The command is sent once before the method returns. Enumerate **once** (`await foreach`); a second enumeration throws `InvalidOperationException`. It ends when you leave the loop, cancel, dispose, on an error frame (`TradingWsError`), or when the connection closes (`WebSocketException`). Only the first frame has a timeout. When `StreamBufferSize` frames are queued and you do not read, the stream delivers what it holds then throws `WebSocketException` (frames are never dropped silently; later frames with that id go to `OnEvent`). Cancelling the token releases the registration at once and discards queued frames. Dispose it if you stop early without cancelling.
- **`SubscribeWithAckAsync`, `SubscribeOrderEventsWithAckAsync`, `SubscribePortfolioEventsWithAckAsync`:** wait for the ack and return `SubscribeAckResult`. `Status` is only `ok` or `error`; `error` or an unknown status throws `TradingWsError` (`ErrorCode` `SUBSCRIBE_ERROR`). No ack in time or a close throws `WebSocketException`. A partly refused subscribe is still `ok`: check `Partial` and `Rejected`. `Unparsed = true` means the result is incomplete. Calls run one at a time; the ack has no id, so a late ack after a timeout can be taken by the next subscribe on the same channel: after a timeout, wait and check before subscribing again.
- **Events** (pushed `{channel, topic, data}` frames) arrive on `OnEvent`; read them with `TradingEvent.FromFrame`. Batch `Success = true` only means accepted; the final order state comes as an order event.
- **Bad frames:** a non-JSON frame is dropped with one warning (length only). A frame whose `id` cannot be decoded goes to `OnEvent`. A matching response with undecodable text in `method` or the error fields makes only that call throw `InvalidOperationException`; the reader stays alive.

---

## 8. Safety rules for generated integration code

Follow all of these when you write code that uses this SDK.

1. **Never hard-code secrets.** `ApiKey`, `ApiSecret`, `PrivateKey`, tokens, OTP codes and account numbers come from a secret store or environment variables. If a required value is missing, stop at startup with a clear error (fail fast); never fall back to a default or a sample value. Do not put real values in tests, comments or sample config.
2. **Never log secrets or personal data:** no access/refresh token, OTP, Smart OTP transaction id, `ApiSecret`, `PrivateKey`, signature, request body, account number, `ClientID`/`Username`, or whole model objects. The SDK masks its own logs and exception text; your code must do the same. Log `SsiException.Code`, `StatusCode` and the exception type, not `ResponseBody`. Do not set `Config.LogLevel = "DEBUG"` in production code: DEBUG lines still contain business data such as order contents and balances (see 2.4).
3. **Never auto-retry money-moving calls.** Do not wrap `PlaceOrderAsync`, `PlaceLimitOrderAsync`, `PlaceMarketOrderAsync`, `PlaceAtoOrderAsync`, `PlaceAtcOrderAsync`, `ModifyOrderPriceAsync`, `ModifyOrderPriceByOrderIdAsync`, `ModifyOrderQuantityAsync`, `ModifyOrderQuantityByOrderIdAsync`, `CancelOrderAsync`, `CancelOrderByOrderIdAsync`, `PlaceBatchOrdersAsync`, `CancelBatchOrdersAsync`, `PlaceFcoGtdAsync`, `PlaceFcoStopAsync`, `PlaceFcoStopLimitAsync`, `PlaceFcoTrailingStopAsync`, `PlaceFcoTrailingStopLimitAsync`, `PlaceFcoOcoAsync`, `PlaceFcoBullBearAsync`, `CancelFcoAsync`, or their Trading WS twins (`AmendOrderAsync`, `BatchNewOrdersAsync`, `BatchCancelOrdersAsync`, `CommandAsync`, `RequestAsync`, `RequestStreamAsync`), in a retry loop or a retry policy. The SDK sends them once on purpose. On a timeout, connection error or unknown outcome: query the order book (match on `ClientRequestId`), then let the user decide. Only resend with the **same** `clientRequestId` after confirming the order does not exist; a reused id gives `DuplicateRequestException` (409).
4. **Always set and keep your own `clientRequestId`** (at most 20 characters, unique per order) so the order can be found after an unknown outcome.
5. **Use `decimal` for prices, amounts and ratios** (`0.5m`), never `double` or `float`. Use the `Long` twins for quantities and volumes.
6. **Treat placing, changing or cancelling an order as a user decision.** Generated code should not decide to trade on its own; show the order and ask for explicit confirmation before calling a state-changing method.
7. **Handle the exceptions:** `ValidationException` (fix input; nothing was sent), `ForbiddenException` (missing permission; do not retry), `ReauthenticationRequiredException` (ask for a new OTP), `AuthenticationException`, `RateLimitException` (wait `RetryAfterMs`), `DuplicateRequestException`, `ApiException`, `TradingWsError`, `WebSocketException`. Fail closed: if an authorization or limit check throws, do not proceed.
8. **Use the constant classes** (`OrderSide.Buy`, `OrderType.LO`, `FCOOperator.GreaterOrEqual`) instead of raw strings.
9. **Dates:** FCO create `yyyy/MM/dd HH:mm:ss` (window at most 31 days); FCO list, order book (WS), master data, securities summary, corporate actions: `yyyy/MM/dd`. Format with `CultureInfo.InvariantCulture`.
10. **OHLC downloads:** never print, log, store or build a download link (it holds a file token); never add a host to `Config.DownloadHosts` unless you know it is the server's download host. Do not request `1w` / `1M` candles. `DownloadOhlc1MinuteAsync` / `DownloadOhlc1DayAsync` no longer exist: use the four `DownloadOhlcBy...` / `DownloadOhlcDailyHistoryAsync` methods.
11. **Streaming:** after `reconnected`, re-fetch state over REST; do not assume no events were missed. Do not branch on `CloseInfo.Reason` or on `SubscribeAckResult.Message`.
12. **Least privilege:** request only the API scopes your feature needs; subscribe to one account, not `*`, when you only need one.

---

## 9. Code examples

All values are placeholders. Read real values from your secret store; the environment variable names below are examples, not SDK names.

### 9.1 Configuration with fail-fast secrets, and login

```csharp
using System.Globalization;
using SsiSdk;
using SsiSdk.Models;

static string Require(string name) =>
    Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
        ? value
        : throw new InvalidOperationException($"Missing required setting {name}");

var config = new Config
{
    ClientId = Require("YOUR_CLIENT_ID_VAR"),
    ApiKey = Require("YOUR_API_KEY_VAR"),
    ApiSecret = Require("YOUR_API_SECRET_VAR"),
    PrivateKey = Require("YOUR_PRIVATE_KEY_VAR"), // base64 XML RSA private key; only needed for orders
};

using var auth = new AuthClient(config);

// Market data only: no OTP.
await auth.AuthenticateAsync();

// Trading: OTP entered by the user at runtime (never stored or logged).
// var otp = /* OTP typed by the user */;
// await auth.AuthenticateAsync(otp: otp);

// Smart OTP alternative:
// var request = await auth.RequestOtpTypedAsync();
// await auth.EnsureAuthenticatedAsync(transactionId: request.TransactionId);
```

### 9.2 Market data

```csharp
var data = new DataClient(auth);
await auth.EnsureAuthenticatedAsync();

var bars = await data.MarketData.GetOhlc1DayHistoricalAsync("SSI", "2026/11/02", "2026/11/27");
foreach (var bar in bars)
    Console.WriteLine($"{bar.TradingDate} close={bar.ClosePrice} vol={bar.VolumeLong}");

var master = await data.MarketData.GetMasterDataAsync();
var info = await data.MarketData.GetSecuritiesInfoAsync("SSI");

// Download the 15m Parquet files of a range (whole months; they can hold days outside the range)
List<OhlcFile> files = await data.MarketData.DownloadOhlcByRangeAsync(
    "SSI", Timeframe.Minute15, "2026/09/01", "2026/11/30", "ohlc-data");
foreach (var f in files)
    Console.WriteLine($"{f.Path} {f.SizeBytes} bytes existed={f.AlreadyExisted}");
```

### 9.3 Placing a limit order (no automatic retry)

```csharp
var trading = new TradingClient(auth);
await auth.EnsureAuthenticatedAsync();

var accountNo = Require("YOUR_ACCOUNT_NO_VAR");
var clientRequestId = Guid.NewGuid().ToString("N")[..20]; // keep it: it identifies this order
decimal price = 10_000m; // placeholder; use the same unit as MasterData.RefPrice

try
{
    // Call only after the user confirmed this exact order.
    var placed = await trading.Trading.PlaceLimitOrderAsync(
        accountNo, "SSI", OrderSide.Buy, 100, price, clientRequestId);
    Console.WriteLine($"accepted, status={placed.Status}");
}
catch (ValidationException ex)
{
    Console.WriteLine($"input rejected before sending: {ex.Message}");
}
catch (ForbiddenException)
{
    Console.WriteLine("API key lacks permission for trading");
}
catch (ApiException ex)
{
    Console.WriteLine($"server refused the order: code={ex.Code}");
}
catch (Exception ex) when (ex is TaskCanceledException or HttpRequestException)
{
    // Outcome unknown: do NOT resend. Look the order up by clientRequestId and let the user decide.
    var today = await trading.Portfolio.GetTodayOrdersAsync(accountNo);
    var found = today.Any(o => o.ClientRequestId == clientRequestId);
    Console.WriteLine(found ? "order exists" : "order not found; ask the user before resending");
}
```

### 9.4 Streaming market data and order events

```csharp
using var stream = new StreamClient(auth); // auth must hold an OTP token for order events

stream.Streaming.OnData = msg =>
{
    if (msg is TradeMessage t) Console.WriteLine($"{t.Symbol} {t.Price} x {t.QuantityLong}");
};
stream.Streaming.OnOrder = o => Console.WriteLine($"order {o.OrderId} -> {o.Status}");
stream.OnConnection = e =>
{
    if (e.State == ConnectionState.Reconnected)
    {
        // Missed messages are not replayed: refresh state over REST here.
    }
};
stream.OnClose = info => Console.WriteLine($"server closed the stream: code {info.Code}");

await stream.ConnectAsync();
await stream.Streaming.SubscribeSymbolTradeAsync(new[] { "SSI" });
await stream.Streaming.SubscribeOrderStatusAsync(Require("YOUR_ACCOUNT_NO_VAR"));
await stream.WaitAsync();
if (stream.LastError is { } error) Console.WriteLine($"stream stopped: {error.GetType().Name}");
```

### 9.5 Trading WebSocket

```csharp
await using var ws = await TradingWs.ConnectAsync(auth);
var accountNo = Require("YOUR_ACCOUNT_NO_VAR");

ws.Client.OnEvent = frame =>
{
    try
    {
        if (TradingEvent.FromFrame(frame) is { Kind: TradingEventKind.Order } evt)
            Console.WriteLine("order event received");
    }
    catch (InvalidOperationException) { /* undecodable frame: ignore */ }
};

var ack = await ws.SubscribeOrderEventsWithAckAsync(accountNo);
if (ack.Partial) Console.WriteLine("subscription partly refused");

var book = await ws.QueryOrderBookAsync(accountNo, "2026/12/01", "2026/12/07");

try
{
    // Sent once; never resent on a signature refusal. Call only after user confirmation.
    var placed = await ws.PlaceOrderAsync(accountNo, "SSI", OrderSide.Buy, 100, 10_000m, OrderType.LO,
        clientRequestId: Guid.NewGuid().ToString("N")[..20]);
}
catch (TradingWsError ex)
{
    Console.WriteLine($"refused: status={ex.Status} code={ex.ErrorCode}");
}
catch (WebSocketException)
{
    // Timeout or closed socket: outcome unknown. Reconcile with QueryOrderBookAsync; do not resend blindly.
}
```

---

## 10. Upgrading from 3.3.2, and known limitations

### 10.1 Upgrade notes (3.3.2 to 3.4.2)

- **`DownloadOhlc1MinuteAsync` and `DownloadOhlc1DayAsync` are removed** (no alias; they always threw `NotImplementedException`). Use `DownloadOhlcByDateAsync`, `DownloadOhlcByRangeAsync`, `DownloadOhlcByYearAsync` or `DownloadOhlcDailyHistoryAsync` (they take a destination directory). Added: `OhlcFile`, `OhlcDownloadOptions`, `Config.DownloadHosts`.
- **Rebuild everything that references the SDK.** `PortfolioService.GetEquityPositionsAsync`, `GetOpenDerivativePositionsAsync`, `GetClosedDerivativePositionsAsync`, `GetDerivativePositionsAsync`, `GetTodayOrdersAsync` and `GetHistoricalOrdersAsync` gained optional parameters after `ct`. Source calls still compile; a DLL built against 3.3.2 throws `MissingMethodException` (standard .NET); a method group converted to an old delegate shape fails with CS0123 (use a lambda).
- **`StreamingType.FCOOrder` is now `"fcoEvent"`** (the old value was fcoOrderEvent). It is a `const`: rebuild assemblies that compare against it, and map stored old values yourself. `StreamingType.FromValue` returns null for the old value.
- **GET retry is on by default** (`MaxGetRetries = 3`: 502/503/504, connection errors, timeouts; at most 5 s per wait and 15 s in total). The 3.3.2 behaviour (timeout-only retries with uncapped doubling) cannot be restored; `MaxGetRetries = 0` turns off all GET retries including timeouts. Plan for up to 4 calls plus 15 s of waiting per GET.
- **Trading WS `SignatureEncoding = "auto"` signs in hex only and never falls back** to base64 or resends. Branch on `TradingWsError.ErrorCode`, not on the message text.
- **403 is now `ForbiddenException`** on REST and on the stream WebSocket (still an `AuthenticationException`). The trading WebSocket keeps `TradingWsError` with `Status` 403.
- **Market data fails closed:** a body whose `code` is not 200/204 throws `ApiException` even when it carries rows.
- **Validation moved to the client:** `GetFcoByDateAsync` / `ListFcoAsync` reject a date with a time; `QueryOrderBookAsync` requires both dates; `GetIndexSummaryHistoricalAsync` / `GetBoardSummaryHistoricalAsync` validate `tradingDate`. Date error messages echo at most 32 characters of your input.
- **Topic filters** `a-b-c` are lists (not ranges), at most 100 codes of 1-64 letters/digits/`_`; no list with `@*`; commas rejected.
- **New `[Obsolete]` properties** (warning CS0618, an error with the standard MSBuild setting `TreatWarningsAsErrors`): `MarketIndexSummary.Index`, `MarketIndexSummary.Board`, `SecuritiesInfo.Index`, `SecuritiesSummary.Ceiling`, `SecuritiesSummary.Floor`, `SecuritiesSummary.RefPrice`. Use `MasterData` for ceiling, floor and reference price.
- **Hidden from `ToString()`:** `FCOInfo.ClientID`, `FCOCancelResponse.Username`.
- **Added:** `Config.MaxGetRetries`, `Config.AcceptLanguage`, `ForbiddenException`, `CloseInfo` with `OnClose` / `LastCloseInfo`, `TradingWsClient.RequestStreamAsync` and `TradingWsOptions.StreamBufferSize`, `SubscribeWithAckAsync`, `SubscribeOrderEventsWithAckAsync`, `SubscribePortfolioEventsWithAckAsync`, typed Trading WS batch methods, `Long` twins, `TradingWsResponse.ServerProcessingTime`, `TradingEvent`, `PortfolioMessage.NotifyId` / `ConnectionId`, the `EquityAccountBalance` flags `HasInterestLoan`, `HasOverdueFeeLoan`, `HasAdvanceCashT0`, `HasAdvanceCashT1`, `HasDividend`, six `ServerErrorCode` names (401106-401108, 499, 500100, 500101).
- **Stream supervisor fixes:** 429 wait clamped to 30 s - 3 min; token-refresh waits capped at 24 h per wait and at least 30 s between proactive refreshes; undecodable frames are dropped instead of killing the reader.

### 10.2 Known limitations

- Four `ServerErrorCode` numbers have two names (400104, 401105, 401114, 401013), and 401106-401108 / 500100-500101 mean different things on different APIs.
- Batch limit: SDK default 20, server code default 50, production value not confirmed. Set `MaxBatchOrders` deliberately.
- `SubscribeWithAckAsync`: the ack has no id; a late ack can be taken by the next subscribe on the same channel, and the result depends on the server's ack wording.
- `OnClose` is not called for a `{"code":403}` refusal followed by close 1008; read the exception.
- REST `GetHistoricalOrdersAsync` does not check the date format locally (the server does).
- `Order.OsQuantity` and `OrderStatusMessage.ErrorCode` are always null/empty for server data.
- `int` properties without a `Long` twin (for example `SecuritiesInfo.LotSize`, page counts) are small by nature.
- `ListSubscriptionAsync` can wait until its timeout if the server reply has undecodable text.
- DEBUG log masking is best effort and the log keeps business data: see the known limits in 2.4.
- OHLC file download is not verified against a live server (behaviour comes from the SDK and the FastConnect source code). The SDK does not read Parquet.
- `TradingWsClient` never reconnects; the stream client never replays missed messages.
