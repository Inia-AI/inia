namespace IniaAi.Application.ReportAgent;

/// <summary>
/// How much Inia may call the platform's tools. Per turn: <see cref="CALLS_PER_TURN"/> calls of any
/// tool, and per tool the calls it carried out (a repeat not counted). Per organization, in any
/// minute: <see cref="CALLS_PER_ORGANIZATION_PER_MINUTE"/> calls, and
/// <see cref="MARKET_DATA_CALLS_PER_ORGANIZATION_PER_MINUTE"/> of <c>market_data</c>, to spare the
/// shared vendor quota. Every limit is counted from the audit rows
/// (<see cref="Domain.Entities.ReportAgent.ReportAgentToolCall"/>), so it holds across hosts. A call
/// over a limit is a tool error, so Inia can finish the turn.
/// </summary>
public static class ReportAgentToolLimits
{
    public const int CALLS_PER_TURN = 80;
    public const int PARAGRAPH_PROPOSALS_PER_TURN = 40;
    public const int WORKBOOK_PROPOSALS_PER_TURN = 20;
    public const int FX_RATE_CALLS_PER_TURN = 25;
    public const int MARKET_DATA_CALLS_PER_TURN = 15;
    public const int CALLS_PER_ORGANIZATION_PER_MINUTE = 120;
    public const int MARKET_DATA_CALLS_PER_ORGANIZATION_PER_MINUTE = 30;

    /// <summary>The largest request the MCP route reads: every call is small JSON, and a workbook proposal carries no file.</summary>
    public const int REQUEST_BODY_BYTES = 256 * 1024;

    /// <summary>The per-turn limit of each tool, and the words a refusal names it by.</summary>
    public static IReadOnlyDictionary<string, (int Limit, string What)> PerTurn { get; } = new Dictionary<string, (int, string)>
    {
        [ReportAgentTools.PROPOSE_PARAGRAPH_EDIT] = (PARAGRAPH_PROPOSALS_PER_TURN, "paragraph proposals"),
        [ReportAgentTools.PROPOSE_WORKBOOK_EDIT] = (WORKBOOK_PROPOSALS_PER_TURN, "workbook proposals"),
        [ReportAgentTools.FX_RATE] = (FX_RATE_CALLS_PER_TURN, "exchange rate lookups"),
        [ReportAgentTools.MARKET_DATA] = (MARKET_DATA_CALLS_PER_TURN, "market data lookups"),
    };

    /// <summary>The per-organization limit of a tool in any minute beside the calls of every tool, when it has one.</summary>
    public static IReadOnlyDictionary<string, int> PerOrganizationPerMinute { get; } = new Dictionary<string, int>
    {
        [ReportAgentTools.MARKET_DATA] = MARKET_DATA_CALLS_PER_ORGANIZATION_PER_MINUTE,
    };
}
