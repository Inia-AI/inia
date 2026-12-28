using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.FileFormats.Excel.Preview;
using IniaAi.WebApi.Contracts.Responses.WorkflowReports;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// Reads the two files when they are asked for, a few at once (<see cref="WorkbookPreviewGate"/>), and keeps nothing
/// (<see cref="WorkbookPreviewReader"/>). The check of the draft that proposed the later file says which cells the
/// window must hold, which results moved, and what each showed before.
/// </summary>
public sealed class GetReportWorkbookPreviewQueryHandler : IRequestHandler<GetReportWorkbookPreviewQuery, ErrorOr<ReportWorkbookPreviewDto>>
{
    /// <summary>How many kept cells the window makes room for, so they do not crowd out the rows around the change.</summary>
    private const int MAX_KEPT_CELLS = 10;

    private readonly ReportWorkbookVersions _workbooks;
    private readonly WorkbookPreviewGate _gate;

    public GetReportWorkbookPreviewQueryHandler(ReportWorkbookVersions workbooks, WorkbookPreviewGate gate)
    {
        _workbooks = workbooks;
        _gate = gate;
    }

    public async Task<ErrorOr<ReportWorkbookPreviewDto>> Handle(GetReportWorkbookPreviewQuery request, CancellationToken cancellationToken)
    {
        if (await _workbooks.PairAsync(request.OrganizationId, request.ExecutionId, request.DocumentId, request.ChangedDocumentId, cancellationToken) is not { } pair)
        {
            return ReportWorkbookVersions.NotFound;
        }

        using IDisposable? place = await _gate.EnterAsync(cancellationToken);
        if (place is null)
        {
            return ReportWorkbookVersions.PreviewBusy;
        }

        WorkbookPreview? preview = await _workbooks.ReadPairAsync(pair, cancellationToken) is { } files
            ? WorkbookPreviewReader.Read(files.Before, files.After, FocusOf(pair.Check), cancellationToken)
            : null;
        return preview is null
            ? ReportWorkbookVersions.PreviewUnavailable
            : new ReportWorkbookPreviewDto
            {
                Sheets = [.. preview.Sheets.Select(ToDto)],
                Styles = [.. preview.Styles.Select(ToDto)],
            };
    }

    /// <summary>
    /// The results the analyst reads first and the first ones the recalculation could not calculate, for the window to
    /// hold, and what every cell the check lists showed before. The check lists every move when the file was recalculated
    /// and as many results are listed as moved.
    /// </summary>
    internal static PreviewFocus FocusOf(ReportWorkbookCheck? check)
    {
        if (check is null)
        {
            return PreviewFocus.None;
        }

        var before = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (ReportShownValue shown in check.Shown.Concat(check.StoredShown))
        {
            _ = before.TryAdd(shown.Cell, shown.OldValue);
        }

        foreach (ReportKeyResult result in check.KeyResults)
        {
            _ = before.TryAdd(result.Cell, result.OldShown);
        }

        int listed = before.Keys.Except(check.Cells.Select(static cell => cell.Cell), StringComparer.Ordinal).Count();
        return new PreviewFocus(
            [.. check.KeyResults.Select(static result => result.Cell), .. check.KeptCells.Take(MAX_KEPT_CELLS).Select(static kept => kept.Cell)],
            before,
            ListsEveryMove: check.Recalculated && listed >= check.MovedResultCount);
    }

    private static ReportWorkbookPreviewSheetDto ToDto(PreviewSheet sheet)
    {
        return new ReportWorkbookPreviewSheetDto
        {
            Name = sheet.Name,
            Hidden = sheet.Hidden,
            RightToLeft = sheet.RightToLeft,
            Edited = sheet.Edited,
            Moved = sheet.Moved,
            Unknown = sheet.Unknown,
            FrozenRows = sheet.FrozenRows,
            FrozenColumns = sheet.FrozenColumns,
            Columns = [.. sheet.Columns.Select(static column => new ReportWorkbookPreviewColumnDto { Index = column.Index, Width = column.Width, Hidden = column.Hidden })],
            Rows = [.. sheet.Rows.Select(static row => new ReportWorkbookPreviewRowDto { Index = row.Index, Hidden = row.Hidden, Cells = [.. row.Cells.Select(ToDto)] })],
            Merges = [.. sheet.Merges],
            RowGaps = [.. sheet.RowGaps.Select(ToDto)],
            ColumnGaps = [.. sheet.ColumnGaps.Select(ToDto)],
        };
    }

    private static ReportWorkbookPreviewCellDto ToDto(PreviewCell cell)
    {
        return new ReportWorkbookPreviewCellDto
        {
            Column = cell.Column,
            Shown = cell.Shown,
            Formula = cell.Formula,
            Mark = cell.Mark switch
            {
                PreviewMark.Edited => ReportWorkbookPreviewCellDto.EDITED,
                PreviewMark.Moved => ReportWorkbookPreviewCellDto.MOVED,
                _ => null,
            },
            WasShown = cell.WasShown,
            WasFormula = cell.WasFormula,
            IsNumber = cell.IsNumber,
            Style = cell.Style,
        };
    }

    private static ReportWorkbookPreviewGapDto ToDto(PreviewGap gap)
    {
        return new ReportWorkbookPreviewGapDto { First = gap.First, Last = gap.Last, Edited = gap.Edited, Moved = gap.Moved, Hidden = gap.Hidden };
    }

    private static ReportWorkbookPreviewStyleDto ToDto(PreviewStyle style)
    {
        return new ReportWorkbookPreviewStyleDto
        {
            Bold = style.Bold,
            Fill = style.Fill,
            Align = style.Align,
            Wrap = style.Wrap,
            Indent = style.Indent,
            LineAbove = style.LineAbove,
            LineBelow = style.LineBelow,
        };
    }
}
