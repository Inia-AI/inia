using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace IniaAi.Core.Services.MarketData;

/// <summary>
/// The Financial Modeling Prep client for the fixed kinds of <see cref="MarketDataKind"/>. Each
/// call waits at most <see cref="TIMEOUT_SECONDS"/> seconds and reads at most
/// <see cref="MAX_RESPONSE_BYTES"/>. It copies only the fields each kind lists: numbers, and the
/// short fields whose shape it checks (a date, a fiscal year, a period, a currency code, an
/// exchange, a sector from the provider's fixed list, and a company name cut to plain characters).
/// A business description or any other text the provider sends is dropped. Its logs hold the kind,
/// the status and the duration, never the ticker or the key.
/// </summary>
public sealed partial class FmpMarketDataClient : IMarketDataClient
{
    public const string BASE_URL = "https://financialmodelingprep.com/stable/";
    public const int TIMEOUT_SECONDS = 10;
    public const int MAX_RESPONSE_BYTES = 1024 * 1024;
    public const int NAME_MAX_LENGTH = 100;

    private const string ANNUAL = "annual";
    private const string QUARTER = "quarter";
    private const string NAME = "name";
    private const string EXCHANGE = "exchange";
    private const string CURRENCY = "currency";
    private const string SECTOR = "sector";
    private const string DATE = "date";
    private const string FISCAL_YEAR = "fiscalYear";
    private const string PERIOD = "period";
    private const string REPORTED_CURRENCY = "reportedCurrency";

    private static readonly IReadOnlyList<string> _sectors =
    [
        "Basic Materials", "Communication Services", "Consumer Cyclical", "Consumer Defensive", "Energy",
        "Financial Services", "Healthcare", "Industrials", "Real Estate", "Technology", "Utilities",
    ];

    private static readonly IReadOnlyList<string> _profileNumbers = ["price", "marketCap", "beta", "lastDividend"];

    private static readonly IReadOnlyList<string> _priceChanges = ["1D", "5D", "1M", "3M", "6M", "ytd", "1Y", "3Y", "5Y", "10Y", "max"];

    private static readonly IReadOnlyList<string> _incomeStatement =
    [
        "revenue", "costOfRevenue", "grossProfit", "researchAndDevelopmentExpenses", "generalAndAdministrativeExpenses",
        "sellingAndMarketingExpenses", "sellingGeneralAndAdministrativeExpenses", "otherExpenses", "operatingExpenses",
        "costAndExpenses", "netInterestIncome", "interestIncome", "interestExpense", "depreciationAndAmortization", "ebitda",
        "ebit", "nonOperatingIncomeExcludingInterest", "operatingIncome", "totalOtherIncomeExpensesNet", "incomeBeforeTax",
        "incomeTaxExpense", "netIncomeFromContinuingOperations", "netIncomeFromDiscontinuedOperations",
        "otherAdjustmentsToNetIncome", "netIncome", "netIncomeDeductions", "bottomLineNetIncome", "eps", "epsDiluted",
        "weightedAverageShsOut", "weightedAverageShsOutDil",
    ];

    private static readonly IReadOnlyList<string> _balanceSheet =
    [
        "cashAndCashEquivalents", "shortTermInvestments", "cashAndShortTermInvestments", "netReceivables",
        "accountsReceivables", "otherReceivables", "inventory", "prepaids", "otherCurrentAssets", "totalCurrentAssets",
        "propertyPlantEquipmentNet", "goodwill", "intangibleAssets", "goodwillAndIntangibleAssets", "longTermInvestments",
        "taxAssets", "otherNonCurrentAssets", "totalNonCurrentAssets", "otherAssets", "totalAssets", "totalPayables",
        "accountPayables", "otherPayables", "accruedExpenses", "shortTermDebt", "capitalLeaseObligationsCurrent",
        "taxPayables", "deferredRevenue", "otherCurrentLiabilities", "totalCurrentLiabilities", "longTermDebt",
        "capitalLeaseObligationsNonCurrent", "deferredRevenueNonCurrent", "deferredTaxLiabilitiesNonCurrent",
        "otherNonCurrentLiabilities", "totalNonCurrentLiabilities", "otherLiabilities", "capitalLeaseObligations",
        "totalLiabilities", "treasuryStock", "preferredStock", "commonStock", "retainedEarnings", "additionalPaidInCapital",
        "accumulatedOtherComprehensiveIncomeLoss", "otherTotalStockholdersEquity", "totalStockholdersEquity", "totalEquity",
        "minorityInterest", "totalLiabilitiesAndTotalEquity", "totalInvestments", "totalDebt", "netDebt",
    ];

    private static readonly IReadOnlyList<string> _cashFlow =
    [
        "netIncome", "depreciationAndAmortization", "deferredIncomeTax", "stockBasedCompensation", "changeInWorkingCapital",
        "accountsReceivables", "inventory", "accountsPayables", "otherWorkingCapital", "otherNonCashItems",
        "netCashProvidedByOperatingActivities", "investmentsInPropertyPlantAndEquipment", "acquisitionsNet",
        "purchasesOfInvestments", "salesMaturitiesOfInvestments", "otherInvestingActivities",
        "netCashProvidedByInvestingActivities", "netDebtIssuance", "longTermNetDebtIssuance", "shortTermNetDebtIssuance",
        "netStockIssuance", "netCommonStockIssuance", "commonStockIssuance", "commonStockRepurchased",
        "netPreferredStockIssuance", "netDividendsPaid", "commonDividendsPaid", "preferredDividendsPaid",
        "otherFinancingActivities", "netCashProvidedByFinancingActivities", "effectOfForexChangesOnCash", "netChangeInCash",
        "cashAtEndOfPeriod", "cashAtBeginningOfPeriod", "operatingCashFlow", "capitalExpenditure", "freeCashFlow",
        "incomeTaxesPaid", "interestPaid",
    ];

    private readonly HttpClient _http;
    private readonly ILogger<FmpMarketDataClient> _logger;

    public FmpMarketDataClient(HttpClient http, ILogger<FmpMarketDataClient> logger)
    {
        _http = http;
        _http.BaseAddress ??= new Uri(BASE_URL);
        _http.MaxResponseContentBufferSize = MAX_RESPONSE_BYTES;
        _logger = logger;
    }

    public async Task<MarketDataAnswer> GetAsync(string apiKey, MarketDataRequest request, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(TIMEOUT_SECONDS));
        try
        {
            using HttpResponseMessage response = await _http.GetAsync(PathOf(apiKey, request), timeout.Token);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.PaymentRequired or HttpStatusCode.Forbidden)
            {
                _logger.LogWarning("The market data provider refused the key for a {Kind} lookup: status {Status}", request.Kind, (int)response.StatusCode);
                return new MarketDataAnswer(MarketDataOutcome.KeyRefused);
            }

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("The market data provider answered a {Kind} lookup with status {Status}", request.Kind, (int)response.StatusCode);
                return new MarketDataAnswer(MarketDataOutcome.Unavailable);
            }

            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token));
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                _logger.LogWarning("The market data provider answered a {Kind} lookup with a {ValueKind} in place of a list", request.Kind, document.RootElement.ValueKind);
                return new MarketDataAnswer(MarketDataOutcome.Unavailable);
            }

            JsonNode? data = Fields(document.RootElement, request);
            return data is null ? new MarketDataAnswer(MarketDataOutcome.TickerNotFound) : new MarketDataAnswer(MarketDataOutcome.Found, data);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("The market data provider did not answer a {Kind} lookup in {TimeoutSeconds} seconds", request.Kind, TIMEOUT_SECONDS);
            return new MarketDataAnswer(MarketDataOutcome.Unavailable);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException)
        {
            _logger.LogWarning("A {Kind} lookup at the market data provider failed: {ExceptionType}", request.Kind, exception.GetType().Name);
            return new MarketDataAnswer(MarketDataOutcome.Unavailable);
        }
    }

    private static string PathOf(string apiKey, MarketDataRequest request)
    {
        string symbol = Uri.EscapeDataString(request.Ticker);
        string key = Uri.EscapeDataString(apiKey);
        string statement = string.Format(
            CultureInfo.InvariantCulture,
            "?symbol={0}&period={1}&limit={2}&apikey={3}",
            symbol,
            request.Quarterly ? QUARTER : ANNUAL,
            request.Periods,
            key);
        return request.Kind switch
        {
            MarketDataKind.Profile => $"profile?symbol={symbol}&apikey={key}",
            MarketDataKind.PriceChange => $"stock-price-change?symbol={symbol}&apikey={key}",
            MarketDataKind.IncomeStatement => "income-statement" + statement,
            MarketDataKind.BalanceSheet => "balance-sheet-statement" + statement,
            MarketDataKind.CashFlow => "cash-flow-statement" + statement,
            _ => throw new ArgumentOutOfRangeException(nameof(request), "A market data kind has no path."),
        };
    }

    /// <summary>The fixed fields of the provider's list, or null when it holds nothing for the ticker.</summary>
    private static JsonNode? Fields(JsonElement root, MarketDataRequest request)
    {
        List<JsonElement> items = [.. root.EnumerateArray().Where(static item => item.ValueKind == JsonValueKind.Object)];
        if (items.Count == 0)
        {
            return null;
        }

        return request.Kind switch
        {
            MarketDataKind.Profile => Profile(items[0]),
            MarketDataKind.PriceChange => Numbers(items[0], _priceChanges),
            MarketDataKind.IncomeStatement => Statements(items, _incomeStatement, request.Periods),
            MarketDataKind.BalanceSheet => Statements(items, _balanceSheet, request.Periods),
            MarketDataKind.CashFlow => Statements(items, _cashFlow, request.Periods),
            _ => null,
        };
    }

    private static JsonObject Profile(JsonElement item)
    {
        JsonObject profile = Numbers(item, _profileNumbers);
        profile[NAME] = NameOf(item);
        profile[EXCHANGE] = Checked(item, EXCHANGE, ExchangeRegex());
        profile[CURRENCY] = Checked(item, CURRENCY, CurrencyRegex());
        profile[SECTOR] = Text(item, SECTOR) is string sector && _sectors.Contains(sector, StringComparer.Ordinal) ? sector : null;
        return profile;
    }

    private static JsonArray Statements(List<JsonElement> items, IReadOnlyList<string> fields, int periods)
    {
        var statements = new JsonArray();
        foreach (JsonElement item in items.Take(periods))
        {
            var statement = new JsonObject
            {
                [DATE] = Checked(item, DATE, DateRegex()),
                [FISCAL_YEAR] = Checked(item, FISCAL_YEAR, FiscalYearRegex()),
                [PERIOD] = Checked(item, PERIOD, PeriodRegex()),
                [REPORTED_CURRENCY] = Checked(item, REPORTED_CURRENCY, CurrencyRegex()),
            };
            AddNumbers(statement, item, fields);
            statements.Add(statement);
        }

        return statements;
    }

    private static JsonObject Numbers(JsonElement item, IReadOnlyList<string> fields)
    {
        var numbers = new JsonObject();
        AddNumbers(numbers, item, fields);
        return numbers;
    }

    /// <summary>Adds the listed fields that hold a number, in the order listed; any other field is left out.</summary>
    private static void AddNumbers(JsonObject target, JsonElement item, IReadOnlyList<string> fields)
    {
        foreach (string field in fields)
        {
            if (item.TryGetProperty(field, out JsonElement value) && value.ValueKind == JsonValueKind.Number)
            {
                target[field] = value.TryGetDecimal(out decimal exact) ? JsonValue.Create(exact) : JsonValue.Create(value.GetDouble());
            }
        }
    }

    /// <summary>The company name, cut to letters, digits, spaces and plain punctuation and to <see cref="NAME_MAX_LENGTH"/> characters.</summary>
    private static string? NameOf(JsonElement item)
    {
        if (Text(item, "companyName") is not string name)
        {
            return null;
        }

        string plain = new([.. name.Where(static character => char.IsLetterOrDigit(character) || character is ' ' or '.' or ',' or '&' or '\'' or '-' or '(' or ')' or '/')]);
        plain = plain.Trim();
        if (plain.Length > NAME_MAX_LENGTH)
        {
            plain = plain[..NAME_MAX_LENGTH].TrimEnd();
        }

        return plain.Length == 0 ? null : plain;
    }

    private static string? Checked(JsonElement item, string field, Regex shape)
    {
        string? value = item.TryGetProperty(field, out JsonElement element) && element.ValueKind == JsonValueKind.Number
            ? element.GetRawText()
            : Text(item, field);
        return value is not null && shape.IsMatch(value) ? value : null;
    }

    private static string? Text(JsonElement item, string field)
    {
        return item.TryGetProperty(field, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    [GeneratedRegex("^[A-Z]{3}$")]
    private static partial Regex CurrencyRegex();

    [GeneratedRegex("^[A-Z0-9][A-Z0-9._-]{0,19}$")]
    private static partial Regex ExchangeRegex();

    [GeneratedRegex("^[0-9]{4}-[0-9]{2}-[0-9]{2}$")]
    private static partial Regex DateRegex();

    [GeneratedRegex("^[0-9]{4}$")]
    private static partial Regex FiscalYearRegex();

    [GeneratedRegex("^(FY|Q[1-4]|H[12])$")]
    private static partial Regex PeriodRegex();
}
