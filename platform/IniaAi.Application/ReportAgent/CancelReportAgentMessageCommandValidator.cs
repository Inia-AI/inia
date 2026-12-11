using FluentValidation;

namespace IniaAi.Application.ReportAgent;

public sealed class CancelReportAgentMessageCommandValidator : AbstractValidator<CancelReportAgentMessageCommand>
{
    public CancelReportAgentMessageCommandValidator()
    {
        _ = RuleFor(command => command.OrganizationId).NotEmpty();
        _ = RuleFor(command => command.UserId).NotEmpty();
        _ = RuleFor(command => command.ExecutionId).NotEmpty();
        _ = RuleFor(command => command.ConversationId).NotEmpty();
        _ = RuleFor(command => command.TurnId).NotEmpty();
    }
}
