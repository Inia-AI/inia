using FluentValidation;

namespace IniaAi.Application.ReportAgent;

public sealed class RestoreReportWorkbookVersionCommandValidator : AbstractValidator<RestoreReportWorkbookVersionCommand>
{
    public RestoreReportWorkbookVersionCommandValidator()
    {
        _ = RuleFor(command => command.OrganizationId).NotEmpty();
        _ = RuleFor(command => command.UserId).NotEmpty();
        _ = RuleFor(command => command.ExecutionId).NotEmpty();
        _ = RuleFor(command => command.DocumentId).NotEmpty();
        _ = RuleFor(command => command.Version)
            .GreaterThan(0)
            .WithMessage("There is no version 0 of a workbook. Open its versions again and choose a version from the list.");
    }
}
