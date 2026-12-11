using ErrorOr;
using IniaAi.Application.Common.Dispatching;

namespace IniaAi.Application.ReportAgent;

/// <summary>Restores a paragraph's version through <see cref="ReportParagraphWriter.RestoreVersionAsync"/>, which checks it under the paragraph's lock.</summary>
public sealed class RestoreReportParagraphVersionCommandHandler : IRequestHandler<RestoreReportParagraphVersionCommand, ErrorOr<Success>>
{
    private readonly ReportParagraphWriter _writer;

    public RestoreReportParagraphVersionCommandHandler(ReportParagraphWriter writer)
    {
        _writer = writer;
    }

    public Task<ErrorOr<Success>> Handle(RestoreReportParagraphVersionCommand request, CancellationToken cancellationToken)
    {
        return _writer.RestoreVersionAsync(
            new ParagraphTarget(request.OrganizationId, request.ExecutionId, request.ParagraphId, request.UserId),
            request.Version,
            request.BaseSha256,
            cancellationToken);
    }
}
