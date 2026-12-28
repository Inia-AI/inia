using ErrorOr;
using IniaAi.Application.Common.Dispatching;

namespace IniaAi.Application.ReportAgent;

/// <summary>Restores a workbook's version through <see cref="ReportWorkbookVersions.RestoreAsync"/>, which makes it the next version in one transaction.</summary>
public sealed class RestoreReportWorkbookVersionCommandHandler : IRequestHandler<RestoreReportWorkbookVersionCommand, ErrorOr<Success>>
{
    private readonly ReportWorkbookVersions _workbooks;

    public RestoreReportWorkbookVersionCommandHandler(ReportWorkbookVersions workbooks)
    {
        _workbooks = workbooks;
    }

    public Task<ErrorOr<Success>> Handle(RestoreReportWorkbookVersionCommand request, CancellationToken cancellationToken)
    {
        return _workbooks.RestoreAsync(
            new WorkbookRestore(request.OrganizationId, request.ExecutionId, request.DocumentId, request.Version, request.CurrentVersion, request.UserId),
            cancellationToken);
    }
}
