namespace IniaAi.WebApi.Contracts.Requests.TokenUsage;

/// <summary>Sets or clears the organization's monthly cap on what its messages to Inia spend.</summary>
public sealed record SetReportAgentMonthlyCapRequest
{
    /// <summary>The cap in USD, with at most two decimals; null clears it, so only the daily cap applies.</summary>
    public decimal? MonthlyCapUsd { get; init; }
}
