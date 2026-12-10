using FluentValidation;

namespace IniaAi.Application.ReportAgent;

public sealed class GetReportAgentSpendQueryValidator : AbstractValidator<GetReportAgentSpendQuery>
{
    public GetReportAgentSpendQueryValidator()
    {
        _ = RuleFor(query => query.OrganizationId).NotEmpty();
        _ = RuleFor(query => query.UserId).NotEmpty();
    }
}
