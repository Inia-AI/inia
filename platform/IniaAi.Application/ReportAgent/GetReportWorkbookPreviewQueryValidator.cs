using FluentValidation;

namespace IniaAi.Application.ReportAgent;

public sealed class GetReportWorkbookPreviewQueryValidator : AbstractValidator<GetReportWorkbookPreviewQuery>
{
    private const string CHANGED_FILE = "changedFileId";

    public GetReportWorkbookPreviewQueryValidator()
    {
        _ = RuleFor(query => query.OrganizationId).NotEmpty();
        _ = RuleFor(query => query.ExecutionId).NotEmpty();
        _ = RuleFor(query => query.DocumentId).NotEmpty();
        _ = RuleFor(query => query.ChangedDocumentId)
            .Cascade(CascadeMode.Stop)
            .NotEmpty()
            .NotEqual(query => query.DocumentId)
            .OverridePropertyName(CHANGED_FILE)
            .WithMessage("A preview compares two files of one workbook. Name another file than the first.");
    }
}
