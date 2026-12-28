using ErrorOr;
using IniaAi.Application.Common.Dispatching;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// The analyst makes version <paramref name="Version"/> of the output workbook that document
/// <paramref name="DocumentId"/> of run <paramref name="ExecutionId"/> is a version of current
/// again, as its next version.
/// </summary>
public sealed record RestoreReportWorkbookVersionCommand(
    string OrganizationId,
    string UserId,
    string ExecutionId,
    string DocumentId,
    int Version,
    int? CurrentVersion) : IRequest<ErrorOr<Success>>;
