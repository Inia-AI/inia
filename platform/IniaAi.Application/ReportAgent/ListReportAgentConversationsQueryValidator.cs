using FluentValidation;

namespace IniaAi.Application.ReportAgent;

public sealed class ListReportAgentConversationsQueryValidator : AbstractValidator<ListReportAgentConversationsQuery>
{
    public ListReportAgentConversationsQueryValidator()
    {
        _ = RuleFor(query => query.OrganizationId).NotEmpty();
        _ = RuleFor(query => query.UserId).NotEmpty();
        _ = RuleFor(query => query.ExecutionId).NotEmpty();
    }
}
