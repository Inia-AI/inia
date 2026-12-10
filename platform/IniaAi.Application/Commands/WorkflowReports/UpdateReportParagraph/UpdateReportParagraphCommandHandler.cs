using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.Application.ReportAgent;
using IniaAi.Domain.Enums;

namespace IniaAi.Application.Commands.WorkflowReports.UpdateReportParagraph;

/// <summary>
/// Handles <see cref="UpdateReportParagraphCommand"/> by writing a report paragraph's editable fields
/// through <see cref="ReportParagraphWriter"/>, which checks the base and records the edit.
/// </summary>
public class UpdateReportParagraphCommandHandler : IRequestHandler<UpdateReportParagraphCommand, ErrorOr<Success>>
{
    private readonly ReportParagraphWriter _writer;

    public UpdateReportParagraphCommandHandler(ReportParagraphWriter writer)
    {
        _writer = writer;
    }

    /// <inheritdoc />
    public async Task<ErrorOr<Success>> Handle(UpdateReportParagraphCommand request, CancellationToken cancellationToken)
    {
        var edit = new ParagraphEdit(
            request.Request.Title,
            request.Request.Subtitle,
            request.Request.Confidence,
            request.Request.Content,
            request.Request.BaseSha256,
            ReportParagraphRevisionOrigin.Hand);
        return await _writer.EditAsync(
            new ParagraphTarget(request.OrganizationId, request.Id, request.ParagraphId, request.UserId),
            edit,
            cancellationToken);
    }
}
