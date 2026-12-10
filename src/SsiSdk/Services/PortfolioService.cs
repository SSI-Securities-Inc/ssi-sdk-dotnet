using System.Text.Json;
using SsiSdk.Internal;
using SsiSdk.Models;
using SsiSdk.Transport;

namespace SsiSdk.Services;

public sealed class PortfolioService
{
    private readonly RestClient _rest;
    private readonly string _clientId;

    internal PortfolioService(RestClient rest, Config config)
    {
        _rest = rest;
        _clientId = config.ClientId;
    }

    public async Task<EquityAccountBalance?> GetEquityBalanceAsync(string accountNo, CancellationToken ct = default)
    {
        Validate.RequireNonEmpty(accountNo, "accountNo");
        var data = await GetBalanceAsync(accountNo, ct);
        return PM.NonEmptyObject(data, "equity") is { } eq ? EquityAccountBalance.FromJson(eq) : null;
    }

    public async Task<DerivativeAccountBalance?> GetDerivativeBalanceAsync(string accountNo, CancellationToken ct = default)
    {
        Validate.RequireNonEmpty(accountNo, "accountNo");
        var data = await GetBalanceAsync(accountNo, ct);
        return PM.NonEmptyObject(data, "derivative") is { } der ? DerivativeAccountBalance.FromJson(der) : null;
    }

    private async Task<JsonElement> GetBalanceAsync(string accountNo, CancellationToken ct) =>
        Converter.Payload(await _rest.GetAsync(Constants.EpAccountBalance, BalanceParams(accountNo), ct: ct));

    /// <summary>
    /// Equity positions, or null when the account has none.
    /// <paramref name="querySummary"/> (default true) is sent to the server as is.
    /// </summary>
    public async Task<List<EquityPosition>?> GetEquityPositionsAsync(string accountNo, CancellationToken ct = default, bool querySummary = true)
    {
        Validate.RequireNonEmpty(accountNo, "accountNo");
        return (await GetPositionsAsync(accountNo, querySummary, ct)).Equity;
    }

    /// <summary><paramref name="querySummary"/> (default true) is sent to the server as is.</summary>
    public async Task<List<DerivativePosition>> GetOpenDerivativePositionsAsync(string accountNo, CancellationToken ct = default, bool querySummary = true)
    {
        Validate.RequireNonEmpty(accountNo, "accountNo");
        return (await GetPositionsAsync(accountNo, querySummary, ct)).Derivative?.OpenPositions ?? [];
    }

    /// <summary><paramref name="querySummary"/> (default true) is sent to the server as is.</summary>
    public async Task<List<DerivativePosition>> GetClosedDerivativePositionsAsync(string accountNo, CancellationToken ct = default, bool querySummary = true)
    {
        Validate.RequireNonEmpty(accountNo, "accountNo");
        return (await GetPositionsAsync(accountNo, querySummary, ct)).Derivative?.ClosedPositions ?? [];
    }

    /// <summary>
    /// Open and closed derivative positions, or null when the account has none.
    /// <paramref name="querySummary"/> (default true) is sent to the server as is.
    /// </summary>
    public async Task<AllDerivativePosition?> GetDerivativePositionsAsync(string accountNo, CancellationToken ct = default, bool querySummary = true)
    {
        Validate.RequireNonEmpty(accountNo, "accountNo");
        return (await GetPositionsAsync(accountNo, querySummary, ct)).Derivative;
    }

    private async Task<Position> GetPositionsAsync(string accountNo, bool querySummary, CancellationToken ct)
    {
        var data = await _rest.GetAsync(Constants.EpPositions, PositionsParams(accountNo, querySummary), ct: ct);
        return Position.FromJson(Converter.Payload(data), accountNo);
    }

    /// <summary>
    /// Today's orders. <paramref name="symbol"/> and <paramref name="orderStatus"/> are sent only when they
    /// have a value, and the server applies them.
    /// </summary>
    public async Task<List<Order>> GetTodayOrdersAsync(
        string accountNo, CancellationToken ct = default, string? symbol = null, string? orderStatus = null)
    {
        Validate.RequireNonEmpty(accountNo, "accountNo");
        var today = IdGenerator.TodayDateStr();
        return await GetOrdersAsync(accountNo, today, today, symbol, orderStatus, ct);
    }

    /// <summary>
    /// Orders between two dates. <paramref name="symbol"/> and <paramref name="orderStatus"/> are sent only when
    /// they have a value, and the server applies them.
    /// </summary>
    public async Task<List<Order>> GetHistoricalOrdersAsync(
        string accountNo, string fromDate, string toDate, CancellationToken ct = default,
        string? symbol = null, string? orderStatus = null)
    {
        Validate.RequireNonEmpty(accountNo, "accountNo");
        Validate.RequireNonEmpty(fromDate, "fromDate");
        Validate.RequireNonEmpty(toDate, "toDate");
        return await GetOrdersAsync(accountNo, fromDate, toDate, symbol, orderStatus, ct);
    }

    private async Task<List<Order>> GetOrdersAsync(
        string accountNo, string fromDate, string toDate, string? symbol, string? orderStatus, CancellationToken ct)
    {
        var data = await _rest.GetAsync(Constants.EpOrderHistory, OrderBookParams(accountNo, fromDate, toDate, symbol, orderStatus), ct: ct);
        return OrderBook.FromJson(data).Orders;
    }

    public async Task<EquityPPMMR?> GetEquityPpmmrAsync(string accountNo, CancellationToken ct = default)
    {
        Validate.RequireNonEmpty(accountNo, "accountNo");
        var data = await GetPpmmrAsync(accountNo, ct);
        return PM.NonEmptyObject(data, "equity") is { } eq ? EquityPPMMR.FromJson(eq) : null;
    }

    public async Task<DerivativePPMMR?> GetDerivativePpmmrAsync(string accountNo, CancellationToken ct = default)
    {
        Validate.RequireNonEmpty(accountNo, "accountNo");
        var data = await GetPpmmrAsync(accountNo, ct);
        return PM.NonEmptyObject(data, "derivative") is { } der ? DerivativePPMMR.FromJson(der) : null;
    }

    private async Task<JsonElement> GetPpmmrAsync(string accountNo, CancellationToken ct) =>
        Converter.Payload(await _rest.GetAsync(Constants.EpAccountPpmmr, PpmmrParams(accountNo), ct: ct));

    private List<KeyValuePair<string, string>> BalanceParams(string accountNo) =>
        [new("clientId", _clientId), new("accountNo", accountNo)];

    private List<KeyValuePair<string, string>> PositionsParams(string accountNo, bool querySummary = true) =>
        [new("clientId", _clientId), new("accountNo", accountNo), new("querySummary", querySummary ? "true" : "false")];

    internal static List<KeyValuePair<string, string>> OrderBookParams(
        string accountNo, string fromDate, string toDate, string? symbol = null, string? orderStatus = null)
    {
        var query = new List<KeyValuePair<string, string>>
        {
            new("accountNo", accountNo),
            new("from", fromDate),
            new("to", toDate),
            new("pageIndex", Constants.DefaultPage.ToString()),
            new("pageSize", Constants.DefaultSize.ToString()),
        };
        // Optional filters: absent (or blank) keeps the request exactly as before. Values are URL-encoded by RestClient.
        if (!string.IsNullOrWhiteSpace(symbol)) query.Add(new("symbol", symbol.Trim()));
        if (!string.IsNullOrWhiteSpace(orderStatus)) query.Add(new("orderStatus", orderStatus.Trim()));
        return query;
    }

    private static List<KeyValuePair<string, string>> PpmmrParams(string accountNo) => [new("accountNo", accountNo)];
}
