using ErrorOr;
using IniaAi.Application.Common.Dispatching;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// One <c>propose_workbook_edit</c> call of Inia's, from turn <paramref name="TurnId"/> of the
/// report of run <paramref name="ExecutionId"/>. The caller has checked the turn's token; the
/// handler checks the arguments and records the change in the request's set. No file travels in
/// the call: the round's end reads the file at <paramref name="OutPath"/>.
/// </summary>
/// <param name="RefuseNew">
/// The refusal to return in place of a write when the turn has used its workbook proposals: a
/// repeat still answers with the item it recorded, and any other call gets this error.
/// </param>
/// <param name="WithdrawnCells">The cells an earlier message of the draft changed and the analyst no longer wants, so the call may leave them out.</param>
public sealed record ProposeWorkbookEditCommand(
    string OrganizationId,
    string ExecutionId,
    string TurnId,
    string WorkbookId,
    string BaseSha256,
    string OutPath,
    IReadOnlyList<string> Cells,
    string Explanation,
    IReadOnlyList<string>? ParagraphIds,
    Error? RefuseNew = null,
    IReadOnlyList<string>? WithdrawnCells = null) : IRequest<ErrorOr<ProposeWorkbookEditResult>>;

/// <param name="Message">The tool's answer to Inia, starting with OK.</param>
/// <param name="ArgumentsSha256">The sha256 of the call's checked arguments, which the item keeps.</param>
/// <param name="Repeated">True when the item already held these arguments, so the call wrote nothing.</param>
public sealed record ProposeWorkbookEditResult(string SetId, string ItemId, string Message, string ArgumentsSha256, bool Repeated);
