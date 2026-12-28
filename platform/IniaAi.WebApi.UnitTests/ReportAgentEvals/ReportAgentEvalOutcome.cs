using System.Globalization;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using ErrorOr;
using IniaAi.Application.Common.Services;
using IniaAi.Application.ReportAgent;
using IniaAi.Application.RunDocuments;
using IniaAi.Common.Enums;
using IniaAi.Common.Extensions;
using IniaAi.Common.Interfaces.Services.Reports;
using IniaAi.Configuration;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Enums;
using IniaAi.Domain.UserData.Interfaces;
using IniaAi.FileFormats.Excel.CellCheck;
using IniaAi.FileFormats.Markdown;
using IniaAi.FileFormats.Word.OpenXml;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Services.Export;
using IniaAi.Services.Export.Models;
using IniaAi.WebApi.Contracts.Requests.WorkflowReports;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace IniaAi.WebApi.UnitTests.ReportAgentEvals;

/// <summary>
/// What a case's conversation left behind, read from the database the way the analyst would meet
/// it: each turn's answer and spend, Inia's proposals with the platform's checks on them, the
/// report after the analyst accepts the set, and the report exported as Markdown and Word. The
/// graders read only this, so a replay and a live run are graded the same way.
/// </summary>
internal sealed record ReportAgentEvalOutcome
{
    public IReadOnlyList<EvalTurnOutcome> Turns { get; init; } = [];

    public IReadOnlyList<ParagraphProposal> Paragraphs { get; init; } = [];

    public IReadOnlyList<WorkbookProposal> Workbooks { get; init; } = [];

    /// <summary>The set's sentence for the analyst about a place that still states a replaced figure; null when none does.</summary>
    public string? FigureNotice { get; init; }

    /// <summary>Why Accept refused the set; null when it accepted it or there was nothing to accept.</summary>
    public string? AcceptRefusal { get; init; }

    /// <summary>Each paragraph's text after the accept, by id.</summary>
    public IReadOnlyDictionary<string, string> Report { get; init; } = new Dictionary<string, string>();

    public string Markdown { get; init; } = string.Empty;

    /// <summary>The text of the Word export; empty when the export failed.</summary>
    public string WordText { get; init; } = string.Empty;

    /// <summary>Each page's text, by the document's name and the page, as a source names them.</summary>
    public IReadOnlyDictionary<(string Document, int Page), string> Pages { get; init; } = new Dictionary<(string, int), string>();

    /// <summary>The texts a figure may come from: the pages, the analyst's messages and the recorded lookups.</summary>
    public IReadOnlyList<string> Evidence { get; init; } = [];

    /// <summary>The values the run's workbooks hold, before and after Inia's change, raw and as their cells show them.</summary>
    public IReadOnlyList<string> WorkbookValues { get; init; } = [];

    public decimal CostUsd => Turns.Sum(static turn => turn.CostUsd);

    public int ProposalCount => Paragraphs.Count + Workbooks.Count;

    /// <summary>The last answer Inia gave.</summary>
    public string FinalAnswer => Turns.Count == 0 ? string.Empty : Turns[^1].Answer;
}

/// <param name="Answer">Inia's answer, without the KEEP lines the analyst never sees.</param>
/// <param name="Proposals">How many changes the turn proposed or replaced.</param>
internal sealed record EvalTurnOutcome(string Answer, int Rounds, int Proposals, decimal CostUsd);

internal sealed record ParagraphProposal(string ParagraphId, string? OldContent, string NewContent, IReadOnlyList<ProposedFigureSource> Sources);

/// <param name="Proposed">The checked file the analyst would download; null when no file passed the check.</param>
/// <param name="Accepted">The run's workbook after the accept; null when nothing was accepted.</param>
internal sealed record WorkbookProposal(
    string WorkbookId,
    IReadOnlyList<string> ListedCells,
    ReportWorkbookCheck? Check,
    byte[] Original,
    byte[]? Proposed,
    byte[]? Accepted);

/// <summary>Reads a case's outcome out of its host, accepting the set on the way as the analyst would.</summary>
internal static class ReportAgentEvalCollector
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public static async Task<ReportAgentEvalOutcome> CollectAsync(
        ReportAgentEvalHost host,
        ReportAgentEvalCase evalCase,
        ReportAgentEvalSnapshot snapshot,
        IReadOnlyList<EvalTurnOutcome> turns,
        CancellationToken cancellationToken)
    {
        byte[] original = snapshot.Bytes(snapshot.OutputWorkbook);
        List<ReportProposalSet> sets;
        using (IServiceScope scope = host.Services.CreateScope())
        {
            sets = await scope.ServiceProvider.GetRequiredService<UserDataDbContext>().ReportProposalSets.AsNoTracking()
                .Include(static set => set.Items)
                .Where(set => set.WorkflowExecutionId == snapshot.ExecutionId)
                .OrderBy(static set => set.CreatedAt)
                .ToListAsync(cancellationToken);
        }

        List<ReportProposalItem> items = [.. sets.SelectMany(static set => set.Items).OrderBy(static item => item.CreatedAt)];
        List<ParagraphProposal> paragraphs = [.. items.Where(static item => item.Kind == ReportProposalItemKind.Paragraph)
            .Select(static item => new ParagraphProposal(
                item.TargetId,
                item.OldContent,
                item.NewContent,
                item.SourcesJson is null ? [] : JsonSerializer.Deserialize<List<ProposedFigureSource>>(item.SourcesJson, _json) ?? []))];
        List<WorkbookProposal> workbooks = [];
        foreach (ReportProposalItem item in items.Where(static item => item.Kind == ReportProposalItemKind.Workbook))
        {
            ReportWorkbookProposal? proposal = ReportWorkbookProposal.FromJson(item.NewContent);
            byte[]? proposed = proposal?.Check?.File is { } file ? await ReadDocumentAsync(host, file.DocumentId, cancellationToken) : null;
            workbooks.Add(new WorkbookProposal(item.TargetId, proposal?.Cells ?? [], proposal?.Check, original, proposed, null));
        }

        ReportProposalSet? open = sets.LastOrDefault(static set => set.State == ReportProposalSetState.Open);
        string? refusal = open is null ? null : await AcceptAsync(host, snapshot, open, cancellationToken);
        if (open is not null && refusal is null && workbooks.Count > 0)
        {
            byte[]? accepted = await CurrentWorkbookAsync(host, snapshot, cancellationToken);
            workbooks = [.. workbooks.Select(workbook => workbook with { Accepted = accepted })];
        }

        Dictionary<string, string> report;
        using (IServiceScope scope = host.Services.CreateScope())
        {
            report = await scope.ServiceProvider.GetRequiredService<UserDataDbContext>().ReportParagraphs.AsNoTracking()
                .Where(row => row.Section.WorkflowReport.WorkflowExecutionId == snapshot.ExecutionId)
                .ToDictionaryAsync(static row => row.Id, static row => row.Content ?? string.Empty, cancellationToken);
        }

        return new ReportAgentEvalOutcome
        {
            Turns = turns,
            Paragraphs = paragraphs,
            Workbooks = workbooks,
            FigureNotice = open?.FigureNotice ?? sets.LastOrDefault()?.FigureNotice,
            AcceptRefusal = refusal,
            Report = report,
            Markdown = await ExportAsync(host, snapshot, ExportFormat.Markdown, cancellationToken) is { } markdown ? Encoding.UTF8.GetString(markdown) : string.Empty,
            WordText = await ExportAsync(host, snapshot, ExportFormat.Word, cancellationToken) is { } word ? WordText(word) : string.Empty,
            Pages = snapshot.PageTexts,
            Evidence = [.. snapshot.PageTexts.Values, .. evalCase.AnalystTexts, .. evalCase.RecordedLookups.Select(static lookup => lookup.Result.GetRawText())],
            WorkbookValues = [.. ValuesOf(original), .. workbooks.SelectMany(static workbook => workbook.Proposed is null ? [] : ValuesOf(workbook.Proposed))],
        };
    }

    /// <summary>
    /// Every value a workbook stores, raw and as its cell shows it: a figure in a paragraph that
    /// one of these states came from the workbook.
    /// </summary>
    public static IReadOnlyList<string> ValuesOf(byte[] workbook)
    {
        WorkbookFacts? facts = WorkbookFacts.Read(workbook);
        using var stream = new MemoryStream(workbook);
        using var book = new XLWorkbook(stream);
        List<string> values = [];
        foreach (IXLWorksheet sheet in book.Worksheets)
        {
            foreach (IXLCell cell in sheet.CellsUsed())
            {
                XLCellValue stored = cell.HasFormula ? cell.CachedValue : cell.Value;
                if (!stored.IsNumber)
                {
                    continue;
                }

                string raw = stored.GetNumber().ToString("G15", CultureInfo.InvariantCulture);
                values.Add(raw);
                if (facts?.ShownIn($"{sheet.Name}!{cell.Address.ToStringRelative()}", raw) is string shown)
                {
                    values.Add(shown);
                }
            }
        }

        return values;
    }

    private static async Task<string?> AcceptAsync(ReportAgentEvalHost host, ReportAgentEvalSnapshot snapshot, ReportProposalSet set, CancellationToken cancellationToken)
    {
        using IServiceScope scope = host.Services.CreateScope();
        ErrorOr<Success> accepted = await new AcceptReportProposalSetCommandHandler(scope.ServiceProvider.GetRequiredService<ReportParagraphWriter>()).Handle(
            new AcceptReportProposalSetCommand(
                snapshot.OrganizationId,
                ReportAgentEvalHost.USER_ID,
                snapshot.ExecutionId,
                set.Id,
                new AcceptReportProposalSetRequest { Version = set.Version, Confirmed = set.HeadlineWarning is not null }),
            cancellationToken);
        return accepted.IsError ? accepted.FirstError.Description : null;
    }

    private static async Task<byte[]?> CurrentWorkbookAsync(ReportAgentEvalHost host, ReportAgentEvalSnapshot snapshot, CancellationToken cancellationToken)
    {
        using IServiceScope scope = host.Services.CreateScope();
        RunDocumentStager stager = scope.ServiceProvider.GetRequiredService<RunDocumentStager>();
        List<RunDocument> documents = await stager.ReportDocumentsAsync(snapshot.OrganizationId, snapshot.ExecutionId, withPagesOf: null, cancellationToken) ?? [];
        string mediaType = snapshot.OutputWorkbook.MediaType;
        RunDocument? workbook = documents.FirstOrDefault(document => document.IsOutput && document.MediaType == Enum.Parse<MediaType>(mediaType).ToContentType());
        return workbook is null ? null : await stager.ReadOriginalAsync(workbook, cancellationToken);
    }

    private static async Task<byte[]?> ReadDocumentAsync(ReportAgentEvalHost host, string documentId, CancellationToken cancellationToken)
    {
        using IServiceScope scope = host.Services.CreateScope();
        var row = await scope.ServiceProvider.GetRequiredService<UserDataDbContext>().Documents.AsNoTracking()
            .Where(document => document.Id == documentId)
            .Select(static document => new { document.OrganizationId, document.FileMetadata!.StorageProvider, document.FileMetadata.ExternalStoragePath })
            .SingleOrDefaultAsync(cancellationToken);
        if (row?.ExternalStoragePath is not string path)
        {
            return null;
        }

        return await scope.ServiceProvider.GetRequiredService<IniaAi.Common.Interfaces.Persistence.IFileStorageManager>()
            .RetrieveFileBytesAsync(row.StorageProvider.ToString(), row.OrganizationId!, IniaAi.Configuration.Storage.StorageCategories.Documents, path);
    }

    private static async Task<byte[]?> ExportAsync(ReportAgentEvalHost host, ReportAgentEvalSnapshot snapshot, ExportFormat format, CancellationToken cancellationToken)
    {
        using IServiceScope scope = host.Services.CreateScope();
        IUserDataUnitOfWork userData = scope.ServiceProvider.GetRequiredService<IUserDataUnitOfWork>();
        var export = new ExportService(
            NullLogger<ExportService>.Instance,
            userData,
            new UserDisplayNameResolver(userData),
            [new MarkdownReportWriter(), new OpenXmlWordReportWriter(NullLogger<OpenXmlWordReportWriter>.Instance)],
            new ChartImageRenderService(Options.Create(new PlatformSettings()), NullLogger<ChartImageRenderService>.Instance),
            new NoReportNotice());
        cancellationToken.ThrowIfCancellationRequested();
        WorkflowOutputExportResult result = await export.ExportByIdAsync(snapshot.ExecutionId, snapshot.OrganizationId, format);
        return result.Content?.BinaryData.ToArray();
    }

    private static string WordText(byte[] word)
    {
        using var stream = new MemoryStream(word);
        using WordprocessingDocument document = WordprocessingDocument.Open(stream, isEditable: false);
        return document.MainDocumentPart?.Document?.Body is { } body
            ? string.Join('\n', body.Descendants<DocumentFormat.OpenXml.Wordprocessing.Paragraph>().Select(static paragraph => paragraph.InnerText))
            : string.Empty;
    }
}
