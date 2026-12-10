using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.WebApi.Contracts.Responses.TokenUsage;

namespace IniaAi.Application.ReportAgent;

/// <summary>Sets the organization's monthly Inia spending cap, or clears it when <paramref name="MonthlyCapUsd"/> is null.</summary>
public sealed record SetReportAgentMonthlyCapCommand(string OrganizationId, string UserId, decimal? MonthlyCapUsd)
    : IRequest<ErrorOr<ReportAgentSpendDto>>;
