using System.Globalization;
using ErrorOr;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// Why <c>fx_rate</c> or <c>market_data</c> gives no answer. Each is a tool error for Inia, written
/// <c>CODE: problem. Next step.</c>, under 600 characters, its code the error's code. None quotes a
/// value Inia sent except a date that has been read as a date.
/// </summary>
public static class ReportLookupErrors
{
    public const string INPUT_INVALID = ReportProposalErrors.INPUT_INVALID;
    public const string CURRENCY_UNKNOWN = "CURRENCY_UNKNOWN";
    public const string DATE_OUTSIDE_PERIOD = "DATE_OUTSIDE_PERIOD";
    public const string DATE_IN_FUTURE = "DATE_IN_FUTURE";
    public const string SOURCE_UNAVAILABLE = "SOURCE_UNAVAILABLE";
    public const string TICKER_INVALID = "TICKER_INVALID";
    public const string TICKER_NOT_FOUND = "TICKER_NOT_FOUND";
    public const string KEY_MISSING = "KEY_MISSING";
    public const string KEY_REFUSED = "KEY_REFUSED";


    public static Error CurrencyUnknown(string field) => Tool(
        CURRENCY_UNKNOWN, $"{field} is not an ISO 4217 code in use. Send the three capital letters of the currency, such as GBP, USD or EUR, and call again.");

    public static Error SameCurrency => Tool(
        INPUT_INVALID, "from and to are the same currency, whose rate is 1. Do not look it up.");

    public static Error DateUnreadable => Tool(
        INPUT_INVALID, "date is not a date written YYYY-MM-DD. Send it as 2024-12-31 and call again.");

    public static Error DateOutsidePeriod(DateOnly date, ReportPeriod period) => Tool(
        DATE_OUTSIDE_PERIOD,
        string.Format(
            CultureInfo.InvariantCulture,
            "{0} is outside the report period, {1} to {2}. Use a date in the period, or tell the analyst that the rate they need is outside it.",
            date.ToString(ReportAgentTools.DATE_FORMAT, CultureInfo.InvariantCulture),
            period.Start.ToString(ReportAgentTools.DATE_FORMAT, CultureInfo.InvariantCulture),
            period.End.ToString(ReportAgentTools.DATE_FORMAT, CultureInfo.InvariantCulture)));

    public static Error DateInFuture(DateOnly date) => Tool(
        DATE_IN_FUTURE,
        string.Format(
            CultureInfo.InvariantCulture,
            "{0} is in the future, so it has no rate yet. Use today's date or an earlier one.",
            date.ToString(ReportAgentTools.DATE_FORMAT, CultureInfo.InvariantCulture)));

    public static Error RatesNotSetUp => Tool(
        SOURCE_UNAVAILABLE, "this deployment has no exchange rate service set up, so no rate can be looked up. Tell the analyst that the rate could not be looked up.");

    public static Error RateUnavailable => Tool(
        SOURCE_UNAVAILABLE, "the exchange rate service gave no rate for this pair and date. Try once more; if it fails again, tell the analyst that the rate could not be looked up.");

    public static Error TickerInvalid => Tool(
        TICKER_INVALID, "ticker is not a ticker: use capital letters, digits, dots and hyphens, up to 12 characters, such as AAPL or VOD.L. There is no search, so send a ticker you know, or ask the analyst for it.");

    public static Error KindUnknown => Tool(
        INPUT_INVALID, "kind is not one of profile, price_change, income_statement, balance_sheet and cash_flow. Send one of them and call again.");

    public static Error PeriodUnknown => Tool(
        INPUT_INVALID, "period is not annual or quarter. Send one of them, or leave it out for annual, and call again.");

    public static Error PeriodsOutOfRange => Tool(
        INPUT_INVALID, string.Format(CultureInfo.InvariantCulture, "periods is not a number from 1 to {0}. Send one in that range, or leave it out for 3, and call again.", ReportAgentTools.MAX_PERIODS));

    public static Error TickerNotFound => Tool(
        TICKER_NOT_FOUND, "the market data provider has no data of this kind for this ticker. Check the ticker, or ask the analyst for it; there is no search.");

    public static Error KeyMissing => Tool(
        KEY_MISSING, "this organization has no market data key, so market data cannot be looked up. Tell the analyst that an admin of the organization can add one under Administration, Stored keys, named FmpApiKey.");

    public static Error KeyUnreadable => Tool(
        KEY_MISSING, "this organization's market data key cannot be read, so market data cannot be looked up. Tell the analyst that an admin of the organization sets it again under Administration, Stored keys.");

    public static Error KeyRefused => Tool(
        KEY_REFUSED, "the market data provider refused this organization's key, or its plan does not cover this data. Tell the analyst that an admin of the organization checks the key named FmpApiKey under Administration, Stored keys.");

    public static Error MarketDataUnavailable => Tool(
        SOURCE_UNAVAILABLE, "the market data provider did not answer. Try once more; if it fails again, tell the analyst that the market data could not be looked up.");

    private static Error Tool(string code, string problemAndNextStep)
    {
        return Error.Validation(code, $"{code}: {problemAndNextStep}");
    }
}
