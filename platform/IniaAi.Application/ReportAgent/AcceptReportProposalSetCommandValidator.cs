using FluentValidation;

namespace IniaAi.Application.ReportAgent;

public sealed class AcceptReportProposalSetCommandValidator : AbstractValidator<AcceptReportProposalSetCommand>
{
    public AcceptReportProposalSetCommandValidator()
    {
        _ = RuleFor(command => command.OrganizationId).NotEmpty();
        _ = RuleFor(command => command.UserId).NotEmpty();
        _ = RuleFor(command => command.ExecutionId).NotEmpty();
        _ = RuleFor(command => command.SetId).NotEmpty();
        _ = RuleFor(command => command.Request.Version)
            .NotEmpty()
            .WithMessage("The request does not say which version of the changes you saw. Open the conversation again, then accept.");
    }
}
