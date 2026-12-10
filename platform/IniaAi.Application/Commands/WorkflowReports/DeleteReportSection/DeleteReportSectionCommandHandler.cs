using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.Application.ReportAgent;

namespace IniaAi.Application.Commands.WorkflowReports.DeleteReportSection;

/// <summary>
/// Handles <see cref="DeleteReportSectionCommand"/> by removing a report section and its paragraphs
/// through <see cref="ReportParagraphWriter"/>, which records each paragraph's delete.
/// </summary>
public class DeleteReportSectionCommandHandler : IRequestHandler<DeleteReportSectionCommand, ErrorOr<Success>>
{
    private readonly ReportParagraphWriter _writer;

    public DeleteReportSectionCommandHandler(ReportParagraphWriter writer)
    {
        _writer = writer;
    }

    /// <inheritdoc />
    public async Task<ErrorOr<Success>> Handle(DeleteReportSectionCommand request, CancellationToken cancellationToken)
    {
        return await _writer.DeleteSectionAsync(request.OrganizationId, request.Id, request.SectionId, request.UserId, cancellationToken);
    }
}
