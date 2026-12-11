using FluentValidation;

namespace IniaAi.Application.ReportAgent;

public sealed class RestoreReportProposalSetCommandValidator : AbstractValidator<RestoreReportProposalSetCommand>
{
    public RestoreReportProposalSetCommandValidator()
    {
        _ = RuleFor(command => command.OrganizationId).NotEmpty();
        _ = RuleFor(command => command.UserId).NotEmpty();
        _ = RuleFor(command => command.ExecutionId).NotEmpty();
        _ = RuleFor(command => command.SetId).NotEmpty();
    }
}
