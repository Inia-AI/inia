using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.WebApi.Contracts.Responses.WorkflowReports;

namespace IniaAi.Application.ReportAgent;

/// <summary>The versions of the output workbook that document <paramref name="DocumentId"/> of run <paramref name="ExecutionId"/> is a version of, newest first.</summary>
public sealed record ListReportWorkbookVersionsQuery(
    string OrganizationId,
    string ExecutionId,
    string DocumentId) : IRequest<ErrorOr<List<ReportWorkbookVersionDto>>>;
