namespace IniaAi.WebApi.Contracts.Responses.TokenUsage;

/// <summary>The organization's spend on Inia this month (UTC) and the caps it runs under.</summary>
public sealed record ReportAgentSpendDto
{
    /// <summary>What the organization's messages to Inia recorded since the UTC month began, in USD.</summary>
    public decimal MonthSpentUsd { get; init; }

    /// <summary>The monthly cap an admin set, in USD; null when none is set.</summary>
    public decimal? MonthlyCapUsd { get; init; }

    /// <summary>The deployment's daily cap per organization, in USD.</summary>
    public decimal DailyCapUsd { get; init; }

    /// <summary>The name of the user who last set or cleared the monthly cap; null when nobody has.</summary>
    public string? MonthlyCapSetBy { get; init; }

    /// <summary>When the monthly cap was last set or cleared (UTC); null when nobody has.</summary>
    public DateTime? MonthlyCapSetAt { get; init; }
}
