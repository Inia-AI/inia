using FluentValidation;

namespace IniaAi.Application.ReportAgent;

public sealed class GetReportAgentConversationQueryValidator : AbstractValidator<GetReportAgentConversationQuery>
{
    public GetReportAgentConversationQueryValidator()
    {
        _ = RuleFor(query => query.OrganizationId).NotEmpty();
        _ = RuleFor(query => query.UserId).NotEmpty();
        _ = RuleFor(query => query.ExecutionId).NotEmpty();
        _ = RuleFor(query => query.ConversationId).NotEmpty();
    }
}
