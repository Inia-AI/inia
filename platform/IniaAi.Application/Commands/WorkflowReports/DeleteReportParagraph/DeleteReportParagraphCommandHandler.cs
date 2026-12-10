using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.Application.ReportAgent;

namespace IniaAi.Application.Commands.WorkflowReports.DeleteReportParagraph;

/// <summary>
/// Handles <see cref="DeleteReportParagraphCommand"/> by deleting a report paragraph through
/// <see cref="ReportParagraphWriter"/>, which checks the base and records the delete.
/// </summary>
public class DeleteReportParagraphCommandHandler : IRequestHandler<DeleteReportParagraphCommand, ErrorOr<Success>>
{
    private readonly ReportParagraphWriter _writer;

    public DeleteReportParagraphCommandHandler(ReportParagraphWriter writer)
    {
        _writer = writer;
    }

    /// <inheritdoc />
    public async Task<ErrorOr<Success>> Handle(DeleteReportParagraphCommand request, CancellationToken cancellationToken)
    {
        return await _writer.DeleteAsync(
            new ParagraphTarget(request.OrganizationId, request.Id, request.ParagraphId, request.UserId),
            request.BaseSha256,
            cancellationToken);
    }
}
