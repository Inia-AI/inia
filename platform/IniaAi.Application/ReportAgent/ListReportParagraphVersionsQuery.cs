using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.WebApi.Contracts.Responses.WorkflowReports;

namespace IniaAi.Application.ReportAgent;

/// <summary>The History of paragraph <paramref name="ParagraphId"/> of the report of run <paramref name="ExecutionId"/>: its versions, newest first.</summary>
public sealed record ListReportParagraphVersionsQuery(
    string OrganizationId,
    string ExecutionId,
    string ParagraphId) : IRequest<ErrorOr<List<ReportParagraphVersionDto>>>;
