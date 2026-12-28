using System.Text.Json;
using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.Application.Common.Interfaces.Services;
using IniaAi.WebApi.Contracts.Responses.WorkflowReports;

namespace IniaAi.Application.ReportAgent;

/// <summary>Reads a workbook's versions from its revisions by <see cref="ReportWorkbookVersions.LineageAsync"/>, with the name of who made each.</summary>
public sealed class ListReportWorkbookVersionsQueryHandler : IRequestHandler<ListReportWorkbookVersionsQuery, ErrorOr<List<ReportWorkbookVersionDto>>>
{
    private readonly ReportWorkbookVersions _workbooks;
    private readonly IUserDisplayNameResolver _names;

    public ListReportWorkbookVersionsQueryHandler(ReportWorkbookVersions workbooks, IUserDisplayNameResolver names)
    {
        _workbooks = workbooks;
        _names = names;
    }

    public async Task<ErrorOr<List<ReportWorkbookVersionDto>>> Handle(ListReportWorkbookVersionsQuery request, CancellationToken cancellationToken)
    {
        WorkbookLineage? lineage = await _workbooks.LineageAsync(request.OrganizationId, request.ExecutionId, request.DocumentId, cancellationToken);
        if (lineage is null)
        {
            return ReportWorkbookVersions.NotFound;
        }

        IReadOnlyDictionary<string, string> names = await _names.ResolveAsync(
            [.. lineage.Versions.Select(static version => version.Revision?.UserId).OfType<string>()],
            cancellationToken);
        return lineage.Versions
            .Reverse()
            .Select(version => new ReportWorkbookVersionDto
            {
                Number = version.Number,
                Kind = version.Revision is null ? ReportWorkbookVersions.ORIGINAL : JsonNamingPolicy.CamelCase.ConvertName(version.Revision.Origin.ToString()),
                By = version.Revision is null ? null : names.GetValueOrDefault(version.Revision.UserId),
                At = version.At,
                FileId = version.DocumentId,
                WordFileId = version.WordDocumentId,
                Request = version.Revision?.Request,
                Explanation = version.Revision?.Explanation,
                RestoredVersion = version.Revision?.RestoredVersion,
                Cells = [.. ReportWorkbookVersions.CellsOf(version.Revision?.Cells).Select(ToDto)],
                Current = version.Number == lineage.Current.Number,
            })
            .ToList();
    }

    private static ReportWorkbookCellChangeDto ToDto(ReportVersionCell cell)
    {
        return new ReportWorkbookCellChangeDto
        {
            Cell = cell.Cell,
            OldValue = cell.OldValue,
            OldFormula = cell.OldFormula,
            NewValue = cell.NewValue,
            NewFormula = cell.NewFormula,
            OldShown = cell.OldShown,
            NewShown = cell.NewShown,
            Row = cell.Row,
            Column = cell.Column,
        };
    }
}
