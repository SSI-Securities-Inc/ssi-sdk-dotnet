# SSI .NET SDK

.NET SDK cho nền tảng giao dịch chứng khoán SSI FastConnect. Hỗ trợ đầy đủ REST API và WebSocket streaming bất đồng bộ (async) với hiệu năng cao.

[![NuGet version](https://img.shields.io/nuget/v/SSIDeveloper.FastConnect.Sdk?logo=nuget&label=nuget)](https://www.nuget.org/packages/SSIDeveloper.FastConnect.Sdk)
[![NuGet downloads](https://img.shields.io/nuget/dt/SSIDeveloper.FastConnect.Sdk?logo=nuget&label=downloads)](https://www.nuget.org/packages/SSIDeveloper.FastConnect.Sdk)
[![.NET version](https://img.shields.io/badge/.NET-8.0%2B-512BD4?logo=dotnet)](https://github.com/SSI-Securities-Inc/ssi-sdk-dotnet)
[![Release](https://img.shields.io/github/v/release/SSI-Securities-Inc/ssi-sdk-dotnet)](https://github.com/SSI-Securities-Inc/ssi-sdk-dotnet/releases)
[![License](https://img.shields.io/github/license/SSI-Securities-Inc/ssi-sdk-dotnet)](https://github.com/SSI-Securities-Inc/ssi-sdk-dotnet/blob/main/LICENSE)

---

## Mục lục

- [Cài đặt](#cài-đặt)
- [Cấu hình](#cấu-hình)
- [Kiến trúc Client](#kiến-trúc-client)
- [1. Xác thực](#1-xác-thực)
- [2. Tài khoản](#2-tài-khoản)
- [3. Dữ liệu thị trường](#3-dữ-liệu-thị-trường)
- [4. Danh mục đầu tư](#4-danh-mục-đầu-tư)
- [5. Giao dịch](#5-giao-dịch)
- [6. Streaming realtime](#6-streaming-realtime)
- [7. Xử lý lỗi](#7-xử-lý-lỗi)
- [8. Cấu hình nâng cao](#8-cấu-hình-nâng-cao)
- [9. Trading WebSocket](#9-trading-websocket)
- [Thay đổi ở 3.4.2](#thay-đổi-ở-342)
- [Thay đổi lớn ở 3.3.0](#thay-đổi-lớn-ở-330)
- [API Reference](#api-reference)
  - [Enums / Constants](#enums--constants)
  - [Models](#models)

---

## Cài đặt

Cài đặt package thông qua dotnet CLI:
```bash
dotnet add package SSIDeveloper.FastConnect.Sdk
```

Hoặc qua Package Manager Console:
```powershell
Install-Package SSIDeveloper.FastConnect.Sdk
```

---

## Cấu hình

Khởi tạo đối tượng `Config` để cấu hình SDK:

```csharp
using SsiSdk;

var config = new Config
{
    ClientId = "YOUR_CLIENT_ID",
    ApiKey = "YOUR_API_KEY",
    ApiSecret = "YOUR_API_SECRET",
    PrivateKey = "YOUR_PRIVATE_KEY" // Private key dùng để ký lệnh giao dịch
};
```

**Các tùy chọn cấu hình chi tiết:**

| Thuộc tính | Kiểu dữ liệu | Mặc định | Mô tả |
| :--- | :--- | :--- | :--- |
| `ClientId` | `string` | `""` | Client ID xác thực hệ thống |
| `ApiKey` | `string` | `""` | API Key được SSI cấp |
| `ApiSecret` | `string` | `""` | API Secret được SSI cấp |
| `PrivateKey` | `string` | `""` | Private Key cho chữ ký số lệnh giao dịch |
| `ApiUrl` | `string` | `"https://api.ssi.com.vn"` | Base URL của REST API |
| `StreamingUrl` | `string` | `"wss://stream.ssi.com.vn/ws/v3"` | URL kết nối WebSocket streaming |
| `TimeoutMs` | `int` | `60000` | Thời gian timeout của request (mili-giây) |
| `MaxRetries` | `int` | `5` | Số lần thử lại tối đa khi request lỗi (với `GET` còn bị giới hạn bởi `MaxGetRetries`; đặt `MaxRetries = 0` vẫn tắt retry timeout) |
| `RetryDelayMs` | `int` | `2000` | Khoảng thời gian cơ sở giữa các lần retry (mili-giây) |
| `RateLimitPerSecond` | `int` | `10` | Số request tối đa trên giây (0 = không giới hạn) |
| `LogLevel` | `string` | `"INFO"` | Mức độ log (`DEBUG`, `INFO`, `WARN`, `ERROR`) |
| `Proxy` | `string?` | `null` | Cấu hình proxy nếu cần đi qua proxy |
| `TradingApiDomain` | `string` | `"https://api.ssi.com.vn"` | Host (hoặc URL đầy đủ) của REST API giao dịch và tài khoản. Để trống = mặc định. Đọc URL đã chuẩn hoá qua `TradingApiUrl` |
| `TradingWsDomain` | `string` | `"wss://api.ssi.com.vn/ws/v3/trading"` | Host (hoặc URL) của WebSocket giao dịch. Đọc URL đã chuẩn hoá qua `TradingWsUrl` |
| `UserAgent` | `string?` | `null` | User-Agent gửi lên REST và WebSocket. Null/rỗng = User-Agent mặc định của SDK |
| `AutoReconnect` | `bool` | `true` | Tự kết nối lại streaming khi rớt |
| `OtpPollIntervalMs` | `int` | `5000` | Mili-giây giữa các lần poll Smart OTP của `EnsureAuthenticatedAsync(transactionId: ...)` |
| `OtpPollMaxWaitMs` | `int` | `60000` | Tổng số mili-giây chờ user approve Smart OTP |
| `MaxBatchOrders` | `int` | `20` | Số lệnh tối đa trong một request batch (giá trị < 1 trở về 20). 20 là mặc định của SDK; code server mặc định 50 (`OrderConfig.MaxBatchOrderCount`, đặt theo môi trường), giá trị production chưa được xác nhận. Cần cỡ khác thì tự đặt `MaxBatchOrders` |
| `MaxGetRetries` | `int` | `3` | Số lần thử lại request `GET` (0..10, ngoài khoảng thì `ValidationException` khi gán). `0` tắt toàn bộ retry của `GET`, kể cả retry timeout. Xem mục 8 |
| `AcceptLanguage` | `string?` | `null` | Tuỳ chọn: một language tag (`vi`, `en`, `en-US`; chỉ chữ ASCII, số, `-`, tối đa 35 ký tự) gửi thành header `Accept-Language` cho REST. `null`/rỗng = không gửi header. Giá trị khác bị `ValidationException` khi gán. Không áp cho WebSocket |

> **Đã bỏ trong 3.3.0:** `Config.DeviceId`. Mỗi lệnh gửi đi luôn kèm mã máy đọc từ hệ điều hành. `ApiSecret` và `PrivateKey` không bao giờ được ghi vào log hay thông báo lỗi; nên đọc chúng từ vault hoặc biến môi trường thay vì hard-code.

---

## Kiến trúc Client

SDK được thiết kế dạng **modular** với các client chuyên biệt:

| Client | Mô tả | Yêu cầu khởi tạo |
| :--- | :--- | :--- |
| `AuthClient` | Xác thực, lấy OTP, quản lý và tự động làm mới access token. | Cần truyền đối tượng `Config`. |
| `DataClient` | Lấy dữ liệu thị trường (OHLC, chỉ số, thông tin chứng khoán). | Yêu cầu truyền `AuthClient` (không cần OTP). |
| `TradingClient` | Đặt lệnh, xem danh mục đầu tư, truy vấn số dư và vị thế tài khoản. | Yêu cầu truyền `AuthClient` (đã xác thực bằng OTP). |
| `StreamClient` | Kết nối WebSocket realtime để nhận luồng dữ liệu thị trường hoặc sự kiện lệnh. | Yêu cầu truyền `AuthClient` (đã xác thực bằng OTP). |

**Luồng khởi tạo:**

```
Config → AuthClient → AuthenticateAsync(otp) → DataClient / TradingClient / StreamClient
```

`AuthClient` là client gốc — quản lý REST client và token. Các client `DataClient`, `TradingClient`, `StreamClient` đều nhận `AuthClient` làm tham số và chia sẻ chung kết nối HTTP.

**Services được cung cấp bởi mỗi client:**

| Client | Service | Thuộc tính truy cập | Mô tả |
| :--- | :--- | :--- | :--- |
| `AuthClient` | `TokenManager` | `auth.TokenManager` | Xác thực, OTP, refresh token |
| `DataClient` | `MarketDataService` | `data.MarketData` | OHLC, chỉ số, chứng khoán, securities summary |
| `TradingClient` | `TradingService` | `trading.Trading` | Đặt/sửa/huỷ lệnh, sức mua/bán |
| `TradingClient` | `AccountService` | `trading.Account` | Thông tin tài khoản |
| `TradingClient` | `PortfolioService` | `trading.Portfolio` | Số dư, vị thế, sổ lệnh, PPMMR |
| `StreamClient` | `StreamingService` | `stream.Streaming` | Đăng ký nhận/hủy nhận dữ liệu realtime qua WS |

### Ví dụ sử dụng nhanh (Bất đồng bộ)

```csharp
using System;
using System.Threading.Tasks;
using SsiSdk;
using SsiSdk.Models;

class Program
{
    static async Task Main(string[] args)
    {
        var config = new Config
        {
            ClientId = "YOUR_CLIENT_ID",
            ApiKey = "YOUR_API_KEY",
            ApiSecret = "YOUR_API_SECRET",
            PrivateKey = "YOUR_PRIVATE_KEY"
        };

        // 1. Khởi tạo Auth
        using var auth = new AuthClient(config);

        // Xác thực không cần OTP (cho phép gọi Market Data)
        await auth.AuthenticateAsync();

        // 2. Lấy dữ liệu thị trường
        var dataClient = new DataClient(auth);
        var ohlcList = await dataClient.MarketData.GetOhlc1MinuteAsync("SSI");
        foreach (var bar in ohlcList)
        {
            Console.WriteLine($"Date: {bar.TradingDate}, Close: {bar.ClosePrice}");
        }

        // 3. Xác thực bằng OTP để giao dịch
        Console.Write("Nhập mã OTP: ");
        string otp = Console.ReadLine() ?? "";
        await auth.AuthenticateAsync(otp);

        // 4. Đặt lệnh giao dịch & Xem danh mục
        var tradingClient = new TradingClient(auth);
        var orderResponse = await tradingClient.Trading.PlaceLimitOrderAsync(
            accountNo: "0001234567",
            symbol: "SSI",
            side: OrderSide.Buy,
            quantity: 100,
            price: 35200
        );
        Console.WriteLine($"Đặt lệnh thành công. Order ID: {orderResponse.OrderId}");

        // Xem số dư tài khoản cơ sở (Equity)
        var balance = await tradingClient.Portfolio.GetEquityBalanceAsync("0001234567");
        Console.WriteLine($"Số dư tài khoản: {balance?.AccountBalance}");

        // 5. Kết nối WebSocket streaming
        using var streamClient = new StreamClient(auth);
        streamClient.Streaming.SetOnData(msg =>
        {
            if (msg is TradeMessage trade)
            {
                Console.WriteLine($"[Realtime Trade] {trade.Symbol}: Giá {trade.Price}, Khối lượng {trade.Quantity}");
            }
        });

        await streamClient.ConnectAsync();
        // Đăng ký nhận lịch sử khớp lệnh khớp thời gian thực mã SSI
        await streamClient.Streaming.SubscribeSymbolTradeAsync(new[] { "SSI" });

        // Đợi kết nối hoạt động
        await streamClient.WaitAsync();
    }
}
```

---

## 1. Xác thực

Sử dụng `AuthClient` hoặc thông qua `TokenManager` bên trong nó. Các phương thức của `TokenManager` được uỷ quyền (delegate) trực tiếp lên `AuthClient`:

### 1.1. Xác thực không cần OTP (Dùng cho Market Data)
```csharp
Token token = await auth.AuthenticateAsync();
```

### 1.2. Xác thực đầy đủ với OTP (Dùng cho Trading/Streaming)
```csharp
// Xác thực bằng OTP 6 số
Token token = await auth.AuthenticateAsync(otp: "123456");

// Smart OTP: truyền transactionId (lấy từ RequestOtpAsync) thay vì otp —
// chỉ gọi được sau khi user đã bấm approve trên thiết bị.
Token token2 = await auth.AuthenticateAsync(transactionId: "TRANSACTION_ID");
```

`otp` và `transactionId` loại trừ lẫn nhau — chỉ truyền một trong hai.

> **Thay đổi ở 3.3.0:** `AuthenticateAsync` chỉ gọi endpoint token **một lần**, không poll. Nếu Smart OTP chưa được approve, nó ném `SmartOtpPendingException`. Muốn SDK tự poll, dùng `EnsureAuthenticatedAsync(transactionId: ...)` (mục 1.5). Smart OTP bị từ chối ném `SmartOtpRejectedException`.

### 1.3. Yêu cầu gửi mã OTP về điện thoại/email
```csharp
JsonElement result = await auth.RequestOtpAsync();

// Dạng có kiểu: TransactionId chỉ có với Smart OTP
OtpResponse otpInfo = await auth.RequestOtpTypedAsync();
```

**Tài khoản đã kích hoạt Smart OTP có 2 cách để xác thực:**

1. **Approve trên app** — gọi `RequestOtpAsync()` để bắn yêu cầu lên thiết bị,
   lấy `transactionId`, rồi dùng `EnsureAuthenticatedAsync(transactionId: transactionId)` để
   SDK tự poll cho đến khi user bấm approve.
2. **Lấy mã trực tiếp trên app** — mở app Smart OTP, đọc mã hiển thị sẵn, rồi
   điền thẳng mã đó vào `EnsureAuthenticatedAsync(otp: "123456")` (hoặc `AuthenticateAsync(otp: "123456")`)
   — **không cần** gọi `RequestOtpAsync()` trước.

### 1.4. Làm mới Token thủ công
```csharp
Token token = await auth.RefreshAsync();
```

### 1.5. Đảm bảo tự động xác thực và làm mới Token
```csharp
// 1) Refresh nếu có refresh token còn dùng được — không cần otp/transactionId
string accessToken1 = await auth.EnsureAuthenticatedAsync();

// 2) OTP thường (SMS/email) hoặc mã Smart OTP lấy trực tiếp trên app
string accessToken2 = await auth.EnsureAuthenticatedAsync(otp: "123456");

// 3) Smart OTP dạng push-approval (truyền transactionId lấy từ RequestOtpAsync)
var otpResult = await auth.RequestOtpAsync();
string transactionId = otpResult.GetProperty("data").GetProperty("transactionId").GetString()!;
string accessToken3 = await auth.EnsureAuthenticatedAsync(
    transactionId: transactionId,
    pollIntervalMs: 5000,
    pollMaxRetries: 6
);
```

### 1.6. Kiểm tra trạng thái token
```csharp
Token? currentToken = auth.TokenManager.Token;
string accessToken = auth.AccessToken;
bool isExpired = auth.TokenManager.IsTokenExpired;
bool hasRefreshToken = auth.TokenManager.HasRefreshToken;
bool isRefreshTokenExpired = auth.TokenManager.IsRefreshTokenExpired;
```

Token hết hạn sớm 30 giây so với thời điểm server báo; token không rõ hạn (`ExpiresAt <= 0`) được coi là đã hết hạn. Khi phiên không thể làm mới, `EnsureAuthenticatedAsync` ném `ReauthenticationRequiredException` — lúc đó cần đăng nhập lại bằng OTP. Nhiều lời gọi refresh đồng thời chỉ tạo một request lên server.

---

## 2. Tài khoản

Sử dụng `AccountService` thông qua `TradingClient.Account` để lấy danh sách tài khoản liên kết:

```csharp
var trading = new TradingClient(auth);
List<Account> accounts = await trading.Account.GetAccountInfoAsync();

foreach (var acc in accounts)
{
    Console.WriteLine($"Tài khoản: {acc.AccountNo}, Loại: {acc.AccountType}");
}
```

---

## 3. Dữ liệu thị trường

Truy cập qua `data.MarketData` (client `DataClient`).

> **Lưu ý:** `DataClient` chỉ yêu cầu xác thực cơ bản `auth.AuthenticateAsync()` (không cần OTP).

### Tổng quan các phương thức

| Nhóm | Phương thức | Mô tả |
| :--- | :--- | :--- |
| **OHLC trong ngày** | `GetOhlc1MinuteAsync(symbol)` | Nến 1 phút trong ngày |
| | `GetOhlc3MinuteAsync(symbol)` | Nến 3 phút trong ngày |
| | `GetOhlc5MinuteAsync(symbol)` | Nến 5 phút trong ngày |
| | `GetOhlc15MinuteAsync(symbol)` | Nến 15 phút trong ngày |
| | `GetOhlc1HourAsync(symbol)` | Nến 1 giờ trong ngày |
| **OHLC lịch sử** | `GetOhlc1MinuteHistoricalAsync(symbol, fromDate, toDate, page, size)` | Nến 1 phút lịch sử |
| | `GetOhlc3MinuteHistoricalAsync(...)` | Nến 3 phút lịch sử |
| | `GetOhlc5MinuteHistoricalAsync(...)` | Nến 5 phút lịch sử |
| | `GetOhlc15MinuteHistoricalAsync(...)` | Nến 15 phút lịch sử |
| | `GetOhlc1HourHistoricalAsync(...)` | Nến 1 giờ lịch sử |
| | `GetOhlc1DayHistoricalAsync(...)` | Nến 1 ngày lịch sử |
| | `GetOhlc1WeekHistoricalAsync(...)` | **Ném `ValidationException`** — server từ chối khung 1w (lỗi 400210) |
| | `GetOhlc1MonthHistoricalAsync(...)` | **Ném `ValidationException`** — server từ chối khung 1M (lỗi 400210) |
| **OHLC nhiều trang** | `IterOhlcAsync(...)` | `IAsyncEnumerable<OhlcData>` đi qua mọi trang |
| | `GetOhlcAllAsync(...)` | Gom mọi trang vào một `List<OhlcData>` |
| **Tải OHLC** | `DownloadOhlc1MinuteAsync` / `DownloadOhlc1DayAsync` | **Ném `NotImplementedException`** — SDK chưa hỗ trợ; server có `GET data/file` và `GET data/download`, SDK chưa có hàm cho chúng. `DownloadData` đã bị gỡ |
| **Chỉ số (Index)** | `GetIndexesAsync()` | Danh sách tất cả chỉ số |
| | `GetIndexesByBoardAsync(board)` | Chỉ số theo sàn (HOSE, HNX, UPCOM) |
| **Tổng hợp chỉ số** | `GetIndexSummaryAsync(index)` | Summary chỉ số hiện tại |
| | `GetIndexSummaryHistoricalAsync(index, tradingDate)` | Summary chỉ số lịch sử (`tradingDate` phải là ngày thật dạng `yyyy/MM/dd`, sai thì `ValidationException` trước khi gọi mạng; áp dụng cả `GetBoardSummaryHistoricalAsync`) |
| | `GetBoardSummaryAsync(board)` | Summary sàn hiện tại |
| | `GetBoardSummaryHistoricalAsync(board, tradingDate)` | Summary sàn lịch sử |
| **Chứng khoán** | `GetSecuritiesInfoAsync(symbol)` | Thông tin chi tiết một mã |
| | `GetSecuritiesInfoByIndexAsync(index)` | Lấy mã chứng khoán theo chỉ số |
| | `GetSecuritiesInfoByBoardAsync(board)` | Lấy mã chứng khoán theo sàn |
| **Tổng hợp mã** | `GetSecuritiesSummaryAsync(symbol)` | Tổng hợp thông tin giao dịch mã hiện tại |
| | `GetSecuritiesSummaryHistoricalAsync(symbol, fromDate, toDate)` | Tổng hợp giao dịch mã lịch sử |
| | `GetSecuritiesSummaryByIndexAsync(index)` | Tổng hợp mã theo chỉ số |
| | `GetSecuritiesSummaryByIndexHistoricalAsync(index, fromDate, toDate)` | Tổng hợp mã theo chỉ số lịch sử |
| **Corporate Actions** | `GetCorporateActionsAsync(symbol = null, language = "vn")` | Sự kiện quyền (cổ tức, thưởng, phát hành...) hôm nay |
| | `GetCorporateActionsHistoricalAsync(fromDate, toDate, symbol = null, language = "vn")` | Sự kiện quyền trong khoảng ngày (tối đa 5 ngày) |

### 3.1. Dữ liệu OHLC (Nến giao dịch)

Nhận dữ liệu nến cho phiên hiện tại hoặc dữ liệu lịch sử có phân trang (`page`, `size`).

```csharp
// OHLC 1 phút trong ngày
List<OhlcData> ohlcToday = await data.MarketData.GetOhlc1MinuteAsync("SSI");

// OHLC 1 ngày lịch sử
List<OhlcData> ohlcHistory = await data.MarketData.GetOhlc1DayHistoricalAsync(
    symbol: "SSI",
    fromDate: "2026/06/01",
    toDate: "2026/06/30",
    page: 1,
    size: 100
);

// Lấy toàn bộ các trang
await foreach (OhlcData bar in data.MarketData.IterOhlcAsync("SSI", Timeframe.Day1, "2026/06/01", "2026/06/30"))
    Console.WriteLine($"{bar.TradingDate} {bar.ClosePrice}");
```

- `fromDate` / `toDate` chỉ có ngày sẽ được bổ sung thành `00:00:00` / `23:59:59` (server trả 400213 nếu thiếu giờ).
- Với nến phút/giờ, `toDate` ở tương lai sẽ bị cắt về cuối ngày hôm nay.
- `page` / `size` < 1 bị từ chối ngay tại SDK (`ValidationException`).
- Mọi giá, khối lượng, giá trị trong model là `decimal`.

### 3.2. Danh sách chỉ số thị trường
```csharp
// Lấy tất cả chỉ số
List<MarketIndexes> indices = await data.MarketData.GetIndexesAsync();

// Lấy theo sàn
List<MarketIndexes> hoseIndices = await data.MarketData.GetIndexesByBoardAsync(Board.HOSE);
```

### 3.3. Tổng hợp chỉ số (Index Summary)
```csharp
// Summary hiện tại
MarketIndexSummary? summary = await data.MarketData.GetIndexSummaryAsync("VNINDEX");

// Summary lịch sử
MarketIndexSummary? histSummary = await data.MarketData.GetIndexSummaryHistoricalAsync("VNINDEX", "2026/06/15");
```

### 3.4. Thông tin chứng khoán
```csharp
// Thông tin mã SSI
SecuritiesInfo? info = await data.MarketData.GetSecuritiesInfoAsync("SSI");

// Danh sách mã trong rổ VN30
List<SecuritiesInfo> vn30Stocks = await data.MarketData.GetSecuritiesInfoByIndexAsync("VN30");
```

### 3.5. Master Data (giá trần/sàn/tham chiếu)

SDK tự động phân trang để lấy đầy đủ tất cả các mã:

```csharp
// Hôm nay
List<MasterData> masterData = await data.MarketData.GetMasterDataAsync();

// Khoảng ngày tự chọn
List<MasterData> masterHist = await data.MarketData.GetMasterDataHistoricalAsync("2026/08/05", "2026/08/06");

foreach (var item in masterData)
{
    Console.WriteLine($"{item.Board} {item.Symbol}: trần={item.Ceiling} sàn={item.Floor} TC={item.RefPrice}");
}
```

### 3.6. Corporate Actions (sự kiện quyền)

`GET /api/v3/data/corporateActions`. SDK tự gọi hết các trang (pageSize 100). Hai method tách theo thời điểm:

```csharp
// Hôm nay (mọi mã, hoặc 1 mã)
List<CorporateAction> today = await data.MarketData.GetCorporateActionsAsync();
List<CorporateAction> gda = await data.MarketData.GetCorporateActionsAsync("GDA", "en");

// Quá khứ: khoảng ngày tối đa 5 ngày
List<CorporateAction> past = await data.MarketData.GetCorporateActionsHistoricalAsync(
    "2026/10/08", "2026/10/12",
    symbol: null,      // null = tất cả mã
    language: "vn");   // "vn" (mặc định) hoặc "en"

foreach (var e in past)
{
    Console.WriteLine($"{e.Symbol} {e.EventTitle} {e.ExrightDate} {e.RecordDate} {e.IssueDate} {e.Exchange} {e.Ratio}");
}
```

**Trả về:** `List<CorporateAction>` — `Symbol`, `EventTitle`, `ExrightDate`, `RecordDate`, `IssueDate`, `Exchange`, `Ratio`.
Tất cả là `string` đúng như server trả (ngày `YYYY/MM/DD`, `Ratio` không ép kiểu); sự kiện mới công bố có thể có `ExrightDate` / `Ratio` rỗng `""`.
SDK kiểm tra trước khi gọi: ngày đúng `YYYY/MM/DD`, `from <= to`, khoảng tối đa 5 ngày, `symbol` chữ-số tối đa 20 ký tự, `language` là `vn`/`en`
(sai thì `ValidationException`, không gọi mạng).

---

## 4. Danh mục đầu tư

Sử dụng `PortfolioService` thông qua `TradingClient.Portfolio` để quản lý tài sản, số dư và vị thế:

### Tổng quan các phương thức

| Nhóm | Phương thức | Kiểu trả về |
| :--- | :--- | :--- |
| **Số dư** | `GetEquityBalanceAsync(accountNo)` | `Task<EquityAccountBalance?>` |
| | `GetDerivativeBalanceAsync(accountNo)` | `Task<DerivativeAccountBalance?>` |
| **Vị thế** | `GetEquityPositionsAsync(accountNo)` | `Task<List<EquityPosition>?>` (null khi không có vị thế) |
| | `GetDerivativePositionsAsync(accountNo)` | `Task<AllDerivativePosition?>` (Bao gồm cả Open và Closed; null khi không có) |
| | `GetOpenDerivativePositionsAsync(accountNo)` | `Task<List<DerivativePosition>>` |
| | `GetClosedDerivativePositionsAsync(accountNo)` | `Task<List<DerivativePosition>>` |
| **Sổ lệnh** | `GetTodayOrdersAsync(accountNo)` | `Task<List<Order>>` |
| | `GetHistoricalOrdersAsync(accountNo, fromDate, toDate)` | `Task<List<Order>>` |
| **Sức mua (PPMMR)** | `GetEquityPpmmrAsync(accountNo)` | `Task<EquityPPMMR?>` |
| | `GetDerivativePpmmrAsync(accountNo)` | `Task<DerivativePPMMR?>` |

Tham số tuỳ chọn thêm ở 3.4.2 (đặt sau `ct`, nên lời gọi cũ vẫn biên dịch; code tham chiếu DLL cũ đã build sẵn phải biên dịch lại): bốn hàm vị thế nhận `querySummary` (mặc định `true`); `GetTodayOrdersAsync` / `GetHistoricalOrdersAsync` nhận `symbol` và `orderStatus` (không gửi khi null hoặc trắng). Các giá trị này truyền thẳng cho server, SDK không diễn giải `querySummary = false`. `GetHistoricalOrdersAsync` luôn cần cả `fromDate` và `toDate`; định dạng do server kiểm. `Order.OsQuantity` luôn null với dữ liệu server (server không gửi `osQuantity` ở sổ lệnh REST).

`EquityAccountBalance` có thêm 5 cờ `HasInterestLoan`, `HasOverdueFeeLoan`, `HasAdvanceCashT0`, `HasAdvanceCashT1`, `HasDividend`. Với tài khoản cổ phiếu, server hiện gửi `interestLoan`, `overdueFeeLoan`, `advancedCashT0`, `advancedCashT1`, `dividend` là `null` (hoặc bỏ qua) nên thuộc tính số đọc ra `0`, giống một số `0` thật. Cờ chỉ `true` khi response có số: dùng nó để phân biệt "0" với "server không gửi".

### 4.1. Số dư tài khoản
```csharp
// Số dư tài khoản cơ sở
EquityAccountBalance? eqBalance = await trading.Portfolio.GetEquityBalanceAsync("0001234567");
Console.WriteLine($"Số dư tài khoản: {eqBalance?.AccountBalance}");

// Số dư tài khoản phái sinh
DerivativeAccountBalance? derBalance = await trading.Portfolio.GetDerivativeBalanceAsync("0001234568");
Console.WriteLine($"Số dư tài khoản phái sinh: {derBalance?.AccountBalance}");
```

### 4.2. Vị thế nắm giữ (Positions)
```csharp
// Vị thế chứng khoán cơ sở
List<EquityPosition>? positions = await trading.Portfolio.GetEquityPositionsAsync("0001234567");

// Chỉ vị thế mở phái sinh
List<DerivativePosition> openDerPositions = await trading.Portfolio.GetOpenDerivativePositionsAsync("0001234568");
```

### 4.3. Truy vấn sổ lệnh
```csharp
// Lệnh trong ngày
List<Order> todayOrders = await trading.Portfolio.GetTodayOrdersAsync("0001234567");

// Lệnh lịch sử
List<Order> historicalOrders = await trading.Portfolio.GetHistoricalOrdersAsync("0001234567", "2026/06/01", "2026/06/30");
```

---

## 5. Giao dịch

Truy cập thông qua `TradingService` tại `TradingClient.Trading`. Các lệnh gửi đi sẽ được tự động ký số bằng thuộc tính `PrivateKey` đã được cấu hình trong `Config`.

### Tổng quan các phương thức

| Nhóm | Phương thức | Kiểu trả về |
| :--- | :--- | :--- |
| **Đặt lệnh** | `PlaceOrderAsync(accountNo, symbol, side, quantity, price, orderType, clientRequestId?)` | `Task<PlaceOrderResponse>` |
| | `PlaceLimitOrderAsync(accountNo, symbol, side, quantity, price)` | `Task<PlaceOrderResponse>` |
| | `PlaceMarketOrderAsync(accountNo, symbol, side, quantity)` | `Task<PlaceOrderResponse>` |
| | `PlaceAtoOrderAsync(accountNo, symbol, side, quantity)` | `Task<PlaceOrderResponse>` |
| | `PlaceAtcOrderAsync(accountNo, symbol, side, quantity)` | `Task<PlaceOrderResponse>` |
| **Sửa lệnh** | `ModifyOrderPriceAsync(accountNo, clientRequestId, price)` | `Task<ModifyOrderResponse>` |
| | `ModifyOrderPriceByOrderIdAsync(accountNo, orderId, price)` | `Task<ModifyOrderResponse>` |
| | `ModifyOrderQuantityAsync(accountNo, clientRequestId, quantity)` | `Task<ModifyOrderResponse>` |
| | `ModifyOrderQuantityByOrderIdAsync(accountNo, orderId, quantity)` | `Task<ModifyOrderResponse>` |
| **Huỷ lệnh** | `CancelOrderAsync(accountNo, clientRequestId)` | `Task<CancelOrderResponse>` |
| | `CancelOrderByOrderIdAsync(accountNo, orderId)` | `Task<CancelOrderResponse>` |
| **Lệnh batch** | `PlaceBatchOrdersAsync(orders)` | `Task<BatchOrderResponse>` |
| | `CancelBatchOrdersAsync(orders)` | `Task<BatchOrderResponse>` |
| **Sức mua tối đa**| `GetMaxBuySellAsync(accountNo, symbol, price)` | `Task<MaxBuySellResponse>` |
| | `GetMaxBuySellAtMarketPriceAsync(accountNo, symbol)` | `Task<MaxBuySellResponse>` |

### 5.1. Đặt lệnh mới
```csharp
// Đặt lệnh giới hạn (LO)
PlaceOrderResponse limitOrder = await trading.Trading.PlaceLimitOrderAsync(
    accountNo: "0001234567",
    symbol: "SSI",
    side: OrderSide.Buy,
    quantity: 100,
    price: 35000
);

// Đặt lệnh thị trường (MTL)
PlaceOrderResponse marketOrder = await trading.Trading.PlaceMarketOrderAsync(
    accountNo: "0001234567",
    symbol: "SSI",
    side: OrderSide.Sell,
    quantity: 100
);
```

Giá lệnh là `decimal` (không dùng `double`). Lệnh ATO/ATC/MTL/MP gửi giá `"0"`; lệnh LO thiếu giá bị từ chối ngay tại SDK.

**Idempotency:** `clientRequestId` là khoá chống trùng lệnh, SDK tự sinh khi bạn không truyền. Khi retry một lệnh sau lỗi mạng, hãy truyền lại **đúng** `clientRequestId` cũ để server nhận ra lệnh trùng (`DuplicateRequestException`). SDK chỉ tự retry request `GET`; `POST`/`PUT`/`DELETE` (đặt, sửa, huỷ lệnh, FCO, OTP) chỉ gửi đúng một lần.

### 5.1.1. Lệnh batch

Đặt hoặc huỷ nhiều lệnh trong một request, ký trên toàn bộ body. Tối đa `Config.MaxBatchOrders` lệnh (mặc định 20 là mặc định của SDK; code server mặc định 50, đặt theo môi trường, giá trị production chưa xác nhận); chỉ cần một lệnh sai là cả batch bị từ chối trước khi gửi. Bản batch qua Trading WebSocket (`PlaceBatchOrdersAsync` / `CancelBatchOrdersAsync` của `TradingWsService`) xem mục 9.

```csharp
BatchOrderResponse placed = await trading.Trading.PlaceBatchOrdersAsync(new[]
{
    new BatchPlaceOrderItem("0001234567", "SSI", OrderSide.Buy, 100, 35000m, OrderType.LO),
    new BatchPlaceOrderItem("0001234567", "FPT", OrderSide.Buy, 200, 120000m, OrderType.LO),
});
foreach (var r in placed.Results)
    Console.WriteLine($"{r.ClientRequestId}: {(r.Success ? r.OrderId : r.ErrorMessage)}");

BatchOrderResponse cancelled = await trading.Trading.CancelBatchOrdersAsync(new[]
{
    new BatchCancelOrderItem("0001234567", OrderId: "exchange-order-id"),
});
```

### 5.2. Sửa lệnh
*Lưu ý: Bạn chỉ được sửa đổi hoặc giá, hoặc khối lượng của lệnh cũ trong một thời điểm.*
```csharp
// Sửa giá lệnh theo Client Request ID
ModifyOrderResponse modPrice = await trading.Trading.ModifyOrderPriceAsync(
    accountNo: "0001234567",
    clientRequestId: "orig-client-req-id",
    price: 35100
);

// Sửa khối lượng lệnh theo Order ID của sàn
ModifyOrderResponse modQty = await trading.Trading.ModifyOrderQuantityByOrderIdAsync(
    accountNo: "0001234567",
    orderId: "exchange-order-id",
    quantity: 200
);
```

### 5.3. Huỷ lệnh
```csharp
// Huỷ lệnh bằng Client Request ID
CancelOrderResponse cancelResponse = await trading.Trading.CancelOrderAsync(
    accountNo: "0001234567",
    clientRequestId: "orig-client-req-id"
);
```

### 5.4. Sức mua/bán tối đa
```csharp
MaxBuySellResponse maxInfo = await trading.Trading.GetMaxBuySellAsync("0001234567", "SSI", 35000);
Console.WriteLine($"Khối lượng mua tối đa: {maxInfo.MaxBuyQuantity}");
```

### 5.5. Lệnh điều kiện (Flexible Conditional Orders - FCO)

SDK hỗ trợ 7 loại lệnh điều kiện linh hoạt FCO, tra cứu danh sách lệnh FCO, nhật ký sổ lệnh FCO và hủy lệnh FCO:

```csharp
using SsiSdk;
using SsiSdk.Internal;

string accountNo = "1234561";
string fromDate = IdGenerator.BeginningOfDay(); // "YYYY/MM/DD 00:00:00"
string toDate = IdGenerator.EndOfDay();         // "YYYY/MM/DD 23:59:59"

// 1. Đặt lệnh GTD (Good Till Date)
var gtd = await trading.Trading.PlaceFcoGtdAsync(
    accountNo, "SSI", OrderSide.Buy, 100, 25000m, 0.5m, fromDate, toDate
);

// 2. Đặt lệnh Stop Market
var stop = await trading.Trading.PlaceFcoStopAsync(
    accountNo, "SSI", OrderSide.Sell, 100, 24000m, FCOOperator.LesserOrEqual, fromDate, toDate
);

// 3. Đặt lệnh Stop Limit
var stopLimit = await trading.Trading.PlaceFcoStopLimitAsync(
    accountNo, "SSI", OrderSide.Buy, 100, 25500m, 0.5m, 25000m, FCOOperator.GreaterOrEqual, fromDate, toDate
);

// 4. Đặt lệnh Trailing Stop
var trailing = await trading.Trading.PlaceFcoTrailingStopAsync(
    accountNo, "SSI", OrderSide.Buy, 100, 26000m, 1000m, fromDate, toDate
);

// 5. Đặt lệnh Trailing Stop Limit
var trailingLimit = await trading.Trading.PlaceFcoTrailingStopLimitAsync(
    accountNo, "SSI", OrderSide.Buy, 100, 26000m, 1000m, 0.5m, fromDate, toDate
);

// 6. Đặt lệnh OCO (One-Cancels-the-Other)
var oco = await trading.Trading.PlaceFcoOcoAsync(
    accountNo, "SSI", OrderSide.Sell, 100, 30000m, 24000m, OrderType.MTL, OrderType.MTL, 0.5m, 0.5m, fromDate, toDate
);

// 7. Đặt lệnh Bull Bear
var bullBear = await trading.Trading.PlaceFcoBullBearAsync(
    accountNo, "SSI", OrderSide.Buy, 1000, 100.5m, 0.5m, 30m, 20m, 30m, 10m, 0.1m, 0m, fromDate, toDate
);

// 8. Tra cứu danh sách lệnh FCO (pageIndex/pageSize là int?, null = mặc định của server)
var fcoList = await trading.Trading.GetFcoByAccountNoAsync(accountNo, 1, 10);

// 9. Lịch sử trạng thái của một lệnh FCO
var history = await trading.Trading.GetFcoStatusHistoryAsync(gtd.FCOID);

// 10. Hủy lệnh FCO
var cancelRes = await trading.Trading.CancelFcoAsync(gtd.FCOID);
```

Lưu ý FCO ở 3.3.0:
- Giá FCO có kiểu `FcoPrice`: truyền `decimal` hoặc từ khoá thị trường (`"MTL"`, `"ATO"`, `"ATC"`, `"MP"` — gửi đi dưới dạng giá `"0"`).
- Ngày phải theo dạng `yyyy/MM/dd HH:mm:ss`, `fromDate <= toDate`, khoảng không quá 31 ngày.
- Mọi `PlaceFco*Async` và `CancelFcoAsync` nhận thêm tham số `code` (OTP) tuỳ chọn.
- `GetFcoByStatusAsync` có hai overload: một trạng thái (`string`) hoặc nhiều trạng thái (`IReadOnlyCollection<string>`). `GetFcoByDateAsync` nhận cặp `fromDate`/`toDate`.

| Method | Mô tả |
| :--- | :--- |
| `PlaceFcoGtdAsync(...)` | Đặt lệnh GTD (Good Till Date) |
| `PlaceFcoStopAsync(...)` | Đặt lệnh Stop Market |
| `PlaceFcoStopLimitAsync(...)` | Đặt lệnh Stop Limit |
| `PlaceFcoTrailingStopAsync(...)` | Đặt lệnh Trailing Stop Market |
| `PlaceFcoTrailingStopLimitAsync(...)` | Đặt lệnh Trailing Stop Limit |
| `PlaceFcoOcoAsync(...)` | Đặt lệnh OCO (One Cancels the Other) |
| `PlaceFcoBullBearAsync(...)` | Đặt lệnh Bull Bear |
| `CancelFcoAsync(fcoId)` | Hủy lệnh FCO theo `fcoId` |
| `GetFcoByAccountNoAsync(...)` | Tra cứu danh sách FCO theo tài khoản |
| `GetFcoBySymbolAsync(...)` | Tra cứu FCO lọc theo mã chứng khoán |
| `GetFcoByStatusAsync(...)` | Tra cứu FCO lọc theo trạng thái |
| `GetFcoByDateAsync(...)` | Tra cứu FCO lọc theo khoảng ngày (chỉ nhận ngày `yyyy/MM/dd`; `from`/`to` có giờ thì `ValidationException` trước khi gọi mạng, `null` = không lọc; tạo FCO vẫn cần `yyyy/MM/dd HH:mm:ss`) |
| `GetFcoByIdAsync(...)` | Lấy thông tin 1 lệnh FCO theo ID |
| `GetFcoOrderBookAsync(...)` | Lấy lịch sử thực thi (Order Book) của FCO |
| `GetFcoStatusHistoryAsync(fcoId)` | Lấy lịch sử đổi trạng thái của FCO |


---

## 6. Streaming realtime

Sử dụng `StreamClient` để đăng ký kết nối và nhận luồng dữ liệu cập nhật từ WebSocket (Live Market Data & Order Event).

### Tổng quan các phương thức và Callbacks

| Nhóm | Phương thức | Mô tả |
| :--- | :--- | :--- |
| **Kết nối** | `ConnectAsync()` | Thiết lập kết nối WebSocket |
| | `Disconnect()` | Ngắt kết nối và đóng loop |
| | `WaitAsync(timeoutMs)` | Giữ thread chạy liên tục để đợi nhận dữ liệu |
| **Heartbeat** | `PingAsync(intervalMs)` | Ping để kiểm tra và duy trì kết nối |
| | `StopPingLoop()` | Dừng ping loop tự động |
| **Đăng ký mã** | `SubscribeSymbolAsync(symbols)` | Đăng ký nhận toàn bộ (Trade, Quote, Room) cho danh sách mã |
| | `SubscribeSymbolTradeAsync(symbols)` | Chỉ đăng ký khớp lệnh realtime |
| | `SubscribeSymbolQuoteAsync(symbols)` | Chỉ đăng ký bảng giá (Best Bid/Ask) realtime |
| | `SubscribeSymbolRoomAsync(symbols)` | Chỉ đăng ký Room nước ngoài |
| | `SubscribeSymbolPutThroughAsync(symbols)`| Chỉ đăng ký lệnh thỏa thuận |
| | `SubscribeSymbolOddLotAsync(symbols)` | Chỉ đăng ký lô lẻ |
| | `SubscribeSymbolOhlcvAsync(symbols, interval)` | Đăng ký nến realtime theo timeframe |
| **Đăng ký sàn/chỉ số**| `SubscribeBoardAsync(boards)` | Đăng ký nhận toàn bộ dữ liệu theo sàn (gửi `trade.<sàn>@*`, `quote.<sàn>@*`, `room.<sàn>@*`) |
| | `SubscribeIndexAsync(indices)` | Đăng ký nhận toàn bộ dữ liệu theo chỉ số (gửi `trade.<chỉ số>@*`, `quote.<chỉ số>@*`, `room.<chỉ số>@*`) |
| **Đăng ký tài khoản**| `SubscribeOrderStatusAsync(accountNo)` | Lắng nghe sự kiện lệnh (đặt, sửa, khớp, hủy) |
| | `SubscribePortfolioAsync(accountNo)` | Lắng nghe sự kiện thay đổi tài sản/danh mục |
| | `SubscribeFcoOrderStatusAsync(accountNo)` | Lắng nghe sự kiện lệnh FCO |
| **Thị trường / chỉ số** | `SubscribeMarketAsync(symbols)`, `SubscribeMarketFlagAsync()` | Master data và cờ phiên |
| | `SubscribeIndexTradeAsync(indices, interval?)`, `SubscribeIndexSummaryAsync(indices)` | Tick chỉ số và tổng hợp chỉ số |
| **Huỷ đăng ký** | `Unsubscribe...Async(...)` tương ứng từng hàm Subscribe | Gồm cả `UnsubscribeOrderStatusAsync`, `UnsubscribePortfolioAsync` |
| | `UnsubscribeAllAsync()` | Huỷ mọi đăng ký và xoá sổ đăng ký dùng để resubscribe |
| **Trạng thái** | `ListSubscriptionAsync(timeoutMs)` | Các topic server đang giữ cho kết nối này |
| | `IsConnected`, `ReconnectCount`, `LastError` | Trạng thái kết nối |

#### Callbacks hỗ trợ cấu hình qua `stream.Streaming`:
- `SetOnData(Action<object> callback)`: Nhận các thông báo dữ liệu thị trường đã phân tích (như `TradeMessage`, `QuoteMessage`, `IntervalMessage`, v.v.)
- `SetOnTrading(Action<object> callback)`: Nhận thông báo sự kiện giao dịch tài khoản (`OrderStatusMessage` hoặc `PortfolioMessage`).
- `SetOnHeartbeat(Action<HeartbeatMessage> callback)`: Nhận sự kiện phản hồi Ping/Pong duy trì kết nối.

Callback có kiểu cụ thể (gán trực tiếp thuộc tính; `OnData`/`OnTrading` vẫn nhận mọi thông điệp):
- `OnMarketFlag` (`MarketFlagMessage`), `OnIndexSummary` (`IndexSummaryMessage`), `OnOrder` (`OrderStatusMessage`), `OnOrderMatch` (`OrderMatchMessage`), `OnPortfolio` (`PortfolioMessage`).
- `OnConnection` (`ConnectionEvent`): báo connected / reconnected / disconnected / failed.
- `OnClose` (`Action<CloseInfo>?`) và `LastCloseInfo` (`CloseInfo?`), có ở `StreamClient` và `stream.Streaming`: mã đóng (`Code`) và lý do ngắn (`Reason`, tối đa 120 ký tự, đã bỏ ký tự điều khiển) khi **server** kết thúc kết nối. Gọi một lần mỗi lần đóng; **không** gọi khi bạn tự đóng (`Disconnect`, `DisconnectAsync`, làm mới token) và **không** gọi khi server từ chối ngay lúc bắt tay (HTTP 403, hoặc frame `{"code":403}` rồi close 1008; khi đó bạn nhận `ForbiddenException`). Socket rớt do lỗi truyền tải (không có close frame) báo `Code = 1006`; close frame không kèm mã báo `0`. `Reason` chỉ để tham khảo, đừng rẽ nhánh theo nội dung. `LastCloseInfo` là `null` trước lần đóng đầu và sau mỗi `ConnectAsync` mới. Log: 1000/1001 mức info, mã khác mức warn. Chính sách reconnect không đổi.

```csharp
stream.OnClose = info => Console.WriteLine($"closed: {info.Code} {info.Reason}");
```

Callback là `Action<T>` thường (không `await` được) và chạy trên luồng nhận dữ liệu — giữ cho ngắn, việc nặng hãy đẩy sang `Channel`/queue. Frame SDK không đọc được sẽ bị bỏ qua; handler của bạn ném lỗi chỉ được ghi log (đã che thông tin), không làm sập kết nối.

#### Tự kết nối lại (reconnect)

Kết nối streaming được giám sát: khi rớt, SDK tự kết nối lại với backoff luỹ thừa có giới hạn và jitter, lấy token mới ở mỗi lần kết nối, kết nối lại chủ động trước khi token hết hạn, và **tự đăng ký lại** mọi topic đã subscribe. Hai lần làm mới token chủ động cách nhau ít nhất 30 giây (`Constants.WsTokenRefreshMinIntervalMs`): nếu ngay sau khi làm mới mà token vẫn hết hạn hoặc sắp hết hạn, SDK giữ kết nối và chờ hết khoảng này thay vì làm mới và kết nối lại liên tục (lần làm mới chủ động đầu tiên sau `ConnectAsync` không phải chờ). Server từ chối bằng frame `{"code","msg"}`: 401/403 thì làm mới token đúng một lần, 429 thì chờ ít nhất 30 giây. Tắt bằng `Config.AutoReconnect = false`. Sau reconnect SDK chỉ đăng ký lại những gì còn đang subscribe (unsubscribe không kèm topic xoá cả channel; tên channel/topic chỉ khác hoa thường tính là một; đăng ký lại tối đa 100 topic, kèm cảnh báo nếu nhớ nhiều hơn). **Server không resume/replay:** tin phát trong lúc mất kết nối sẽ mất, SDK chỉ khôi phục subscription, nên sau `reconnected` hãy lấy snapshot qua REST. Server không gửi `retryAfter` trong frame từ chối; SDK dùng thời gian chờ mặc định. Nếu server chấp nhận subscribe nhưng từ chối một phần (`Invalid`, `Denied`, `Rejected (subscription limit reached)`), SDK ghi một dòng cảnh báo chỉ có danh mục và số lượng (không có tên topic).

Yêu cầu subscribe/unsubscribe lớn được tự tách thành các frame dưới 4000 byte. Topic được kiểm tra trước khi gửi và đổi sang chữ hoa (số tài khoản giữ nguyên). Topic interval (`SubscribeSymbolOhlcvAsync`, `SubscribeIndexTradeAsync`) chỉ nhận `tick`, `1m`, `5m`. Mỗi topic chỉ có một bộ lọc (`*`, một mã hoặc **danh sách mã nối bằng `-`**, không phải khoảng chữ cái: `trade.ACB-SSI-HPG@tick` đăng ký ACB, SSI và HPG). Một danh sách có tối đa 100 mã khác nhau, mỗi mã 1 đến 64 ký tự chữ, số hoặc `_`, và mỗi mã tính là một trong 100 subscription mỗi kết nối của server; danh sách không dùng được với interval `@*` (dùng một mã chỉ số hoặc sàn: `trade.VN30@*`). Với `order` và `portfolio`, bộ lọc là `*` hoặc một khoá tài khoản và không bao giờ bị tách theo `-`. SDK từ chối trước khi gửi: mã thứ 101, mã dài hơn 64 ký tự, ký tự ngoài chữ/số/`_`, danh sách kèm `@*`. Danh sách phân tách bằng dấu phẩy (`VNM,FPT`) vẫn bị từ chối với `ValidationException` — truyền nhiều mã cho `Topic.BuildMany` thay vì ghép chuỗi. Thông báo lỗi topic không còn lặp lại bộ lọc. Interval `*` (`Topic.StreamIntervalAll`) chỉ dùng cho `trade`/`quote`/`room`/`put`/`oddlot` với đúng một mã chỉ số hoặc sàn (ví dụ `trade.VN30@*`).

### 6.1. Thiết lập Callback và kết nối
```csharp
using var stream = new StreamClient(auth);

// Đăng ký callback nhận dữ liệu thị trường
stream.Streaming.SetOnData(msg =>
{
    switch (msg)
    {
        case TradeMessage trade:
            Console.WriteLine($"[Khớp lệnh] {trade.Symbol}: Giá {trade.Price}, KL {trade.Quantity}");
            break;
        case QuoteMessage quote:
            Console.WriteLine($"[Bảng giá] {quote.Symbol}: Giá mua tốt nhất {quote.BidPrices[0]}");
            break;
    }
});

// Đăng ký callback nhận sự kiện tài khoản
stream.Streaming.SetOnTrading(msg =>
{
    if (msg is OrderStatusMessage orderUpdate)
    {
        Console.WriteLine($"[Sự kiện lệnh] Lệnh {orderUpdate.OrderId} cập nhật trạng thái: {orderUpdate.Status}");
    }
});

// Kết nối WebSocket
await stream.ConnectAsync();

// Đăng ký nhận thông tin
await stream.Streaming.SubscribeSymbolAsync(new[] { "SSI", "FPT" });
await stream.Streaming.SubscribeOrderStatusAsync("0001234567");

// Giữ kết nối hoạt động
await stream.WaitAsync();
```

---

## 7. Xử lý lỗi

Mọi Exception phát sinh từ SDK đều được kế thừa từ lớp `SsiException`:

```csharp
try
{
    var response = await trading.Trading.PlaceLimitOrderAsync("0001234567", "SSI", OrderSide.Buy, 100, 35000);
}
catch (ValidationException ex)
{
    Console.WriteLine($"Dữ liệu đầu vào không hợp lệ: {ex.Message}");
}
catch (AuthenticationException ex)
{
    Console.WriteLine($"Lỗi xác thực: {ex.Message} (Mã: {ex.Code})");
}
catch (ApiException ex)
{
    Console.WriteLine($"API SSI báo lỗi: {ex.Message} (HTTP status: {ex.StatusCode})");
}
catch (RateLimitException ex)
{
    Console.WriteLine($"Bị giới hạn tần suất. Thử lại sau {ex.RetryAfterMs} ms.");
}
catch (SsiException ex)
{
    Console.WriteLine($"Lỗi SDK SSI: {ex.Message}");
}
```

Các exception thêm ở 3.3.0:

| Exception | Khi nào |
| :--- | :--- |
| `SmartOtpPendingException` | `AuthenticateAsync(transactionId: ...)` khi user chưa approve Smart OTP |
| `SmartOtpRejectedException` | Smart OTP bị từ chối |
| `ReauthenticationRequiredException` | Phiên không thể làm mới, cần đăng nhập lại bằng OTP |
| `DuplicateRequestException` | Server báo trùng `clientRequestId` |
| `RateLimitException` | Có thêm `StatusCode`, `RetryAfterMs`, `Limit`, `Remaining`, `Reset` |

`ApiException.Code` giờ là **mã lỗi của server** khi body có mã (mã HTTP vẫn nằm ở `StatusCode`); enum `ServerErrorCode` liệt kê các mã đã biết. HTTP 200 nhưng body có `code` khác 200/204 cũng ném `ApiException`. Nội dung body giữ trong exception (`ResponseBody`) đã được che thông tin nhạy cảm.

**Thêm ở 3.4.2:**

| Mục | Nội dung |
| :--- | :--- |
| `ForbiddenException` | Kế thừa `AuthenticationException`. HTTP 403 trên REST (ví dụ `403100`, thiếu scope) và 403 trên WebSocket streaming (bắt tay bị từ chối 403, hoặc frame `{"code":403}` sau upgrade; trước đây frame này bị báo thành 401). `catch (AuthenticationException)` cũ vẫn bắt được; hãy `catch (ForbiddenException)` **trước** để phân biệt với 401. Trading WebSocket **không đổi**: vẫn `TradingWsError` với `Status == 403` |
| Fail-closed ở dữ liệu thị trường | Hàm dữ liệu thị trường ném `ApiException` khi body là object có `code` khác 200/204 (sau Trim), kể cả khi `data` có hàng hoặc rỗng (ví dụ `{"code":500}` không `data` trước đây trả danh sách rỗng). `ApiException.Code` là mã đã Trim, không đính kèm body |
| Thông điệp lỗi ngày | Lỗi định dạng ngày chỉ in tối đa 32 ký tự của giá trị bạn truyền (thêm `...`), ký tự điều khiển/ngoài ASCII hiện thành `?` |
| 6 mã lỗi mới trong `ServerErrorCode` | `RefreshTokenWrongType` (401106), `RefreshTokenMissingJti` (401107), `RefreshTokenMissingKeyId` (401108), `RequestCancelled` (499), `TokenClientIdMismatch` (500100), `TokenScopesClaimMissing` (500101). Tên lấy theo `msg` tiếng Anh trong error-code mapping của server; **nghĩa của số không giống nhau giữa các API**: mapping của Data.Api và Portal.Api gán 401106-401108 cho "trading OTP sai/hết hạn/thiếu device token" và 500100/500101 cho "lỗi nội bộ ở trading engine / bộ định tuyến lệnh". Hãy rẽ nhánh theo số mã và API, không chỉ theo tên. Nghĩa chưa được đội server xác nhận; biết thêm mã không đổi cách SDK map hay retry lỗi |
| Bốn cặp mã trùng giá trị | `OtpSendFailed`/`SymbolRequired` (400104), `InvalidApiCredential`/`TokenWithoutOtp` (401105), `PushApprovalPending`/`SmartOtpPending` (401114), `SignatureMismatch`/`SignatureInvalid` (401013) là alias cùng một số; cùng số nhưng nghĩa khác nhau tuỳ API |

---

## 8. Cấu hình nâng cao

Tất cả các tham số nâng cao như Retry, RateLimit hay Proxy đều có thể điều chỉnh qua đối tượng `Config` khi khởi tạo:

```csharp
var config = new Config
{
    ClientId = "YOUR_CLIENT_ID",
    ApiKey = "YOUR_API_KEY",
    ApiSecret = "YOUR_API_SECRET",
    TimeoutMs = 30000,
    MaxRetries = 3,
    RetryDelayMs = 1500,
    RateLimitPerSecond = 5,
    LogLevel = "DEBUG",
    Proxy = "http://127.0.0.1:8888" // Cấu hình Proxy
};
```

**Giới hạn tần suất (rate limit).** REST client đọc header `X-RateLimit-*` của server: `X-RateLimit-Limit` hạ tốc độ gửi (không bao giờ vượt `RateLimitPerSecond`; `0` vẫn là không giới hạn), `X-RateLimit-Remaining: 0` thì nghỉ 1 giây, và `429` trên request `GET` được chờ rồi thử lại (theo `Retry-After`, nếu không có thì 1 giây nhân đôi; tối đa 3 lần, không chờ quá 30 giây) trước khi ném `RateLimitException`. Lệnh và mọi `POST`/`PUT`/`DELETE` không bao giờ bị gửi lại. Số liệu gần nhất đọc qua `auth.RateLimit`.

**Retry request `GET` (mặc định BẬT từ 3.4.2).** Một `GET` được thử lại tối đa `Config.MaxGetRetries` lần (mặc định 3, nghĩa là tối đa 4 lần gọi) khi gặp HTTP 502/503/504, lỗi kết nối mức mạng (không phải lỗi TLS/chứng chỉ) và timeout. Chờ giữa các lần: với 5xx và lỗi kết nối là 0,5 s nhân đôi kèm jitter nhỏ; với timeout là `RetryDelayMs` nhân đôi (không jitter). Mỗi lần chờ tối đa 5 s, tổng chờ tối đa 15 s cho một request. `Retry-After` trên 502/503/504 được tôn trọng tới 10 s (số giây, hoặc HTTP-date chuẩn như `Sun, 06 Nov 1994 08:49:37 GMT`; dạng khác, quá khứ hoặc xa hơn một ngày thì bỏ qua và dùng thời gian chờ thường). Không retry với `POST`/`PUT`/`DELETE`/`PATCH` (đặt lệnh, chuyển tiền, xác thực), mọi 4xx, 500, 429 (429 có cách chờ riêng) hay request bị bạn huỷ. Retry timeout của `GET` dùng chung ngân sách này: số lần retry timeout mặc định của `GET` giảm từ 5 xuống 3 và mỗi lần chờ bị kẹp 5 s (trước đây 2, 4, 8, 16, 32 s). `MaxGetRetries = 0` tắt mọi retry của `GET` kể cả timeout; `MaxRetries = 0` đứng riêng vẫn tắt retry timeout. Mỗi lần retry vẫn đi qua rate limiter và ghi log mức WARN `GET retry n/N after HTTP 503: waiting X ms`. Nếu ứng dụng cần timeout tổng ngắn, hãy tính tới tối đa 4 lần gọi cộng 15 s chờ, hoặc đặt `MaxGetRetries = 0`. `MaxGetRetries` lớn hơn 6 sẽ không đạt đủ số lần nếu không có `Retry-After`, vì trần tổng 15 s.

**`Accept-Language` (tuỳ chọn).** Đặt `Config.AcceptLanguage = "vi"` (hoặc `"en"`) để REST gửi header `Accept-Language`; server tìm `vi` và nếu không thì trả tiếng Anh. Lỗi 403 (thiếu scope) và 429 luôn bằng tiếng Anh. Mặc định không gửi header.

**Bảo mật log.** SDK chỉ log method và path của request; không log body, chữ ký, header `Authorization`, frame WebSocket thô hay query string. `Config.ToString()`, `Token` và các model request che `ApiSecret`, `PrivateKey`, token, OTP, `TransactionId`. Khi tự log trong code của bạn, cũng đừng ghi token, OTP, số tài khoản hay chữ ký.

> **Nếu bạn đang dùng bản 3.2.x trở xuống:** các bản cũ có ghi Bearer token, body request và chữ ký vào log. Hãy thu hồi/xoay (rotate) mọi token từng bị ghi log và rà soát thời hạn lưu giữ các file log đó.

---

## 9. Trading WebSocket

Namespace `SsiSdk`. Gửi lệnh/FCO đã ký và truy vấn qua `Config.TradingWsUrl`; `TradingClient` (REST) và `StreamClient` không dùng nó. Mặc định hãy dùng `TradingClient`.

```csharp
using SsiSdk;

await using TradingWsService ws = await TradingWs.ConnectAsync(auth);

var placed = await ws.PlaceOrderAsync("0001234567", "SSI", OrderSide.Buy, 100, 35000m, OrderType.LO);
var position = await ws.QueryPositionAsync("0001234567");

ws.Client.OnEvent = frame => Console.WriteLine("event");
await ws.SubscribeOrderEventsAsync("0001234567");   // đúng một tài khoản, không dùng * hay dấu phẩy
```

- Lệnh làm thay đổi trạng thái (`order.place/amend/cancel/batchnew/batchcancel`, `fco.place/cancel`) bắt buộc có `Config.PrivateKey`; chữ ký tính trên đúng chuỗi `params`. Lệnh chỉ đọc không ký.
- `TradingWsOptions.SignatureEncoding` mặc định `auto`: ký dạng hex (dạng server kiểm), giống `hex`. Từ 3.4.2, nếu server từ chối chữ ký (401006/401008/401013) thì SDK ném `TradingWsError` (giữ mã và status của server) ngay cho người gọi và **không gửi lại** lệnh ở dạng mã hoá khác, ở mọi chế độ (`auto`, `hex`, `base64`) và mọi lệnh (đặt/sửa/huỷ, batch, FCO): mỗi lần gọi chỉ gửi đúng một frame. Bản trước, `auto` ký base64 rồi gửi lại một lần ở dạng hex.
- Frame `{"code","msg"}` server gửi sau khi upgrade (ví dụ 429) làm `ConnectAsync` ném `TradingWsError`. Khi `remaining == 0`, lệnh kế tiếp chờ `resetMs` (tối đa 2 giây). Ping giữ kết nối mỗi 30 giây.
- Không tự reconnect: sau khi rớt, tạo `TradingWsService` mới. Chỉ chấp nhận `wss://` (từ chối `ws://`).
- `RequestAsync` chỉ trả frame đầu tiên của một lệnh; muốn nhận mọi frame mang cùng `id` dùng `RequestStreamAsync` (bên dưới).
- Trading WebSocket không tự reconnect và không resume: tin bị lỡ khi rớt không được phát lại, sau khi tạo kết nối mới hãy lấy snapshot qua REST.
- Frame từ chối 403 trên WebSocket này vẫn là `TradingWsError` (`Status == 403`), không phải `ForbiddenException`.

#### 9.1. Batch có kiểu
```csharp
BatchOrderResponse placed = await ws.PlaceBatchOrdersAsync(new[]
{
    new BatchPlaceOrderItem("ACCOUNT_NO", "SSI", OrderSide.Buy, 100, 35000m, OrderType.LO),
});
foreach (var r in placed.Results)
    Console.WriteLine($"{r.ClientRequestId}: {r.Success}");   // Success = server đã nhận lệnh
```
`PlaceBatchOrdersAsync(orders)` và `CancelBatchOrdersAsync(orders)` trả `BatchOrderResponse` (`BatchRequestId`, `Results[]`; item huỷ có thêm `ClientCancelId`). `Success` chỉ `true` khi JSON là boolean `true` (chuỗi `"true"`, `"1"`, số `1`, null hay thiếu đều thành `false`) và chỉ nghĩa là server đã nhận lệnh: trạng thái cuối của từng lệnh đến qua sự kiện lệnh (`SubscribeOrderEventsAsync`). `result` bất thường cho `Results` rỗng, không ném lỗi. Lệnh lỗi (ví dụ 503) ném lỗi và chỉ gửi đúng một frame, không retry. `BatchNewOrdersAsync` / `BatchCancelOrdersAsync` vẫn trả `TradingWsResponse` thô. Bản REST (`TradingClient.Trading`) giữ cách đọc `Success` cũ (dễ tính hơn: chuỗi `"true"`/`"1"`/`"yes"` vẫn là true). Giới hạn batch: SDK mặc định 20, code server mặc định 50, production chưa xác nhận.

#### 9.2. Nhận mọi frame của một lệnh: `RequestStreamAsync`
```csharp
await using TradingWsResponseStream frames = await ws.Client.RequestStreamAsync("query.orderBook", new { /* params của lệnh */ }, ct);
await foreach (TradingWsResponse r in frames.WithCancellation(ct))
{
    Console.WriteLine(r.Status);
}
```
Lệnh được gửi đúng một lần khi `await` xong (không retry, không replay; chữ ký bị từ chối thì ném `TradingWsError`, giống `RequestAsync`). Chỉ duyệt được một lần (lần hai ném `InvalidOperationException`). Stream kết thúc khi bạn thoát vòng lặp, huỷ token hoặc `DisposeAsync`; frame lỗi ném `TradingWsError`; kết nối đóng/rớt/bị từ chối ném `WebSocketException` (kèm mã đóng và lý do) sau khi giao hết frame đã vào buffer. Chỉ lần chờ frame đầu có timeout (`RequestTimeoutMs`). Frame xếp hàng tới `TradingWsOptions.StreamBufferSize` (mặc định 256, 1..65536; ngoài khoảng thì `ValidationException`); buffer đầy thì stream giao hết frame đang giữ rồi ném `WebSocketException` và tự giải phóng, **không drop im lặng**: frame không vừa và các frame sau cùng `id` đi tới `OnEvent`. Huỷ token truyền cho `RequestStreamAsync` giải phóng đăng ký ngay cả khi bạn chưa duyệt hay Dispose; token đã huỷ được quan sát trước mỗi frame (`MoveNextAsync` ném `OperationCanceledException`, frame còn trong buffer bị bỏ vì bạn chủ động dừng). Chỉ cần ack thì dùng `RequestAsync`.

#### 9.3. Subscribe có ack: `SubscribeWithAckAsync`
```csharp
SubscribeAckResult ack = await ws.SubscribeOrderEventsWithAckAsync("ACCOUNT_NO", timeoutMs: 5000);
if (ack.Partial)
{
    // một phần topic bị từ chối: xem ack.Rejected, ví dụ ("Denied (account)", 1)
}
```
Cũng có `SubscribePortfolioEventsWithAckAsync(accountNo, timeoutMs?)` và `TradingWsClient.SubscribeWithAckAsync(channel, topics, timeoutMs?)`. Chúng chờ ack của server và trả `SubscribeAckResult` (`Method`, `Channel`, `Status`, `Message`, `Subscribed`, `Rejected`, `Partial`, `Unparsed`; namespace `SsiSdk`). `Status` chỉ là `ok` hoặc `error`; ack `error` hay `status` lạ ném `TradingWsError` (`ErrorCode` là `SUBSCRIBE_ERROR`); không có ack trong `timeoutMs` (mặc định `RequestTimeoutMs`) hoặc đóng kết nối khi đang chờ ném `WebSocketException`. `Message` do SDK dựng từ phần nhận diện được, không phải text của server (server ghi tên topic, tức số tài khoản, vào text đó); hãy dùng `Subscribed`, `Rejected`, `Partial` thay vì đọc `Message`. `Unparsed = true` nghĩa là một phần text không nhận diện được đã bị bỏ: coi kết quả là chưa đầy đủ. Subscribe bị từ chối một phần vẫn có `Status = "ok"`: kiểm `Partial` và `Rejected` (`Invalid`, `Denied (scope)`, `Denied (account)`, `Rejected (subscription limit reached)`; chỉ có số lượng, tên topic không bao giờ xuất hiện trong kết quả, lỗi hay log). Các lần gọi chạy lần lượt vì ack không có `id`. **Giới hạn:** nếu một lần gọi hết thời gian, ack đến muộn của nó có thể bị lần subscribe kế tiếp cùng channel nhận nhầm, và `SubscribeAsync` cũ gửi song song cùng channel cũng có thể gây nhận nhầm; sau timeout hãy chờ và kiểm tra lại trước khi subscribe lại cùng channel. Kết quả dựa trên text ack của server nên có thể đổi theo phiên bản server. `Subscribe*Async` cũ không đổi và không chờ.

#### 9.4. Đóng kết nối, truy vấn sổ lệnh, model mới
- `TradingWsClient.OnClose` / `LastCloseInfo` (cũng có `ws.Client.OnClose`): cùng ngữ nghĩa như ở mục 6 (một lần mỗi lần server đóng; không gọi khi bạn tự đóng hoặc khi server từ chối lúc bắt tay; rớt không close frame = 1006). Lệnh đang chờ khi server đóng socket thất bại với `WebSocketException` kết thúc bằng `(code 1008, reason "...")`.
- `QueryOrderBookAsync`: `fromDate` và `toDate` (`yyyy/MM/dd`, `fromDate <= toDate`, wire `from`/`to`) là **bắt buộc**, đúng như validator của server. Thiếu, rỗng hoặc trắng thì ném `ValidationException` ngay và không gửi frame (trước đây server trả 400004). Chữ ký giữ nguyên (các default `null` vẫn còn); `symbol`, `orderStatus`, `pageIndex`, `pageSize` vẫn tuỳ chọn. `ListFcoAsync` chỉ nhận ngày `yyyy/MM/dd`.
- `TradingWsResponse.ServerProcessingTime` (`double?`, mili-giây): chỉ có ở phản hồi trực tiếp của một lệnh (kể cả frame lỗi do server), không có ở push, ack subscribe hay frame từ chối. Frame broadcast `{channel, topic, data}` đi qua `OnEvent`; `TradingEvent.FromFrame(frame)` cho `Kind` (`order`/`portfolio`/`unknown`, hằng ở `TradingEventKind`), `Data` giữ JSON thô. `TradingEvent.ToString()` chỉ in `Kind`; đừng log topic/data vì có số tài khoản.

---

## Thay đổi lớn ở 3.3.0

Danh sách đầy đủ trong [CHANGELOG.md](CHANGELOG.md); danh sách phương thức trong [API_METHODS.md](API_METHODS.md). Những điểm có thể làm vỡ code đang chạy:

- Mọi giá, khối lượng, giá trị trong model, request và streaming là `decimal` (trước đây `double`). Viết literal là `35000m`.
- `AuthenticateAsync` gọi một lần, không poll (Smart OTP chưa approve ném `SmartOtpPendingException`). Dùng `EnsureAuthenticatedAsync(transactionId: ...)` để poll.
- `clientRequestId` chuyển xuống cuối danh sách tham số, tuỳ chọn.
- Chỉ request `GET` được retry; `POST`/`PUT`/`DELETE` gửi đúng một lần.
- `ApiException.Code` là mã lỗi server; token hết hạn sớm 30 giây, token không rõ hạn bị coi là hết hạn.
- `Config.DeviceId` bị gỡ; `Config.MaxBatchOrders` mặc định 20.
- `Account.AccountType` có thể null; `Order.OsQuantity` luôn null; `SecuritiesInfo.LotSize`/`ListedShares` nullable; bỏ fallback `availableCash`/`withdrawal`.
- `CashWithdrawableSSI/VSDC` đổi tên thành `WithdrawableSSI/VSDC` (tên cũ còn lại dạng `[Obsolete]`); `MaxBuySellResponse.PurchasePower` -> `PurchasingPower`; `OrderStatusMessage.ModifyTime` -> `ModifiedTime`.
- `FcoPrice` thay cho giá dạng chuỗi ở FCO; danh sách FCO nhận `int?` phân trang; `GetFcoByStatusAsync` có overload một/nhiều trạng thái.
- `GetOhlc1WeekHistoricalAsync`/`GetOhlc1MonthHistoricalAsync` ném `ValidationException`; `DownloadOhlc1*` ném `NotImplementedException`; `DownloadData` bị gỡ.
- Streaming được viết lại (reconnect, resubscribe, callback có kiểu); `OrderStatusMessage.Price` là `decimal?`; topic interval chỉ nhận `tick`/`1m`/`5m`.

---

## Thay đổi ở 3.4.2

Danh sách đầy đủ trong [CHANGELOG.md](CHANGELOG.md); danh sách phương thức trong [API_METHODS.md](API_METHODS.md). Hãy đọc các mục **ĐỔI HÀNH VI MẶC ĐỊNH** trước khi nâng cấp:

- **Retry `GET` mặc định bật:** tối đa 3 lần thử lại (`Config.MaxGetRetries`, 0 để tắt, kể cả retry timeout), timeout `GET` mặc định giảm từ 5 xuống 3 lần thử lại và mỗi lần chờ kẹp 5 s, tổng chờ tối đa 15 s. `POST`/`PUT`/`DELETE`/`PATCH` không bao giờ retry (mục 8).
- **Fail-closed:** dữ liệu thị trường có `code` khác 200/204 ném `ApiException` (mục 7).
- **`ForbiddenException`** cho 403 (REST và streaming WebSocket); frame từ chối 403 trên streaming trước đây báo 401. Trading WebSocket giữ `TradingWsError` (mục 7).
- **`StreamingType.FCOOrder`** đổi giá trị thành `"fcoEvent"`; **topic `a-b`** là danh sách mã, không phải khoảng (mục 6).
- **`QueryOrderBookAsync` (Trading WebSocket)** bắt buộc `fromDate`/`toDate`; **`GetFcoByDateAsync`/`ListFcoAsync`** chỉ nhận ngày; **`tradingDate`** của index/board summary lịch sử được kiểm cục bộ.
- Mới: `OnClose`/`LastCloseInfo` (mục 6, 9.4), `RequestStreamAsync` + `StreamBufferSize` (9.2), `SubscribeWithAckAsync` (9.3), batch có kiểu qua Trading WebSocket (9.1), `Config.AcceptLanguage` (mục 8), 6 mã lỗi mới, thuộc tính `...Long`, tham số tuỳ chọn `querySummary`/`symbol`/`orderStatus` (mục 4).
- Đã gỡ khỏi bản trước phát hành của chu kỳ này (không có trong 3.3.2): `Order.OsQuantityLong` và năm `MarketIndexSummary.Total*StockLong`.
- **Giới hạn đã biết:** batch mặc định 20 (SDK) so với 50 (code server), chưa đổi, thuộc người có thẩm quyền quyết định; `SubscribeWithAckAsync` có thể bị nhận nhầm ack muộn sau timeout; `OnClose` không được gọi khi server gửi frame 403 rồi close 1008; bốn cặp mã lỗi trùng giá trị (xem mục 7); sổ lệnh REST báo thiếu ngày bằng tên `fromDate`/`toDate` và không kiểm định dạng ngày cục bộ; `DownloadOhlc1*` vẫn chưa cài đặt.
- Bản này chưa được kiểm với server thật. Những điều nói về server lấy từ mã nguồn FastConnect của phiên bản này, chưa xác nhận với môi trường đã triển khai.

---

## API Reference

### Enums / Constants

Các lớp chứa hằng số (constants) được cung cấp trong namespace `SsiSdk`:

#### `Board`
- `Board.HOSE` = `"HOSE"`
- `Board.HNX` = `"HNX"`
- `Board.UPCOM` = `"UPCOM"`

#### `Timeframe`
- `Timeframe.Minute1` = `"1m"`
- `Timeframe.Minute3` = `"3m"`
- `Timeframe.Minute5` = `"5m"`
- `Timeframe.Minute15` = `"15m"`
- `Timeframe.Hour1` = `"1h"`
- `Timeframe.Day1` = `"1d"`
- `Timeframe.Week1` = `"1w"` (server từ chối, SDK ném `ValidationException`)
- `Timeframe.Month1` = `"1M"` (server từ chối, SDK ném `ValidationException`)

#### `OrderSide`
- `OrderSide.Buy` = `"B"`
- `OrderSide.Sell` = `"S"`

#### `OrderType`
- `OrderType.ATO` = `"ATO"`
- `OrderType.ATC` = `"ATC"`
- `OrderType.LO` = `"LO"`
- `OrderType.MTL` = `"MTL"`
- `OrderType.MP` = `"MP"`
- `OrderType.MOK` = `"MOK"`
- `OrderType.MAK` = `"MAK"`
- `OrderType.PLO` = `"PLO"`

#### `OrderStatus`
- `OrderStatus.Pending` = `"PD"`
- `OrderStatus.PendingApproval` = `"WA"`
- `OrderStatus.Ready` = `"RS"`
- `OrderStatus.Sent` = `"SD"`
- `OrderStatus.Queued` = `"QU"`
- `OrderStatus.Filled` = `"FF"`
- `OrderStatus.PartialFilled` = `"PF"`
- `OrderStatus.PartialCancelled` = `"FFPC"`
- `OrderStatus.PendingModify` = `"WM"`
- `OrderStatus.PendingCancel` = `"WC"`
- `OrderStatus.Cancelled` = `"CL"`
- `OrderStatus.Rejected` = `"RJ"`
- `OrderStatus.Expired` = `"EX"`
- `OrderStatus.PreSession` = `"IAV"`

#### `AccountType`
- `AccountType.Equity` = `"Cash"`
- `AccountType.EquityMargin` = `"Margin"`
- `AccountType.Derivative` = `"Derivative"`

#### `StreamingType`
- `StreamingType.Order` = `"orderEvent"`
- `StreamingType.OrderMatch` = `"orderMatchEvent"`
- `StreamingType.Portfolio` = `"clientPortfolioEvent"`
- `StreamingType.FCOOrder` = `"fcoEvent"` (3.4.2 đổi giá trị từ `"fcoOrderEvent"` cho khớp `eventType` server gửi; `StreamingType.FromValue("fcoOrderEvent")` giờ trả `null`; `FCOOrderUpdateMessage.Type` mặc định cũng là `"fcoEvent"`)

#### `DataType`
- `DataType.Quote` = `"quote"`
- `DataType.Trade` = `"trade"`
- `DataType.OddLot` = `"oddlot"`
- `DataType.Market` = `"market"`
- `DataType.Room` = `"room"`
- `DataType.Put` = `"put"`

---

### Models

Các lớp dữ liệu định kiểu (strongly typed models) nằm trong namespace `SsiSdk.Models`:

**Khối lượng/tổng có hai bản (từ 3.4.2):** thuộc tính `int` (kẹp ở 2.147.483.647, giữ nguyên, không `[Obsolete]`) và thuộc tính song song `<Tên>Long` (`long`) giữ đúng giá trị, ví dụ `OrderStatusMessage.QuantityLong`, `OrderMatchMessage.MatchQtyLong`, `PortfolioMessage.LongQtyLong`, `IntervalMessage.VolumeLong`, `OhlcData.VolumeLong`, `MarketIndexSummary.TotalMatchLong`, `SecuritiesSummary.TotalBuyLong`, `EquityPosition.QuantityLong`, `DerivativePosition.LongLong`, `Order.QuantityLong`, `FCOInfo.QuantityLong`, `FCOOrder.OSQuantityLong`, `TradeMessage.TotalVolumeLong`, `MaxBuySellResponse.MaxBuyQuantityLong`, và `List<long>` `BidVolumesLong`/`AskVolumesLong` ở `QuoteMessage`, `OddLotMessage`. Hãy ưu tiên bản `Long` cho khối lượng và tổng. Thiếu hoặc null đọc ra 0; riêng `SecuritiesInfo.ListedSharesLong` là `long?` (null khi server không gửi; vốn hoá lớn có thể có hơn 2,147 tỷ cổ phiếu niêm yết). Các thuộc tính `[Obsolete]` mới: `MarketIndexSummary.Index`/`Board`, `SecuritiesInfo.Index`, `SecuritiesSummary.Ceiling`/`Floor`/`RefPrice` (server không gửi, luôn rỗng/null; giá trần/sàn/tham chiếu lấy từ `GetMasterDataAsync`). `Order.OsQuantity` luôn null với dữ liệu server; khuyến nghị coi là không dùng (chưa đánh dấu `[Obsolete]`).

Về stream lệnh: `OrderStatusMessage.Message` luôn lấy từ `rejectReason` (trùng `RejectReason`; text của trường `errorMessage` nằm ở `ErrorMessage`); `OrderStatusMessage.ErrorCode` hiện luôn rỗng ở phía server, hãy đọc lý do từ `RejectReason`/`ErrorMessage`. Nến (`IntervalMessage`) luôn có `Type = trade`, kể cả nến chỉ số. `PortfolioMessage` có thêm `NotifyId` và `ConnectionId` (chuỗi; rỗng khi thiếu hoặc null). `FCOCancelResponse.Username` (chuỗi; rỗng khi thiếu) và `FCOInfo.ClientID` (đọc từ `username` của server) là định danh người dùng: không xuất hiện trong `ToString()` mặc định, đừng tự log chúng.

#### `Token`
| Thuộc tính | Kiểu dữ liệu | Mô tả |
| :--- | :--- | :--- |
| `AccessToken` | `string` | Access token dùng cho các request |
| `TokenType` | `string` | Loại token (Thường là `"Bearer"`) |
| `ExpiresAt` | `long` | Thời điểm hết hạn (Unix timestamp) |
| `RefreshToken` | `string` | Token dùng để làm mới access token |
| `RefreshTokenExpiresAt` | `long` | Thời điểm hết hạn của refresh token (Unix timestamp) |

#### `Account`
| Thuộc tính | Kiểu dữ liệu | Mô tả |
| :--- | :--- | :--- |
| `AccountNo` | `string` | Số tài khoản giao dịch |
| `AccountType` | `string` | Loại tài khoản (`"Cash"`, `"Margin"`, `"Derivative"`) |

#### `OhlcData`
| Thuộc tính | Kiểu dữ liệu | Mô tả |
| :--- | :--- | :--- |
| `Symbol` | `string` | Mã chứng khoán |
| `TradingDate` | `string` | Ngày giao dịch |
| `OpenPrice` | `decimal` | Giá mở cửa |
| `HighPrice` | `decimal` | Giá cao nhất |
| `LowPrice` | `decimal` | Giá thấp nhất |
| `ClosePrice` | `decimal` | Giá đóng cửa |
| `Volume` | `int` | Khối lượng giao dịch |
| `Value` | `decimal` | Giá trị giao dịch |

#### `MarketIndexes`
| Thuộc tính | Kiểu dữ liệu | Mô tả |
| :--- | :--- | :--- |
| `Index` | `string` | Mã chỉ số (ví dụ: `"VNINDEX"`) |
| `IndexName` | `string` | Tên đầy đủ của chỉ số |
| `Board` | `string?` | Sàn giao dịch liên kết |

#### `MarketIndexSummary`
| Thuộc tính | Kiểu dữ liệu | Mô tả |
| :--- | :--- | :--- |
| `Index` | `string` | Mã chỉ số |
| `Board` | `string` | Sàn giao dịch |
| `TradingDate` | `string` | Ngày giao dịch |
| `TotalTrade` | `int` | Tổng số lượng giao dịch |
| `TotalTradeValue` | `decimal` | Tổng giá trị giao dịch |
| `TotalMatch` | `int` | Tổng khối lượng khớp lệnh |
| `TotalMatchValue` | `decimal` | Tổng giá trị khớp lệnh |
| `TotalDeal` | `int` | Tổng khối lượng thỏa thuận |
| `TotalDealValue` | `decimal` | Tổng giá trị thỏa thuận |
| `IndexChange` | `decimal` | Điểm thay đổi |
| `IndexChangePercent` | `decimal` | Tỷ lệ phần trăm thay đổi |
| `IndexValue` | `decimal` | Điểm chỉ số hiện tại |
| `TotalAdvanceStock` | `int` | Số mã tăng |
| `TotalDeclineStock` | `int` | Số mã giảm |
| `TotalSteadyStock` | `int` | Số mã đứng giá |
| `TotalCeilingStock` | `int` | Số mã tăng trần |
| `TotalFloorStock` | `int` | Số mã giảm sàn |
| `TotalPropBuy` | `int` | Khối lượng mua tự doanh |
| `TotalPropBuyValue` | `decimal` | Giá trị mua tự doanh |
| `TotalPropSell` | `int` | Khối lượng bán tự doanh |
| `TotalPropSellValue` | `decimal` | Giá trị bán tự doanh |

#### `SecuritiesInfo`
| Thuộc tính | Kiểu dữ liệu | Mô tả |
| :--- | :--- | :--- |
| `Symbol` | `string` | Mã chứng khoán |
| `Board` | `string?` | Sàn giao dịch |
| `Index` | `string` | Mã chỉ số liên kết |
| `SymbolNameVi` | `string` | Tên tiếng Việt |
| `SymbolNameEn` | `string` | Tên tiếng Anh |
| `LotSize` | `int` | Kích thước lô giao dịch tối thiểu |
| `MaturityDate` | `string?` | Ngày đáo hạn (CW/Phái sinh) |
| `FirstTradingDate` | `string?` | Ngày bắt đầu giao dịch |
| `LastTradingDate` | `string?` | Ngày cuối cùng giao dịch |
| `CwUnderlyingSymbol` | `string?` | Mã chứng khoán cơ sở của chứng quyền |
| `CwExercisePrice` | `decimal?` | Giá thực hiện chứng quyền |
| `CwExecutionRatio` | `decimal?` | Tỷ lệ chuyển đổi chứng quyền |
| `ListedShares` | `int` | Số lượng cổ phiếu niêm yết |
| `IcbCode` | `string?` | Mã ngành ICB |
| `IcbName` | `string?` | Tên ngành ICB |
| `IIndex` | `decimal?` | Chỉ số I |
| `INav` | `decimal?` | Giá trị tài sản ròng NAV |
| `OpenInterest` | `decimal?` | Khối lượng mở (phái sinh) |
| `SettlementPrice` | `decimal?` | Giá thanh toán (phái sinh) |

#### `SecuritiesSummary`
| Thuộc tính | Kiểu dữ liệu | Mô tả |
| :--- | :--- | :--- |
| `Symbol` | `string` | Mã chứng khoán |
| `TradingDate` | `string` | Ngày giao dịch |
| `PriceChange` | `decimal` | Thay đổi giá |
| `PriceChangePercent` | `decimal` | % thay đổi giá |
| `OpenPrice` | `decimal` | Giá mở cửa |
| `HighPrice` | `decimal` | Giá cao nhất |
| `LowPrice` | `decimal` | Giá thấp nhất |
| `ClosePrice` | `decimal` | Giá đóng cửa |
| `AveragePrice` | `decimal` | Giá trung bình |
| `TotalMatch` | `int` | Tổng khối lượng khớp lệnh |
| `TotalMatchValue` | `decimal` | Tổng giá trị khớp lệnh |
| `TotalBuy` | `int` | Tổng khối lượng mua |
| `TotalTradeBuy` | `decimal` | Tổng giá trị mua |
| `TotalSell` | `int` | Tổng khối lượng bán |
| `TotalTradeSell` | `decimal` | Tổng giá trị bán |
| `TotalForeignBuy` | `int` | KL mua khối ngoại |
| `TotalForeignBuyValue` | `decimal` | GT mua khối ngoại |
| `TotalForeignSell` | `int` | KL bán khối ngoại |
| `TotalForeignSellValue` | `decimal` | GT bán khối ngoại |
| `RemainForeignRoom` | `int` | Room ngoại còn lại |
| `TotalForeignRoom` | `int` | Tổng room ngoại |
| `TotalDeal` | `int` | KL giao dịch thỏa thuận |
| `TotalDealValue` | `decimal` | GT giao dịch thỏa thuận |
| `OpenInterest` | `decimal` | Khối lượng mở (phái sinh) |
| `SettlementPrice` | `decimal` | Giá thanh toán (phái sinh) |

#### `EquityAccountBalance`
| Thuộc tính | Kiểu dữ liệu | Mô tả |
| :--- | :--- | :--- |
| `AccountNo` | `string` | Số tài khoản |
| `AccountBalance` | `decimal` | Số dư tài khoản |
| `TotalDebt` | `decimal` | Tổng dư nợ |
| `InterestLoan` | `decimal` | Tiền lãi vay phát sinh |
| `OverdueFeeLoan` | `decimal` | Phí vay quá hạn |
| `Withdrawable` | `decimal` | Tiền mặt có thể rút |
| `OnHoldCash` | `decimal` | Tiền đang tạm giữ |
| `SellUnmatched` | `decimal` | Giá trị lệnh bán chưa khớp |
| `SellT0` / `SellT1` / `SellT2` | `decimal` | Tiền bán chờ về T+0, T+1, T+2 |
| `BuyUnmatched` | `decimal` | Giá trị lệnh mua chưa khớp |
| `BuyT0` / `BuyT1` / `BuyT2` | `decimal` | Tiền mua chờ thanh toán T+0, T+1, T+2 |
| `AdvanceCashT0` / `AdvanceCashT1` | `decimal` | Giá trị ứng trước tiền bán T+0, T+1 |
| `HoldSubscription` | `decimal` | Tiền phong toả đăng ký quyền mua |
| `Dividend` | `decimal` | Cổ tức chờ về/đã ghi nhận |

#### `DerivativeAccountBalance`
| Thuộc tính | Kiểu dữ liệu | Mô tả |
| :--- | :--- | :--- |
| `AccountNo` | `string` | Số tài khoản |
| `AccountBalance` | `decimal` | Số dư tài khoản |
| `Fee` | `decimal` | Phí giao dịch |
| `Commission` | `decimal` | Hoa hồng |
| `Interest` | `decimal` | Lãi vay phát sinh |
| `ExtInterest` | `decimal` | Lãi ngoài |
| `Loan` | `decimal` | Số tiền vay |
| `DeliveryAmount` | `decimal` | Tiền thanh toán chuyển giao |
| `FloatingPL` | `decimal` | Lãi/lỗ tạm tính |
| `TradingPL` | `decimal` | Lãi/lỗ thực tế |
| `TotalPL` | `decimal` | Tổng lãi/lỗ |
| `Withdrawable` | `decimal` | Số tiền có thể rút |
| `CashSSI` | `decimal` | Tiền đang lưu giữ tại SSI |
| `ValidNonCashSSI` | `decimal` | Giá trị tài sản thế chấp phi tiền mặt tại SSI |
| `WithdrawableSSI` | `decimal` | Tiền mặt có thể rút tại SSI (`CashWithdrawableSSI` là alias `[Obsolete]`) |
| `CashVSDC` | `decimal` | Tiền mặt lưu ký tại VSDC |
| `ValidNonCashVSDC` | `decimal` | Giá trị tài sản phi tiền mặt thế chấp tại VSDC |
| `WithdrawableVSDC` | `decimal` | Tiền mặt có thể rút từ VSDC (`CashWithdrawableVSDC` là alias `[Obsolete]`) |

#### `EquityPosition`
| Thuộc tính | Kiểu dữ liệu | Mô tả |
| :--- | :--- | :--- |
| `AccountNo` | `string` | Số tài khoản |
| `Symbol` | `string` | Mã chứng khoán |
| `Quantity` | `int` | Tổng khối lượng nắm giữ |
| `BlockQuantity` | `int` | Khối lượng bị phong toả |
| `DividendQuantity` | `int` | Khối lượng cổ tức chờ về |
| `BuyingQuantity` / `BoughtQuantity` | `int` | Khối lượng đang mua / đã mua trong ngày |
| `SellingQuantity` / `SoldQuantity` | `int` | Khối lượng đang bán / đã bán trong ngày |
| `T1SellQuantity` / `T2SellQuantity` | `int` | Khối lượng bán khớp chờ về T+1, T+2 |
| `T1BuyQuantity` / `T2BuyQuantity` | `int` | Khối lượng mua chờ về T+1, T+2 (server trả `t1BuyQuantity`/`t2BuyQuantity`) |
| `CostPrice` | `decimal` | Giá vốn bình quân |
| `MortgageQuantity` | `int` | Khối lượng cầm cố |
| `SellableQuantity` | `int` | Khối lượng có thể đặt bán |
| `RestrictedQuantity` | `int` | Khối lượng hạn chế chuyển nhượng |

#### `DerivativePosition`
| Thuộc tính | Kiểu dữ liệu | Mô tả |
| :--- | :--- | :--- |
| `AccountNo` | `string` | Số tài khoản |
| `Symbol` | `string` | Mã hợp đồng tương lai |
| `Long` | `int` | Vị thế Mua (Long) |
| `Short` | `int` | Vị thế Bán (Short) |
| `Net` | `int` | Vị thế ròng |
| `BidAvgPrice` | `decimal` | Giá mua trung bình |
| `AskAvgPrice` | `decimal` | Giá bán trung bình |
| `TradePrice` | `decimal` | Giá khớp giao dịch hiện tại |
| `FloatingPL` | `decimal` | Lãi/lỗ tạm tính |
| `TradingPL` | `decimal` | Lãi/lỗ thực tế |

#### `Order`
| Thuộc tính | Kiểu dữ liệu | Mô tả |
| :--- | :--- | :--- |
| `AccountNo` | `string` | Số tài khoản |
| `ClientRequestId` | `string` | Request ID từ client tự tạo |
| `OrderId` | `string` | Order ID trả về từ sàn |
| `Symbol` | `string` | Mã chứng khoán |
| `Side` | `string` | Chiều giao dịch (`"B"` hoặc `"S"`) |
| `OrderType` | `string` | Loại lệnh (`"LO"`, `"MTL"`, v.v.) |
| `Price` | `decimal` | Giá đặt lệnh |
| `AvgPrice` | `decimal` | Giá khớp trung bình |
| `Quantity` | `int` | Khối lượng đặt |
| `OsQuantity` | `int` | Khối lượng còn lại chưa khớp |
| `FilledQuantity` | `int` | Khối lượng đã khớp thành công |
| `CancelQuantity` | `int` | Khối lượng đã bị huỷ |
| `Status` | `string` | Trạng thái lệnh hiện tại |
| `InputTime` | `string` | Thời gian đặt lệnh |
| `ModifyTime` | `string` | Thời gian sửa lệnh gần nhất |
| `Message` | `string` | Lý do lỗi hoặc thông báo đi kèm |

#### `PlaceOrderResponse` / `ModifyOrderResponse` / `CancelOrderResponse`
| Thuộc tính | Kiểu dữ liệu | Mô tả |
| :--- | :--- | :--- |
| `OrderId` | `string` | ID của lệnh giao dịch |
| `ClientRequestId` | `string` | ID yêu cầu của Client |
| `ClientModifyId` / `ClientCancelId` | `string` | ID yêu cầu sửa / huỷ của Client |
| `Status` | `string` | Trạng thái của lệnh |

#### `MaxBuySellResponse`
| Thuộc tính | Kiểu dữ liệu | Mô tả |
| :--- | :--- | :--- |
| `AccountNo` | `string` | Số tài khoản |
| `Symbol` | `string` | Mã chứng khoán |
| `MaxBuyQuantity` | `int` | Số lượng mua tối đa có thể đặt |
| `MaxSellQuantity` | `int` | Số lượng bán tối đa có thể đặt |
| `MarginRatio` | `string` | Tỷ lệ ký quỹ hiện tại |
| `PurchasePower` | `string` | Sức mua hiện tại |

#### `TradeMessage` (Streaming)
| Thuộc tính | Kiểu dữ liệu | Mô tả |
| :--- | :--- | :--- |
| `Type` | `string` | `"trade"` |
| `TradingTime` | `string` | Thời gian giao dịch phát sinh khớp |
| `Symbol` | `string` | Mã chứng khoán |
| `Price` | `decimal` | Giá khớp lệnh |
| `Quantity` | `int` | Khối lượng khớp |
| `Side` | `string` | Bên chủ động khớp (`"B"`, `"S"`, hoặc `"U"`) |
| `TotalVolume` | `int` | Tổng khối lượng khớp từ đầu phiên |

#### `QuoteMessage` (Streaming)
| Thuộc tính | Kiểu dữ liệu | Mô tả |
| :--- | :--- | :--- |
| `Type` | `string` | `"quote"` |
| `TradingTime` | `string` | Thời gian cập nhật giá |
| `Symbol` | `string` | Mã chứng khoán |
| `BidPrices` | `List<decimal>` | Danh sách các mức giá mua tốt nhất |
| `BidVolumes` | `List<int>` | Khối lượng mua tương ứng |
| `AskPrices` | `List<decimal>` | Danh sách các mức giá bán tốt nhất |
| `AskVolumes` | `List<int>` | Khối lượng bán tương ứng |

#### `OrderStatusMessage` (Streaming)
| Thuộc tính | Kiểu dữ liệu | Mô tả |
| :--- | :--- | :--- |
| `Type` | `string` | `"orderEvent"` |
| `AccountNo` | `string` | Số tài khoản phát sinh sự kiện |
| `ClientRequestId` | `string` | ID yêu cầu phía Client |
| `OrderId` | `string` | ID lệnh của hệ thống |
| `Symbol` | `string` | Mã chứng khoán |
| `Side` | `string` | Chiều đặt (`"B"` / `"S"`) |
| `OrderType` | `string` | Loại lệnh (`"LO"`, v.v.) |
| `Price` | `decimal` | Giá đặt lệnh |
| `Quantity` | `int` | Khối lượng đặt ban đầu |
| `OsQuantity` | `int` | Khối lượng chờ khớp còn lại |
| `FilledQuantity` | `int` | Khối lượng đã khớp |
| `CancelQuantity` | `int` | Khối lượng đã huỷ |
| `Status` | `string` | Trạng thái hiện tại của lệnh |
| `InputTime` | `string` | Thời điểm đặt lệnh |
| `ModifyTime` | `string` | Thời điểm sửa lệnh gần nhất |
| `Message` | `string` | Mô tả chi tiết trạng thái hoặc lý do lỗi |

#### `PortfolioMessage` (Streaming)
| Thuộc tính | Kiểu dữ liệu | Mô tả |
| :--- | :--- | :--- |
| `Type` | `string` | `"clientPortfolioEvent"` |
| `AccountNo` | `string` | Số tài khoản phát sinh sự kiện |
| `TotalAsset` | `decimal` | Tổng tài sản khả dụng |
| `CashBalance` | `decimal` | Số dư tiền mặt thay đổi |
| `StockValue` | `decimal` | Tổng giá trị danh mục cổ phiếu nắm giữ |

#### `HeartbeatMessage` (Streaming)
| Thuộc tính | Kiểu dữ liệu | Mô tả |
| :--- | :--- | :--- |
| `Method` | `string` | Phương thức gửi (`"ping_pong"`) |
| `Channel` | `string` | Kênh WebSocket (`"HEARTBEAT"`) |
| `Status` | `string` | Trạng thái (thường là `"success"`) |
| `Message` | `string` | Chi tiết phản hồi tin nhắn từ server |
