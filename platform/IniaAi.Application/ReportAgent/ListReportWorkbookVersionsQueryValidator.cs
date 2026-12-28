using FluentValidation;

namespace IniaAi.Application.ReportAgent;

public sealed class ListReportWorkbookVersionsQueryValidator : AbstractValidator<ListReportWorkbookVersionsQuery>
{
    public ListReportWorkbookVersionsQueryValidator()
    {
        _ = RuleFor(query => query.OrganizationId).NotEmpty();
        _ = RuleFor(query => query.ExecutionId).NotEmpty();
        _ = RuleFor(query => query.DocumentId).NotEmpty();
    }
}
