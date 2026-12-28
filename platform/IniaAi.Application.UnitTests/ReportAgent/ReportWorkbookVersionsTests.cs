using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using ErrorOr;
using IniaAi.Application.Common.Interfaces.Services;
using IniaAi.Application.Common.Services;
using IniaAi.Application.Errors;
using IniaAi.Application.ReportAgent;
using IniaAi.Application.RunDocuments;
using IniaAi.Common.Enums;
using IniaAi.Common.Extensions;
using IniaAi.Common.Interfaces.Persistence;
using IniaAi.Common.Interfaces.Services.Reports;
using IniaAi.Configuration.Platform;
using IniaAi.Configuration.Storage;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.Documents;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Entities.Workflows;
using IniaAi.Domain.Enums;
using IniaAi.Domain.Persistence.UserData.Repositories;
using IniaAi.FileFormats;
using IniaAi.FileFormats.Excel.CellCheck;
using IniaAi.FileFormats.Excel.Preview;
using IniaAi.FileFormats.Word;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Testing.DependencyInjection;
using IniaAi.WebApi.Contracts.Responses.WorkflowReports;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace IniaAi.Application.UnitTests.ReportAgent;

/// <summary>
/// The versions of a run's output workbook in a SQLite database, with the cell check's synthetic
/// workbooks and the open Word converter: an Accept makes the checked pending file the workbook's
/// next version and takes the replaced one and its Word copy out of the run, so the run's
/// documents name only the new file; another open set on the workbook goes stale and cannot be
/// accepted; an Undo and a restore bring an earlier version back as the next version, and no
/// version is ever deleted.
/// </summary>
public sealed class ReportWorkbookVersionsTests : IDisposable
{
    private const string ORG_ID = "org-versions";
    private const string ANALYST = "analyst-versions";
    private const string OUTPUT_CLASS = "spread";
    private const string INPUT_CLASS = "accounts";
    private const string WORKBOOK_NAME = "Spread";
    private const string BLOCK_TAG = "SpreadOutput";
    private const string VBA_PROJECT_PART = "xl/vbaProject.bin";
    private const string CHART_PART = "xl/charts/chart1.xml";
    private const string REQUEST = "Raise revenue to 4,200.5.";
    private const string EXPLANATION = "Raised revenue to 4,200.5 as the analyst asked.";
    private const string REVENUE_CELL = "Inputs!B2";
    private const string ORIGINAL_REVENUE = "100";
    private const string EDITED_REVENUE = "4200.5";
    private const MediaType WORKBOOK = MediaType.ApplicationVndMsExcelSheetMacroEnabled12;
    private const MediaType WORD = MediaType.ApplicationVndOpenXmlFormatsOfficedocumentWordprocessingmlDocument;

    private readonly Microsoft.Extensions.DependencyInjection.ServiceProvider _services;
    private readonly UserDataDbContext _context;
    private readonly TestFileStorageService _storage;
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private Seeded _seeded = null!;
    private WorkbookPreviewGate _previews = new(Options.Create(new ReportAgentSettings()), TimeProvider.System);

    public ReportWorkbookVersionsTests()
    {
        var services = new ServiceCollection();
        _ = services.AddSqliteTestDatabaseServices();
        _ = services.AddTestFileStorage().AddLogging().AddOpenFileFormats();
        _ = services.AddSingleton<IReportNotice, NoReportNotice>()
            .AddScoped<RunDocumentStager>()
            .AddScoped<ReportWorkbookVersions>()
            .AddScoped<ReportParagraphWriter>()
            .AddScoped<IUserDisplayNameResolver, UserDisplayNameResolver>();
        _services = services.BuildServiceProvider();
        _context = _services.GetRequiredService<UserDataDbContext>();
        _storage = _services.GetRequiredService<TestFileStorageService>();
    }

    public void Dispose()
    {
        _context.Dispose();
        _services.Dispose();
    }

    [Fact]
    public async Task AnAccept_MakesTheCheckedFileTheNextVersion_AndTakesTheOldWorkbookAndItsWordCopyOutOfTheRun()
    {
        await SeedAsync(withWordCopy: true);
        ProposedSet set = await ProposeAsync(_seeded.WorkbookId);

        ErrorOr<Success> accepted = await AcceptAsync(set.Id);

        Assert.False(accepted.IsError, accepted.IsError ? accepted.FirstError.Description : null);
        DocumentInfo oldWorkbook = await InfoAsync(_seeded.WorkbookId);
        DocumentInfo oldWord = await InfoAsync(_seeded.WordId!);
        Assert.Equal((DocumentInfo.REPLACED_BY_EDIT, DocumentInfo.REPLACED_BY_EDIT), (oldWorkbook.ExclusionReason, oldWord.ExclusionReason));
        Document adopted = await _context.Documents.AsNoTracking().Include(static row => row.FileMetadata).SingleAsync(row => row.Id == set.PendingId, _ct);
        DocumentInfo adoptedInfo = await InfoAsync(set.PendingId);
        Assert.Empty(adopted.Sources);
        Assert.Null(adopted.MadeFromDocumentId);
        Assert.Equal((WORKBOOK_NAME, WORKBOOK_NAME, OUTPUT_CLASS), (adopted.Name, adopted.FileMetadata!.Name, adopted.Class));
        Assert.Equal((_seeded.JobId, OUTPUT_CLASS, true, (DateTime?)null), (adoptedInfo.JobId, adoptedInfo.DocumentClass, adoptedInfo.ShouldBeDisplayedInOutput, adoptedInfo.ExcludedAt));

        List<RunDocument> run = await RunDocumentsAsync();
        Assert.Equal([set.PendingId], run.Where(static document => document.IsOutput && document.MediaType == WORKBOOK.ToContentType()).Select(static document => document.Id));
        RunDocument newWord = Assert.Single(run, static document => document.MediaType == WORD.ToContentType());
        Assert.NotEqual(_seeded.WordId, newWord.Id);
        Assert.Contains(_seeded.InputId, run.Select(static document => document.Id));

        ReportFileRevision revision = await _context.ReportFileRevisions.AsNoTracking().SingleAsync(_ct);
        Assert.Equal(
            (2, _seeded.WorkbookId, _seeded.WorkbookId, set.PendingId, _seeded.WordId, newWord.Id, ReportFileRevisionOrigin.Accept, ANALYST, set.Id, REQUEST, EXPLANATION),
            (revision.Version, revision.FirstDocumentId, revision.ReplacedDocumentId, revision.ReplacementDocumentId, revision.ReplacedWordDocumentId, revision.ReplacementWordDocumentId, revision.Origin, revision.UserId, revision.ProposalSetId, revision.Request, revision.Explanation));
        Assert.Equal(REVENUE_CELL, Assert.Single(ReportWorkbookVersions.CellsOf(revision.Cells)).Cell);
        Assert.Equal(ReportProposalSetState.Accepted, (await _context.ReportProposalSets.AsNoTracking().SingleAsync(row => row.Id == set.Id, _ct)).State);
    }

    [Fact]
    public async Task AnAccept_OfARunThatMadeNoWordCopy_MakesNone()
    {
        await SeedAsync(withWordCopy: false);
        ProposedSet set = await ProposeAsync(_seeded.WorkbookId);

        Assert.False((await AcceptAsync(set.Id)).IsError);

        Assert.False(await _context.Documents.AnyAsync(static row => row.MediaType == WORD, _ct));
        Assert.Null((await _context.ReportFileRevisions.AsNoTracking().SingleAsync(_ct)).ReplacementWordDocumentId);
        Assert.Equal(set.PendingId, Assert.Single(await RunDocumentsAsync(), static document => document.IsOutput).Id);
    }

    [Fact]
    public async Task ASecondAcceptOnTheSameWorkbook_LosesToTheFirst_AndWritesNothing()
    {
        await SeedAsync(withWordCopy: true);
        ProposedSet first = await ProposeAsync(_seeded.WorkbookId);
        ProposedSet second = await ProposeAsync(_seeded.WorkbookId);

        Assert.False((await AcceptAsync(first.Id)).IsError);
        ErrorOr<Success> lost = await AcceptAsync(second.Id, second.Version);

        Assert.Equal(ReportProposalErrors.SET_CHANGED_CODE, lost.FirstError.Code);
        ReportProposalSet stale = await _context.ReportProposalSets.AsNoTracking().SingleAsync(row => row.Id == second.Id, _ct);
        Assert.Equal((ReportProposalSetState.Stale, ReportProposalStaleReason.OtherSet), (stale.State, stale.StaleReason));
        Assert.Equal(1, await _context.ReportFileRevisions.CountAsync(_ct));
        Assert.True(await _context.Documents.AnyAsync(row => row.Id == second.PendingId && row.Sources.Contains(Document.PENDING_WORKBOOK_SOURCE), _ct));
        Assert.Equal(first.PendingId, Assert.Single(await RunDocumentsAsync(), static document => document.IsOutput && document.MediaType == WORKBOOK.ToContentType()).Id);
    }

    [Fact]
    public async Task AnAccept_WhoseWorkbookLeftTheRunMeanwhile_IsRefused_AndWritesNothing()
    {
        await SeedAsync(withWordCopy: false);
        ProposedSet set = await ProposeAsync(_seeded.WorkbookId);
        _ = await _context.DocumentInfos.Where(row => row.DocumentId == _seeded.WorkbookId)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.ExcludedAt, DateTime.UtcNow).SetProperty(row => row.ExclusionReason, DocumentInfo.REPLACED_BY_EDIT), _ct);

        ErrorOr<Success> refused = await AcceptAsync(set.Id);

        Assert.Equal(ReportProposalErrors.SET_CHANGED_CODE, refused.FirstError.Code);
        Assert.Empty(await _context.ReportFileRevisions.ToListAsync(_ct));
        Assert.False(await _context.DocumentInfos.AnyAsync(row => row.DocumentId == set.PendingId, _ct));
    }

    [Fact]
    public async Task AnItemThatDidNotPassItsCheck_IsRefused_AndTheWorkbookStays()
    {
        await SeedAsync(withWordCopy: true);
        ProposedSet set = await ProposeAsync(_seeded.WorkbookId, passed: false);

        ErrorOr<Success> refused = await AcceptAsync(set.Id);

        Assert.Equal(ReportWorkbookVersions.NOT_CHECKED_CODE, refused.FirstError.Code);
        Assert.Null((await InfoAsync(_seeded.WorkbookId)).ExcludedAt);
        Assert.Null((await InfoAsync(_seeded.WordId!)).ExcludedAt);
        Assert.Empty(await _context.ReportFileRevisions.ToListAsync(_ct));
        Assert.Single(await _context.Documents.Where(static row => row.MediaType == WORD).ToListAsync(_ct));
    }

    [Fact]
    public async Task AnUndo_BringsTheVersionBeforeTheAcceptBack_AsTheNextVersion_WithItsWordCopy()
    {
        await SeedAsync(withWordCopy: true);
        ProposedSet set = await ProposeAsync(_seeded.WorkbookId);
        Assert.False((await AcceptAsync(set.Id)).IsError);
        string newWordId = (await _context.ReportFileRevisions.AsNoTracking().SingleAsync(_ct)).ReplacementWordDocumentId!;

        ErrorOr<Success> undone = await UndoAsync(set.Id);

        Assert.False(undone.IsError, undone.IsError ? undone.FirstError.Description : null);
        Assert.Null((await InfoAsync(_seeded.WorkbookId)).ExcludedAt);
        Assert.Null((await InfoAsync(_seeded.WordId!)).ExcludedAt);
        Assert.Equal(DocumentInfo.REPLACED_BY_EDIT, (await InfoAsync(set.PendingId)).ExclusionReason);
        Assert.Equal(DocumentInfo.REPLACED_BY_EDIT, (await InfoAsync(newWordId)).ExclusionReason);
        ReportFileRevision undo = await _context.ReportFileRevisions.AsNoTracking().SingleAsync(static row => row.Version == 3, _ct);
        Assert.Equal((ReportFileRevisionOrigin.Undo, _seeded.WorkbookId, _seeded.WordId, set.Id), (undo.Origin, undo.ReplacementDocumentId, undo.ReplacementWordDocumentId, undo.ProposalSetId));
        ReportVersionCell cell = Assert.Single(ReportWorkbookVersions.CellsOf(undo.Cells));
        ReportVersionCell accepted = Assert.Single(ReportWorkbookVersions.CellsOf((await _context.ReportFileRevisions.AsNoTracking().SingleAsync(static row => row.Version == 2, _ct)).Cells));
        Assert.Equal((accepted.NewValue, accepted.OldValue), (cell.OldValue, cell.NewValue));
        Assert.Equal((accepted.NewShown, accepted.OldShown, "Revenue", "FY2026"), (cell.OldShown, cell.NewShown, cell.Row, cell.Column));
        Assert.Equal(ReportProposalSetState.Restored, (await _context.ReportProposalSets.AsNoTracking().SingleAsync(row => row.Id == set.Id, _ct)).State);
        Assert.True(await _context.Documents.AnyAsync(row => row.Id == set.PendingId, _ct));
    }

    [Fact]
    public async Task AnUndo_IsRefused_WhenTheWorkbookGotANewerVersionAfterTheAccept()
    {
        await SeedAsync(withWordCopy: false);
        ProposedSet set = await ProposeAsync(_seeded.WorkbookId);
        Assert.False((await AcceptAsync(set.Id)).IsError);
        Assert.False((await RestoreAsync(_seeded.WorkbookId, 1)).IsError);

        ErrorOr<Success> refused = await UndoAsync(set.Id);

        Assert.Equal(ReportProposalErrors.CHANGED_AFTER_ACCEPT_CODE, refused.FirstError.Code);
        Assert.Equal(2, await _context.ReportFileRevisions.CountAsync(_ct));
        Assert.Equal(ReportProposalSetState.Accepted, (await _context.ReportProposalSets.AsNoTracking().SingleAsync(row => row.Id == set.Id, _ct)).State);
    }

    [Fact]
    public async Task ARestoreOfVersion1_AfterTwoAccepts_MakesVersion4_WithVersion1AloneInTheRun_AndAnOpenSetGoesStale()
    {
        await SeedAsync(withWordCopy: true);
        ProposedSet first = await ProposeAsync(_seeded.WorkbookId);
        Assert.False((await AcceptAsync(first.Id)).IsError);
        ProposedSet second = await ProposeAsync(first.PendingId, "4300.5");
        Assert.False((await AcceptAsync(second.Id)).IsError);
        ProposedSet open = await ProposeAsync(second.PendingId, "4400.5");

        ErrorOr<Success> restored = await RestoreAsync(first.PendingId, 1, currentVersion: 3);

        Assert.False(restored.IsError, restored.IsError ? restored.FirstError.Description : null);
        List<RunDocument> run = await RunDocumentsAsync();
        Assert.Equal([_seeded.WorkbookId], run.Where(static document => document.IsOutput && document.MediaType == WORKBOOK.ToContentType()).Select(static document => document.Id));
        Assert.Equal(_seeded.WordId, Assert.Single(run, static document => document.MediaType == WORD.ToContentType()).Id);
        ReportProposalSet stale = await _context.ReportProposalSets.AsNoTracking().SingleAsync(row => row.Id == open.Id, _ct);
        Assert.Equal((ReportProposalSetState.Stale, ReportProposalStaleReason.Restore), (stale.State, stale.StaleReason));
        Assert.Equal(_storage.GetTestFile(ORG_ID, StorageCategories.Documents, _seeded.WorkbookPath), await BytesAsync(_seeded.WorkbookId));

        List<ReportWorkbookVersionDto> versions = await VersionsAsync(second.PendingId);
        Assert.Equal([4, 3, 2, 1], versions.Select(static version => version.Number));
        Assert.Equal(["restore", "accept", "accept", ReportWorkbookVersions.ORIGINAL], versions.Select(static version => version.Kind));
        Assert.Equal([_seeded.WorkbookId, second.PendingId, first.PendingId, _seeded.WorkbookId], versions.Select(static version => version.FileId));
        Assert.Equal((true, 1, "Analyst Versions"), (versions[0].Current, versions[0].RestoredVersion, versions[0].By));
        ReportWorkbookCellChangeDto back = Assert.Single(versions[0].Cells);
        Assert.Equal((REVENUE_CELL, "4300.5", ORIGINAL_REVENUE), (back.Cell, back.OldValue, back.NewValue));
        Assert.Equal(($"{REVENUE_CELL} shows 4300.5", $"{REVENUE_CELL} shows {ORIGINAL_REVENUE}", "Revenue", "FY2026"), (back.OldShown, back.NewShown, back.Row, back.Column));
        Assert.Equal((REQUEST, EXPLANATION), (versions[1].Request, versions[1].Explanation));
        Assert.Null(versions[3].By);
        Assert.Equal(3, await _context.Documents.CountAsync(row => row.Id == _seeded.WorkbookId || row.Id == first.PendingId || row.Id == second.PendingId, _ct));
    }

    [Fact]
    public async Task ARestore_FromAnOutdatedView_IsRefused_AndRestoringTheCurrentVersionWritesNothing()
    {
        await SeedAsync(withWordCopy: false);
        ProposedSet set = await ProposeAsync(_seeded.WorkbookId);
        Assert.False((await AcceptAsync(set.Id)).IsError);

        ErrorOr<Success> outdated = await RestoreAsync(_seeded.WorkbookId, 1, currentVersion: 1);
        ErrorOr<Success> current = await RestoreAsync(_seeded.WorkbookId, 2);
        ErrorOr<Success> missing = await RestoreAsync(_seeded.WorkbookId, 7);

        Assert.Equal(ReportWorkbookVersions.CHANGED_CODE, outdated.FirstError.Code);
        Assert.False(current.IsError);
        Assert.Equal(ReportWorkbookVersions.VERSION_NOT_FOUND_CODE, missing.FirstError.Code);
        Assert.Equal(1, await _context.ReportFileRevisions.CountAsync(_ct));
    }

    [Fact]
    public async Task VersionsOfAFileThatIsNotAnOutputWorkbookOfTheRun_AreNotFound()
    {
        await SeedAsync(withWordCopy: true);

        ErrorOr<List<ReportWorkbookVersionDto>> input = await VersionsRawAsync(_seeded.InputId);
        ErrorOr<List<ReportWorkbookVersionDto>> word = await VersionsRawAsync(_seeded.WordId!);
        ErrorOr<List<ReportWorkbookVersionDto>> unknown = await VersionsRawAsync("not-in-this-run");
        List<ReportWorkbookVersionDto> original = await VersionsAsync(_seeded.WorkbookId);

        Assert.All([input, word, unknown], static result => Assert.Equal(ReportWorkbookVersions.NOT_FOUND_CODE, result.FirstError.Code));
        ReportWorkbookVersionDto only = Assert.Single(original);
        Assert.Equal((1, ReportWorkbookVersions.ORIGINAL, _seeded.WordId, true), (only.Number, only.Kind, only.WordFileId, only.Current));
    }

    [Fact]
    public async Task AWorkbookItemWhoseCheckCarriesAWarning_IsRefusedUnconfirmed_EvenWhenTheSetLostItsWarning_AndAcceptedConfirmed()
    {
        await SeedAsync(withWordCopy: false);
        ProposedSet set = await ProposeAsync(_seeded.WorkbookId, headline: ["An outcome cell moved."]);
        Assert.Null((await _context.ReportProposalSets.AsNoTracking().SingleAsync(row => row.Id == set.Id, _ct)).HeadlineWarning);

        ErrorOr<Success> unconfirmed = await AcceptAsync(set.Id);

        Assert.Equal(ReportProposalErrors.SET_NEEDS_CONFIRMATION_CODE, unconfirmed.FirstError.Code);
        Assert.Empty(await _context.ReportFileRevisions.AsNoTracking().ToListAsync(_ct));
        Assert.Null((await InfoAsync(_seeded.WorkbookId)).ExcludedAt);

        Assert.False((await AcceptAsync(set.Id, confirmed: true)).IsError);
        Assert.Single(await _context.ReportFileRevisions.AsNoTracking().ToListAsync(_ct));
        Assert.Equal(DocumentInfo.REPLACED_BY_EDIT, (await InfoAsync(_seeded.WorkbookId)).ExclusionReason);
    }

    [Fact]
    public async Task TheAcceptedVersion_KeepsTheMacroProjectByteForByte_AndItsChart()
    {
        await SeedAsync(withWordCopy: false);
        ProposedSet set = await ProposeAsync(_seeded.WorkbookId);

        Assert.False((await AcceptAsync(set.Id)).IsError);

        string accepted = (await _context.ReportFileRevisions.AsNoTracking().SingleAsync(_ct)).ReplacementDocumentId;
        using var before = new ZipArchive(new MemoryStream(Original()), ZipArchiveMode.Read);
        using var after = new ZipArchive(new MemoryStream((await BytesAsync(accepted))!), ZipArchiveMode.Read);
        Assert.Equal(PartBytes(before, VBA_PROJECT_PART), PartBytes(after, VBA_PROJECT_PART));
        Assert.NotNull(after.GetEntry(CHART_PART));
    }

    [Theory]
    [InlineData(WORKBOOK_NAME)]
    [InlineData(null)]
    public async Task TheRunsWordCopy_IsFoundByTheBlocksOutputFileName_OrByItsTag_AndAnAcceptRemakesIt(string? outputFileName)
    {
        await SeedAsync(withWordCopy: true, outputFileName);
        ProposedSet set = await ProposeAsync(_seeded.WorkbookId);

        Assert.Equal(_seeded.WordId, Assert.Single(await VersionsAsync(_seeded.WorkbookId)).WordFileId);
        Assert.False((await AcceptAsync(set.Id)).IsError);

        ReportFileRevision revision = await _context.ReportFileRevisions.AsNoTracking().SingleAsync(_ct);
        Assert.Equal(_seeded.WordId, revision.ReplacedWordDocumentId);
        Assert.NotNull(revision.ReplacementWordDocumentId);
        Assert.Equal(DocumentInfo.REPLACED_BY_EDIT, (await InfoAsync(_seeded.WordId!)).ExclusionReason);
    }

    [Fact]
    public async Task TwoWorkbooksOfOneOutputName_AndOneWordCopy_GetNoWordCopy_AndTheCopyStaysInTheRun()
    {
        await SeedAsync(withWordCopy: true, secondWorkbook: true);
        ProposedSet set = await ProposeAsync(_seeded.WorkbookId);

        Assert.Null(Assert.Single(await VersionsAsync(_seeded.WorkbookId)).WordFileId);
        Assert.False((await AcceptAsync(set.Id)).IsError);

        ReportFileRevision revision = await _context.ReportFileRevisions.AsNoTracking().SingleAsync(_ct);
        Assert.Equal(((string?)null, (string?)null), (revision.ReplacedWordDocumentId, revision.ReplacementWordDocumentId));
        Assert.Null((await InfoAsync(_seeded.WordId!)).ExcludedAt);
    }

    [Fact]
    public async Task AnAccept_WhosePendingFileIsGone_IsRefusedAsNotChecked_NotAsBusy()
    {
        await SeedAsync(withWordCopy: false);
        ProposedSet set = await ProposeAsync(_seeded.WorkbookId);
        _ = await _context.Documents.Where(row => row.Id == set.PendingId).ExecuteDeleteAsync(_ct);

        ErrorOr<Success> accepted = await AcceptAsync(set.Id);

        Assert.Equal(ReportWorkbookVersions.NOT_CHECKED_CODE, accepted.FirstError.Code);
        Assert.Null((await InfoAsync(_seeded.WorkbookId)).ExcludedAt);
    }

    [Fact]
    public async Task APreview_ComparesTheDraftsFileWithItsWorkbook_GivesTheOldValueTheDraftLists_AndStillDoesOnceAccepted()
    {
        await SeedAsync(withWordCopy: false);
        ProposedSet set = await ProposeAsync(_seeded.WorkbookId);

        ReportWorkbookPreviewDto draft = (await PreviewAsync(_seeded.WorkbookId, set.PendingId)).Value;
        Assert.False((await AcceptAsync(set.Id)).IsError);
        ReportWorkbookPreviewDto accepted = (await PreviewAsync(_seeded.WorkbookId, set.PendingId)).Value;

        Assert.All([draft, accepted], static preview =>
        {
            Assert.Equal([("Inputs", 1), ("Summary", 0)], preview.Sheets.Select(static sheet => (sheet.Name, sheet.Edited)));
            ReportWorkbookPreviewCellDto cell = preview.Sheets[0].Rows.Single(static row => row.Index == 2).Cells.Single(static cell => cell.Column == 2);
            Assert.Equal((ReportWorkbookPreviewCellDto.EDITED, $"{REVENUE_CELL} shows 100", "4,201"), (cell.Mark, cell.WasShown, cell.Shown));
        });
    }

    [Fact]
    public async Task APreview_OfAFileThatWasNotMadeFromTheWorkbook_OrOfAnotherOrganizationsReport_IsNotFound()
    {
        await SeedAsync(withWordCopy: true);
        ProposedSet set = await ProposeAsync(_seeded.WorkbookId);

        Assert.Equal(ReportWorkbookVersions.NOT_FOUND_CODE, (await PreviewAsync(_seeded.WorkbookId, _seeded.InputId)).FirstError.Code);
        Assert.Equal(ReportWorkbookVersions.NOT_FOUND_CODE, (await PreviewAsync(_seeded.WorkbookId, _seeded.WordId!)).FirstError.Code);
        Assert.Equal(ReportWorkbookVersions.NOT_FOUND_CODE, (await PreviewAsync(_seeded.InputId, set.PendingId)).FirstError.Code);
        Assert.Equal(ReportWorkbookVersions.NOT_FOUND_CODE, (await PreviewAsync(set.PendingId, _seeded.WorkbookId)).FirstError.Code);
        Assert.Equal(ReportWorkbookVersions.NOT_FOUND_CODE, (await PreviewAsync(_seeded.WorkbookId, set.PendingId, "another-organization")).FirstError.Code);
        _ = await _context.Documents.Where(row => row.Id == set.PendingId).ExecuteUpdateAsync(row => row.SetProperty(static document => document.MadeFromDocumentId, _seeded.InputId), _ct);
        Assert.Equal(ReportWorkbookVersions.NOT_FOUND_CODE, (await PreviewAsync(_seeded.WorkbookId, set.PendingId)).FirstError.Code);
    }

    [Fact]
    public async Task APreview_OfAFileThatIsNoWorkbook_SaysSo()
    {
        await SeedAsync(withWordCopy: false);
        ProposedSet set = await ProposeAsync(_seeded.WorkbookId);
        string path = await _context.Documents.AsNoTracking().Where(row => row.Id == set.PendingId).Select(static row => row.FileMetadata!.ExternalStoragePath!).SingleAsync(_ct);
        _storage.AddTestFile(ORG_ID, StorageCategories.Documents, path, "damaged"u8.ToArray());

        Assert.Equal(ReportWorkbookVersions.NO_PREVIEW_CODE, (await PreviewAsync(_seeded.WorkbookId, set.PendingId)).FirstError.Code);
    }

    [Fact]
    public void ADraftsCheck_NamesTheCellsAPreviewMustHold_AndWhatItsResultsShowedBefore()
    {
        var check = new ReportWorkbookCheck(1, Passed: true, [], Recalculated: true)
        {
            KeyResults = [new ReportKeyResult("Ratios!C9", "1.13", "1.36", "1.13x", "1.36x", null)],
            Shown = [new ReportShownValue("Ratios!C4", "38.4%", "41.2%")],
            StoredShown = [new ReportShownValue(REVENUE_CELL, "2%", "10%")],
            KeptCells = [.. Enumerable.Range(1, 12).Select(static row => new ReportKeptCell($"Checks!B{row}", "7", "0"))],
            Cells = [new ChangedCell(REVENUE_CELL, "0.02", "0.1", null, null)],
            MovedResultCount = 2,
        };

        PreviewFocus focus = GetReportWorkbookPreviewQueryHandler.FocusOf(check);

        Assert.Equal(["Ratios!C9", "Checks!B1", "Checks!B2"], focus.Cells.Take(3));
        Assert.Equal(11, focus.Cells.Count);
        Assert.Equal(("38.4%", "2%", "1.13x"), (focus.ShownBefore["Ratios!C4"], focus.ShownBefore[REVENUE_CELL], focus.ShownBefore["Ratios!C9"]));
        Assert.True(focus.ListsEveryMove);
        Assert.False(GetReportWorkbookPreviewQueryHandler.FocusOf(check with { MovedResultCount = 3 }).ListsEveryMove);
        Assert.False(GetReportWorkbookPreviewQueryHandler.FocusOf(check with { Recalculated = false }).ListsEveryMove);
        Assert.Same(PreviewFocus.None, GetReportWorkbookPreviewQueryHandler.FocusOf(null));
    }

    [Fact]
    public async Task APreview_WhenAsManyAsMayRunAreRunning_AsksToTryAgain_AndRunsOnceOneIsDone()
    {
        await SeedAsync(withWordCopy: false);
        ProposedSet set = await ProposeAsync(_seeded.WorkbookId);
        _previews = new WorkbookPreviewGate(Options.Create(new ReportAgentSettings { MaxWorkbookPreviewsAtOnce = 1 }), new ClockThatRunsOut());
        using (await _previews.EnterAsync(_ct))
        {
            Error busy = (await PreviewAsync(_seeded.WorkbookId, set.PendingId)).FirstError;
            Assert.Equal(ReportWorkbookVersions.PREVIEW_BUSY_CODE, busy.Code);
            Assert.NotNull(ServiceUnavailableError.RetryAfterOf(busy));
            Assert.Equal(ReportWorkbookVersions.NOT_FOUND_CODE, (await PreviewAsync(_seeded.WorkbookId, _seeded.InputId)).FirstError.Code);
        }

        Assert.False((await PreviewAsync(_seeded.WorkbookId, set.PendingId)).IsError);
    }

    [Fact]
    public void APreviewOfOneFile_IsRefusedInTheWordsOfTheRequest()
    {
        FluentValidation.Results.ValidationFailure failure = Assert.Single(new GetReportWorkbookPreviewQueryValidator()
            .Validate(new GetReportWorkbookPreviewQuery(ORG_ID, "run", "file", "file")).Errors);

        Assert.Equal(("changedFileId", "A preview compares two files of one workbook. Name another file than the first."), (failure.PropertyName, failure.ErrorMessage));
    }

    [Fact]
    public async Task AWordCopyPreparedForAnAcceptThatSavedNothing_IsDeleted_AndTheSavedOneStays()
    {
        await SeedAsync(withWordCopy: true);
        ProposedSet set = await ProposeAsync(_seeded.WorkbookId);
        int before = _storage.Count;
        using IServiceScope scope = _services.CreateScope();
        ReportWorkbookVersions versions = scope.ServiceProvider.GetRequiredService<ReportWorkbookVersions>();
        PreparedWorkbooks secondRequest = (await versions.PrepareAcceptAsync(new SetDecision(ORG_ID, _seeded.ExecutionId, set.Id, ANALYST), _ct)).Value;

        Assert.False((await AcceptAsync(set.Id)).IsError);
        await versions.ReleaseAsync(secondRequest, mayHaveCommitted: true);

        Assert.Equal(before + 1, _storage.Count);
        string saved = (await _context.ReportFileRevisions.AsNoTracking().SingleAsync(_ct)).ReplacementWordDocumentId!;
        string savedPath = await _context.Documents.AsNoTracking().Where(row => row.Id == saved).Select(static row => row.FileMetadata!.ExternalStoragePath!).SingleAsync(_ct);
        Assert.True(await _storage.ExistsAsync(ORG_ID, StorageCategories.Documents, savedPath));
    }

    private async Task<ErrorOr<Success>> AcceptAsync(string setId, string? version = null, bool confirmed = false)
    {
        _context.ChangeTracker.Clear();
        string seen = version ?? (await _context.ReportProposalSets.AsNoTracking().SingleAsync(row => row.Id == setId, _ct)).Version;
        using IServiceScope scope = _services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ReportParagraphWriter>()
            .AcceptSetAsync(new SetAcceptance(new SetDecision(ORG_ID, _seeded.ExecutionId, setId, ANALYST), seen, confirmed), _ct);
    }

    private async Task<ErrorOr<Success>> UndoAsync(string setId)
    {
        _context.ChangeTracker.Clear();
        using IServiceScope scope = _services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ReportParagraphWriter>()
            .RestoreSetAsync(new SetDecision(ORG_ID, _seeded.ExecutionId, setId, ANALYST), _ct);
    }

    private async Task<ErrorOr<Success>> RestoreAsync(string fileId, int version, int? currentVersion = null)
    {
        _context.ChangeTracker.Clear();
        using IServiceScope scope = _services.CreateScope();
        return await new RestoreReportWorkbookVersionCommandHandler(scope.ServiceProvider.GetRequiredService<ReportWorkbookVersions>())
            .Handle(new RestoreReportWorkbookVersionCommand(ORG_ID, ANALYST, _seeded.ExecutionId, fileId, version, currentVersion), _ct);
    }

    private async Task<List<ReportWorkbookVersionDto>> VersionsAsync(string fileId)
    {
        ErrorOr<List<ReportWorkbookVersionDto>> versions = await VersionsRawAsync(fileId);
        Assert.False(versions.IsError, versions.IsError ? versions.FirstError.Description : null);
        return versions.Value;
    }

    private async Task<ErrorOr<List<ReportWorkbookVersionDto>>> VersionsRawAsync(string fileId)
    {
        _context.ChangeTracker.Clear();
        using IServiceScope scope = _services.CreateScope();
        return await new ListReportWorkbookVersionsQueryHandler(
                scope.ServiceProvider.GetRequiredService<ReportWorkbookVersions>(),
                scope.ServiceProvider.GetRequiredService<IUserDisplayNameResolver>())
            .Handle(new ListReportWorkbookVersionsQuery(ORG_ID, _seeded.ExecutionId, fileId), _ct);
    }

    private async Task<ErrorOr<ReportWorkbookPreviewDto>> PreviewAsync(string fileId, string changedFileId, string organizationId = ORG_ID)
    {
        _context.ChangeTracker.Clear();
        using IServiceScope scope = _services.CreateScope();
        return await new GetReportWorkbookPreviewQueryHandler(scope.ServiceProvider.GetRequiredService<ReportWorkbookVersions>(), _previews)
            .Handle(new GetReportWorkbookPreviewQuery(organizationId, _seeded.ExecutionId, fileId, changedFileId), _ct);
    }

    private async Task<List<RunDocument>> RunDocumentsAsync()
    {
        _context.ChangeTracker.Clear();
        using IServiceScope scope = _services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<RunDocumentStager>().ReportDocumentsAsync(ORG_ID, _seeded.ExecutionId, static _ => false, _ct))!;
    }

    private Task<DocumentInfo> InfoAsync(string documentId)
    {
        return _context.DocumentInfos.AsNoTracking().SingleAsync(row => row.DocumentId == documentId, _ct);
    }

    private async Task<byte[]?> BytesAsync(string documentId)
    {
        string path = await _context.Documents.AsNoTracking().Where(row => row.Id == documentId).Select(static row => row.FileMetadata!.ExternalStoragePath!).SingleAsync(_ct);
        return _storage.GetTestFile(ORG_ID, StorageCategories.Documents, path);
    }

    private static byte[] Fixture(string name)
    {
        return System.IO.File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestResources", "CellCheck", name));
    }

    private static byte[] PartBytes(ZipArchive package, string part)
    {
        using Stream stream = package.GetEntry(part)!.Open();
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static byte[] Original()
    {
        return Fixture("original.xlsm");
    }

    /// <summary>The cell check's original workbook with revenue set to <paramref name="revenue"/>, so each version's file differs.</summary>
    private static byte[] Edited(string revenue = EDITED_REVENUE)
    {
        using var source = new ZipArchive(new MemoryStream(Original()), ZipArchiveMode.Read);
        using var target = new MemoryStream();
        using (var rewritten = new ZipArchive(target, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (ZipArchiveEntry entry in source.Entries)
            {
                using Stream read = entry.Open();
                using var bytes = new MemoryStream();
                read.CopyTo(bytes);
                byte[] content = entry.FullName == "xl/worksheets/sheet1.xml"
                    ? Encoding.UTF8.GetBytes(Regex.Replace(Encoding.UTF8.GetString(bytes.ToArray()), @"(<c r=""B2"" s=""1""><v>)[^<]*(</v>)", $"${{1}}{revenue}${{2}}"))
                    : bytes.ToArray();
                ZipArchiveEntry copy = rewritten.CreateEntry(entry.FullName);
                copy.LastWriteTime = entry.LastWriteTime;
                using Stream write = copy.Open();
                write.Write(content);
            }
        }

        return target.ToArray();
    }

    /// <summary>
    /// An open set of the analyst's that changes the workbook <paramref name="workbookId"/> from its
    /// current value of revenue to the next, with its pending file stored as the gate stores one,
    /// and a completed turn that sent it.
    /// </summary>
    /// <param name="headline">The warning lines the item's check puts at the top of the set; the set itself is left without its warning.</param>
    private async Task<ProposedSet> ProposeAsync(string workbookId, string newRevenue = EDITED_REVENUE, bool passed = true, IReadOnlyList<string>? headline = null)
    {
        _context.ChangeTracker.Clear();
        byte[] content = Edited(newRevenue);
        int number = await _context.AgentConversationTurns.CountAsync(_ct) + 1;
        string oldRevenue = await RevenueOfAsync(workbookId);
        var turn = new AgentConversationTurn
        {
            ConversationId = _seeded.ConversationId,
            UserId = ANALYST,
            Number = number,
            UserMessage = REQUEST,
            ModelId = "model",
            Status = AgentConversationTurnStatus.Completed,
        };
        string storagePath = Guid.NewGuid().ToString();
        _storage.AddTestFile(ORG_ID, StorageCategories.Documents, storagePath, content);
        var file = new FileMetadata(ORG_ID, "spread-edit.xlsm", content.Length, StorageProvider.Database, storagePath);
        var pending = new Document(file, WORKBOOK)
        {
            OrganizationId = ORG_ID,
            Name = "spread-edit",
            MadeFromDocumentId = workbookId,
            Sources = [Document.PENDING_WORKBOOK_SOURCE],
        };
        var check = new ReportWorkbookCheck(1, passed, passed ? [] : ["The file changed a cell that is not listed."], Recalculated: false)
        {
            File = passed ? new ReportPendingWorkbook(pending.Id, new string('a', 64), content.Length, WORKBOOK.ToContentType()) : null,
            Cells = [new ChangedCell(REVENUE_CELL, oldRevenue, null, newRevenue, null)],
            Headline = headline ?? [],
            StoredShown = [new ReportShownValue(REVENUE_CELL, $"{REVENUE_CELL} shows {oldRevenue}", $"{REVENUE_CELL} shows {newRevenue}")],
            RowLabels = new Dictionary<string, string> { [REVENUE_CELL] = "Revenue" },
            ColumnHeadings = new Dictionary<string, string> { [REVENUE_CELL] = "FY2026" },
        };
        var set = new ReportProposalSet
        {
            OrganizationId = ORG_ID,
            WorkflowExecutionId = _seeded.ExecutionId,
            ConversationId = _seeded.ConversationId,
            TurnId = turn.Id,
            Items =
            [
                new ReportProposalItem
                {
                    Kind = ReportProposalItemKind.Workbook,
                    TargetId = workbookId,
                    BaseSha256 = new string('b', 64),
                    NewContent = new ReportWorkbookProposal("Spread.xlsm", "spread.xlsm", [REVENUE_CELL], []) { Check = check }.ToJson(),
                    Explanation = EXPLANATION,
                    ArgumentsSha256 = new string('c', 64),
                    TurnId = turn.Id,
                },
            ],
        };
        _ = _context.AgentConversationTurns.Add(turn);
        _ = _context.FileMetadata.Add(file);
        _ = _context.Documents.Add(pending);
        _ = _context.ReportProposalSets.Add(set);
        _ = await _context.SaveChangesAsync(_ct);
        _context.ChangeTracker.Clear();
        return new ProposedSet(set.Id, set.Version, pending.Id);
    }

    private async Task<string> RevenueOfAsync(string workbookId)
    {
        ReportFileRevision? made = await _context.ReportFileRevisions.AsNoTracking().SingleOrDefaultAsync(row => row.ReplacementDocumentId == workbookId, _ct);
        return made is null ? ORIGINAL_REVENUE : ReportWorkbookVersions.CellsOf(made.Cells).Single().NewValue!;
    }

    /// <summary>
    /// A completed run whose output class holds the cell check's original workbook and, when
    /// <paramref name="withWordCopy"/>, its Word copy made by the open converter, as Json2Xlsx makes
    /// one; an input workbook; and the analyst's conversation on the report.
    /// </summary>
    /// <param name="outputFileName">The Json2Xlsx block's output name for both files; null names them <c>xlsx-{tag}</c> and <c>word-{tag}</c> as the block does without one.</param>
    /// <param name="secondWorkbook">Adds a second output workbook of the same name, so the one Word copy cannot be told apart.</param>
    private async Task SeedAsync(bool withWordCopy, string? outputFileName = WORKBOOK_NAME, bool secondWorkbook = false)
    {
        _ = _context.Organizations.Add(new Organization("Versions organization", ORG_ID));
        string jobId = Guid.NewGuid().ToString("N");
        var execution = new WorkflowExecution
        {
            OrganizationId = ORG_ID,
            Title = "Spread run",
            WorkflowState = WorkflowState.Confirmed,
            JobId = jobId,
            CompletedAt = DateTime.UtcNow,
        };
        var workflow = new Workflow("Spread") { Id = execution.Id, OrganizationId = ORG_ID };
        _ = new DocumentClass(workflow, INPUT_CLASS) { DisplayName = "Accounts" };
        _ = new DocumentClass(workflow, OUTPUT_CLASS) { DisplayName = WORKBOOK_NAME, IsOutputDocument = true };
        _ = _context.Workflows.Add(workflow);
        _ = _context.WorkflowExecutions.Add(execution);
        string workbookStem = outputFileName ?? $"xlsx-{BLOCK_TAG}";
        string wordStem = outputFileName ?? $"word-{BLOCK_TAG}";
        (Document workbook, string workbookPath) = AddDocument(jobId, workbookStem + ".xlsm", OUTPUT_CLASS, Original(), WORKBOOK);
        if (secondWorkbook)
        {
            _ = AddDocument(jobId, workbookStem + ".xlsx", OUTPUT_CLASS, Original(), MediaType.ApplicationVndOpenXmlFormatsOfficeDocumentSpreadsheetMlSheet);
        }

        (Document input, _) = AddDocument(jobId, "Accounts.xlsm", INPUT_CLASS, Original(), WORKBOOK);
        string? wordId = null;
        if (withWordCopy)
        {
            byte[] docx = _services.GetRequiredService<IWorkbookToWordConverter>().ConvertToWord(Original());
            wordId = AddDocument(jobId, wordStem + ".docx", OUTPUT_CLASS, docx, WORD).Document.Id;
        }

        var conversation = new AgentConversation
        {
            OrganizationId = ORG_ID,
            UserId = ANALYST,
            Purpose = ReportAgentConversation.PURPOSE,
            SubjectId = execution.Id,
            ModelId = "model",
        };
        _ = _context.AgentConversations.Add(conversation);
        _ = _context.Users.Add(new User { Id = ANALYST, UserName = ANALYST, FirstName = "Analyst", LastName = "Versions", Email = "analyst@example.com", OrganizationId = ORG_ID });
        _ = await _context.SaveChangesAsync(_ct);
        _context.ChangeTracker.Clear();
        _seeded = new Seeded(execution.Id, jobId, conversation.Id, workbook.Id, workbookPath, wordId, input.Id);
    }

    private (Document Document, string Path) AddDocument(string jobId, string name, string documentClass, byte[] content, MediaType mediaType)
    {
        string storagePath = Guid.NewGuid().ToString();
        _storage.AddTestFile(ORG_ID, StorageCategories.Documents, storagePath, content);
        var file = new FileMetadata(ORG_ID, name, content.Length, StorageProvider.Database, storagePath);
        var document = new Document(file, mediaType) { OrganizationId = ORG_ID, Name = Path.GetFileNameWithoutExtension(name), Class = documentClass };
        _ = _context.FileMetadata.Add(file);
        _ = _context.Documents.Add(document);
        _ = _context.DocumentInfos.Add(new DocumentInfo(document.Id) { JobId = jobId, DocumentClass = documentClass, ShouldBeDisplayedInOutput = true });
        return (document, storagePath);
    }

    private sealed record Seeded(string ExecutionId, string JobId, string ConversationId, string WorkbookId, string WorkbookPath, string? WordId, string InputId);

    private sealed record ProposedSet(string Id, string Version, string PendingId);

    /// <summary>A clock on which every wait is over at once.</summary>
    private sealed class ClockThatRunsOut : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            return base.CreateTimer(callback, state, TimeSpan.Zero, period);
        }
    }
}
