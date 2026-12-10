using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.WebApi.Contracts.Responses.TokenUsage;

namespace IniaAi.Application.ReportAgent;

/// <summary>The organization's Inia spend this month and its caps.</summary>
public sealed record GetReportAgentSpendQuery(string OrganizationId, string UserId) : IRequest<ErrorOr<ReportAgentSpendDto>>;
