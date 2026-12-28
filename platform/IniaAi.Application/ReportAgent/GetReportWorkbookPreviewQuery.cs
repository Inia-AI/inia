using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.WebApi.Contracts.Responses.WorkflowReports;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// The sheets around the cells that differ between document <paramref name="DocumentId"/>, a version of an output
/// workbook of run <paramref name="ExecutionId"/>, and document <paramref name="ChangedDocumentId"/>, a workbook Inia
/// proposed for that version or another version of the same workbook.
/// </summary>
public sealed record GetReportWorkbookPreviewQuery(
    string OrganizationId,
    string ExecutionId,
    string DocumentId,
    string ChangedDocumentId) : IRequest<ErrorOr<ReportWorkbookPreviewDto>>;
