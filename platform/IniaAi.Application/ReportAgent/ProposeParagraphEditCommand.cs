using ErrorOr;
using IniaAi.Application.Common.Dispatching;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// One <c>propose_paragraph_edit</c> call of Inia's, from turn <paramref name="TurnId"/> of the
/// report of run <paramref name="ExecutionId"/>. The caller has checked the turn's token; the
/// handler checks the arguments and records the change in the request's set.
/// </summary>
public sealed record ProposeParagraphEditCommand(
    string OrganizationId,
    string ExecutionId,
    string TurnId,
    string ParagraphId,
    string BaseSha256,
    string NewText,
    string Explanation,
    IReadOnlyList<ProposedFigureSource>? Sources) : IRequest<ErrorOr<ProposeParagraphEditResult>>;

/// <summary>
/// Where a figure the change adds comes from: a page of a run document
/// (<see cref="ReportAgentTools.FROM_DOCUMENT"/>), or the analyst's own figure from the
/// conversation (<see cref="ReportAgentTools.FROM_ANALYST"/>), shown as From you. Accept records an
/// analyst's figure in the revision with <paramref name="TurnId"/>, the turn that proposed it.
/// </summary>
public sealed record ProposedFigureSource(string Figure, string From, string? Document = null, int? Page = null, string? TurnId = null);

/// <param name="Message">The tool's answer to Inia, starting with OK.</param>
public sealed record ProposeParagraphEditResult(string SetId, string ItemId, string Message);
