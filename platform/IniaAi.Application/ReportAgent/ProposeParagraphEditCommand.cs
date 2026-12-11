using ErrorOr;
using IniaAi.Application.Common.Dispatching;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// One <c>propose_paragraph_edit</c> call of Inia's, from turn <paramref name="TurnId"/> of the
/// report of run <paramref name="ExecutionId"/>. The caller has checked the turn's token; the
/// handler checks the arguments and records the change in the request's set.
/// </summary>
/// <param name="RefuseNew">
/// The refusal to return in place of a write when the turn has used its proposals: a repeat still
/// answers with the item it recorded, and any other call gets this error.
/// </param>
public sealed record ProposeParagraphEditCommand(
    string OrganizationId,
    string ExecutionId,
    string TurnId,
    string ParagraphId,
    string BaseSha256,
    string NewText,
    string Explanation,
    IReadOnlyList<ProposedFigureSource>? Sources,
    Error? RefuseNew = null) : IRequest<ErrorOr<ProposeParagraphEditResult>>;

/// <summary>
/// Where a figure the change adds comes from: a page of a run document
/// (<see cref="ReportAgentTools.FROM_DOCUMENT"/>), or the analyst's own figure from the
/// conversation (<see cref="ReportAgentTools.FROM_ANALYST"/>), shown as From you. Accept records an
/// analyst's figure in the revision with <paramref name="TurnId"/>, the turn that proposed it.
/// </summary>
public sealed record ProposedFigureSource(string Figure, string From, string? Document = null, int? Page = null, string? TurnId = null);

/// <param name="Message">The tool's answer to Inia, starting with OK.</param>
/// <param name="ArgumentsSha256">The sha256 of the call's checked arguments, which the item keeps.</param>
/// <param name="Repeated">True when the item already held these arguments, so the call wrote nothing.</param>
public sealed record ProposeParagraphEditResult(string SetId, string ItemId, string Message, string ArgumentsSha256, bool Repeated);
