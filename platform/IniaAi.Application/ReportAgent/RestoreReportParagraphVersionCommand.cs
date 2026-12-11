using ErrorOr;
using IniaAi.Application.Common.Dispatching;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// The analyst makes version <paramref name="Version"/> of paragraph <paramref name="ParagraphId"/>
/// of the report of run <paramref name="ExecutionId"/> its current text.
/// </summary>
public sealed record RestoreReportParagraphVersionCommand(
    string OrganizationId,
    string UserId,
    string ExecutionId,
    string ParagraphId,
    int Version,
    string? BaseSha256) : IRequest<ErrorOr<Success>>;
