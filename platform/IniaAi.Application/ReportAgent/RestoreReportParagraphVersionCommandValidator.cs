using FluentValidation;

namespace IniaAi.Application.ReportAgent;

public sealed class RestoreReportParagraphVersionCommandValidator : AbstractValidator<RestoreReportParagraphVersionCommand>
{
    public RestoreReportParagraphVersionCommandValidator()
    {
        _ = RuleFor(command => command.OrganizationId).NotEmpty();
        _ = RuleFor(command => command.UserId).NotEmpty();
        _ = RuleFor(command => command.ExecutionId).NotEmpty();
        _ = RuleFor(command => command.ParagraphId).NotEmpty();
        _ = RuleFor(command => command.Version)
            .GreaterThan(0)
            .WithMessage("There is no version 0 of a paragraph. Open History again and choose a version from its list.");
    }
}
