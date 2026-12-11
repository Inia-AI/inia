using System.Globalization;
using ErrorOr;

namespace IniaAi.Application.ReportAgent;

/// <summary>Why a message to Inia is refused, in the analyst's words.</summary>
public static class ReportAgentErrors
{
    public const string OFF_CODE = "ReportAgent.Off";
    public const string NOT_FOUND_CODE = "ReportAgent.ReportNotFound";
    public const string NOT_COMPLETED_CODE = "ReportAgent.RunNotCompleted";
    public const string PARAGRAPH_NOT_FOUND_CODE = "ReportAgent.ParagraphNotFound";
    public const string DOCUMENT_NOT_FOUND_CODE = "ReportAgent.DocumentNotFound";
    public const string PAGE_NOT_FOUND_CODE = "ReportAgent.PageNotFound";
    public const string SET_NOT_OPEN_CODE = "ReportAgent.ProposalSetNotOpen";
    public const string DAILY_SPEND_CAP_CODE = "ReportAgent.DailySpendCapReached";
    public const string MONTHLY_SPEND_CAP_CODE = "ReportAgent.MonthlySpendCapReached";

    private const string PAGE_NOT_FOUND = "{0} has no page {1}. Select the text on its page again, then send the message.";
    private const string DAILY_SPEND_CAP = "Your organization has reached its daily Inia spending cap of {0}, counting messages still running, so Inia takes messages again from {1}.";
    private const string MONTHLY_SPEND_CAP = "Your organization has reached its monthly Inia spending cap of {0}, counting messages still running, so Inia takes messages again from {1} unless an admin raises the cap.";
    private const string RESET_FORMAT = "HH:mm 'UTC on' d MMMM yyyy";
    private const string USD_FORMAT = "$#,0.00";

    public static Error Off => Error.Forbidden(
        OFF_CODE, "Inia is not available on this deployment. Ask your administrator to turn Inia on.");

    public static Error ReportNotFound => Error.NotFound(
        NOT_FOUND_CODE, "The report does not exist. Open the report from the list of reports and try again.");

    public static Error NotCompleted => Error.Conflict(
        NOT_COMPLETED_CODE, "Inia answers questions on a completed report, and this report's run has not completed. Ask again when the report is ready to review.");

    public static Error ParagraphNotFound => Error.Validation(
        PARAGRAPH_NOT_FOUND_CODE, "The paragraph your message points at is not in this report. Select the text in the report again, then send the message.");

    public static Error DocumentNotFound => Error.Validation(
        DOCUMENT_NOT_FOUND_CODE, "The document your message points at is not one of this report's documents. Select the text in the document again, then send the message.");

    public static Error SetNotOpen => Error.Validation(
        SET_NOT_OPEN_CODE, "Inia's earlier changes were accepted, discarded or overtaken by an edit, so this request cannot add to them. Send the request again on its own.");

    public static Error PageNotFound(string document, int page) => Error.Validation(
        PAGE_NOT_FOUND_CODE, string.Format(CultureInfo.InvariantCulture, PAGE_NOT_FOUND, document, page));

    public static Error DailySpendCapReached(decimal capUsd, DateTime resetsAt) => SpendCapReached(DAILY_SPEND_CAP_CODE, DAILY_SPEND_CAP, capUsd, resetsAt);

    public static Error MonthlySpendCapReached(decimal capUsd, DateTime resetsAt) => SpendCapReached(MONTHLY_SPEND_CAP_CODE, MONTHLY_SPEND_CAP, capUsd, resetsAt);

    private static Error SpendCapReached(string code, string text, decimal capUsd, DateTime resetsAt) => Error.Conflict(
        code,
        string.Format(
            CultureInfo.InvariantCulture,
            text,
            capUsd.ToString(USD_FORMAT, CultureInfo.InvariantCulture),
            resetsAt.ToString(RESET_FORMAT, CultureInfo.InvariantCulture)));
}
