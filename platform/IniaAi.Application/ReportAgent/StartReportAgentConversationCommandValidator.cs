using FluentValidation;

namespace IniaAi.Application.ReportAgent;

public sealed class StartReportAgentConversationCommandValidator : AbstractValidator<StartReportAgentConversationCommand>
{
    public StartReportAgentConversationCommandValidator()
    {
        _ = RuleFor(command => command.OrganizationId).NotEmpty();
        _ = RuleFor(command => command.UserId).NotEmpty();
        _ = RuleFor(command => command.ExecutionId).NotEmpty();
    }
}
