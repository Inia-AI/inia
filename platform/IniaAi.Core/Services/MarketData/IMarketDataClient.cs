using System.Text.Json.Nodes;

namespace IniaAi.Core.Services.MarketData;

/// <summary>
/// Market data for one ticker from the market data provider, with a key the caller supplies. The
/// answer holds only fixed fields: numbers, and short fields checked against a fixed shape, never
/// free text from the provider.
/// </summary>
public interface IMarketDataClient
{
    Task<MarketDataAnswer> GetAsync(string apiKey, MarketDataRequest request, CancellationToken cancellationToken);
}

/// <summary>The fixed kinds of market data. Append a new kind at the end.</summary>
public enum MarketDataKind
{
    Profile,
    PriceChange,
    IncomeStatement,
    BalanceSheet,
    CashFlow,
}

/// <param name="Ticker">A ticker the caller has checked for its shape.</param>
/// <param name="Quarterly">Statements by quarter instead of by year. Ignored for the other kinds.</param>
/// <param name="Periods">How many statements, newest first. Ignored for the other kinds.</param>
public sealed record MarketDataRequest(string Ticker, MarketDataKind Kind, bool Quarterly, int Periods);

public enum MarketDataOutcome
{
    Found,
    TickerNotFound,
    KeyRefused,
    Unavailable,
}

/// <param name="Data">The fixed fields, when <see cref="Outcome"/> is <see cref="MarketDataOutcome.Found"/>.</param>
public sealed record MarketDataAnswer(MarketDataOutcome Outcome, JsonNode? Data = null);
