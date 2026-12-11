using System.Globalization;
using ErrorOr;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// Why the MCP route refuses a call before its tool runs: the turn, the report, the analyst's
/// access or a limit. Each is a tool error for Inia, written <c>CODE: problem. Next step.</c>, under
/// 600 characters, its code the error's code.
/// </summary>
public static class ReportAgentToolErrors
{
    public const string TURN_CLOSED = ReportProposalErrors.TURN_CLOSED;
    public const string REPORT_UNAVAILABLE = "REPORT_UNAVAILABLE";
    public const string ACCESS_ENDED = "ACCESS_ENDED";
    public const string BUDGET_USED = "BUDGET_USED";
    public const string RATE_LIMITED = "RATE_LIMITED";

    public static Error TurnClosed => Tool(
        TURN_CLOSED, "this request has ended or was stopped, so no tool can be called for it. Stop now and answer the analyst.");

    public static Error ReportUnavailable => Tool(
        REPORT_UNAVAILABLE, "this report is being run again, was deleted or can no longer be read, so no tool can be called for it. Stop now and tell the analyst.");

    public static Error AccessEnded => Tool(
        ACCESS_ENDED, "the analyst who asked no longer has access to this report, so no tool can be called for them. Stop now.");

    public static Error BudgetUsed(int limit, string what) => Tool(
        BUDGET_USED, string.Format(CultureInfo.InvariantCulture, "this request has used its {0} {1}. Finish with what you have, and tell the analyst what is left to do.", limit, what));

    public static Error RateLimited(int limit, string what) => Tool(
        RATE_LIMITED, string.Format(CultureInfo.InvariantCulture, "this organization made {0} {1} in the last minute. Wait a minute and call again, or finish and tell the analyst.", limit, what));

    private static Error Tool(string code, string problemAndNextStep)
    {
        return Error.Validation(code, $"{code}: {problemAndNextStep}");
    }
}
