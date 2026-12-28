using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.WebApi.Contracts.Responses.WorkflowReports;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// A test hook: records a request to Inia on the completed report of run <paramref name="ExecutionId"/>
/// and proposes <see cref="SeedReportProposalSetRequest.Items"/> through the real
/// <see cref="ProposeParagraphEditCommand"/>, and <see cref="SeedReportProposalSetRequest.Workbooks"/>
/// through the real <see cref="ProposeWorkbookEditCommand"/> and the round-end check, with no model
/// call, so a set can be accepted, discarded or made stale by hand. Served only to a development host.
/// </summary>
public sealed record SeedReportProposalSetCommand(
    string OrganizationId,
    string UserId,
    string ExecutionId,
    SeedReportProposalSetRequest Request) : IRequest<ErrorOr<ReportAgentTurnDto>>;

/// <summary>The request a seeded set answers, and the changes Inia would have proposed for it.</summary>
public sealed record SeedReportProposalSetRequest
{
    /// <summary>The analyst's request the set answers.</summary>
    public string Message { get; init; } = "Seeded request: no model was called.";

    /// <summary>The changes, each against the paragraph's current text.</summary>
    public IReadOnlyList<SeedReportProposalItem> Items { get; init; } = [];

    /// <summary>The workbook changes, each against the workbook's current version, checked as the end of a round checks them.</summary>
    public IReadOnlyList<SeedReportProposalWorkbook> Workbooks { get; init; } = [];
}

/// <summary>One proposed workbook change of a seeded set, with the edited file Inia would have left in out/.</summary>
public sealed record SeedReportProposalWorkbook
{
    /// <summary>The run's output workbook.</summary>
    public string WorkbookId { get; init; } = string.Empty;

    /// <summary>The edited workbook's bytes, in base64.</summary>
    public string FileBase64 { get; init; } = string.Empty;

    public IReadOnlyList<string> Cells { get; init; } = [];

    public string Explanation { get; init; } = string.Empty;

    public IReadOnlyList<string>? ParagraphIds { get; init; }
}

/// <summary>One proposed change of a seeded set.</summary>
public sealed record SeedReportProposalItem
{
    public string ParagraphId { get; init; } = string.Empty;

    public string NewText { get; init; } = string.Empty;

    public string Explanation { get; init; } = string.Empty;

    public IReadOnlyList<ProposedFigureSource>? Sources { get; init; }
}
