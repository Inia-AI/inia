using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ErrorOr;
using IniaAi.Application.ReportAgent;
using IniaAi.Application.RunDocuments;
using IniaAi.Common.Enums;
using IniaAi.Common.Interfaces.Persistence;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Configuration.Storage;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.Documents;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Entities.Workflows;
using IniaAi.Domain.Enums;
using IniaAi.Domain.UserData.Interfaces;
using IniaAi.FileFormats;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Infrastructure.Services;
using IniaAi.Testing.DependencyInjection;
using IniaAi.WebApi.Contracts.Responses.WorkflowReports;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace IniaAi.Application.UnitTests.ReportAgent;

/// <summary>
/// One growth input of a model workbook moves revenue, profit, cash and a cover ratio, and the report
/// and a second output workbook still hold the old figures. The model calculates in fractions and
/// shows whole numbers, as a real model does, and the runtime lists formula results only, never the
/// typed input. Every name and figure is invented.
/// </summary>
public sealed partial class ReportFollowsWorkbookTests : IDisposable
{
    private const string ORG_ID = "org-follows";
    private const string ANALYST = "analyst-follows";
    private const string OUTPUT_CLASS = "model";
    private const string MODEL_FILE = "Model.xlsx";
    private const string STRESS_FILE = "Stress cases.xlsx";
    private const string OUT_MODEL = "model.xlsx";
    private const string OUT_STRESS = "stress.xlsx";
    private const string GROWTH_CELL = "Projection!B2";
    private const string WHOLE = "#,##0";
    private const double OLD_REVENUE = 4908592;
    private const double NEW_REVENUE = 5293580;
    private const double NEW_PROFIT = 802844.31;

    private const string TABLE_IN_A_PARAGRAPH = "<table><tr><td>Revenue</td><td>4,908,592</td></tr><tr><td>Net income</td><td>586,837</td></tr></table>";
    private const string ARABIC = "<p dir=\"rtl\">من المتوقع نمو المبيعات بنسبة 2% لتصل الإيرادات إلى 4,908,592 في السنة الأولى.</p>";
    private const string RATIO = "<p>The base case DSCR is 1.12, above the covenant.</p>";
    private const string GROWTH = "<p>Year 1 assumes sales growth of 2%.</p>";
    private const string OTHER_PERCENTAGE = "<p>Late payments stayed at 2% of invoices.</p>";
    private const string OTHER_RATIO = "<p>Note 1.12 sets out the lease terms.</p>";

    private static readonly DateTimeOffset _builtAt = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>The model's rows: label, original value, edited value, number format, and the formula, none for the typed input.</summary>
    private ModelRow[] _model =
    [
        new("Sales growth", 0.02, 0.10, "0%", null),
        new("Base year sales", 4812345, 4812345, WHOLE, null),
        new("Revenue", 4908591.9, 5293579.5, WHOLE, "B3*(1+B2)"),
        new("Operating profit", 733546.542, 802844.31, WHOLE, "B4*0.18-150000"),
        new("Net income", 586837.2336, 642275.448, WHOLE, "B5*0.8"),
        new("Closing cash", 796837.2336, 852275.448, WHOLE, "B6+210000"),
        new("DSCR", 1.12, 1.2258058, "0.00", "B6/523961.8"),
    ];

    private readonly Microsoft.Extensions.DependencyInjection.ServiceProvider _services;
    private readonly UserDataDbContext _context;
    private readonly IUserDataUnitOfWork _userData;
    private readonly RunDocumentStager _documents;
    private readonly ReportPendingWorkbooks _pending;
    private readonly TestFileStorageService _storage;
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly Dictionary<string, string> _paragraphs = [];
    private readonly Recalculator _recalculator;

    /// <summary>The cells of the second workbook when a test sets them, in place of those <see cref="Stress"/> gives.</summary>
    private Cell[]? _stress;
    private string _executionId = null!;
    private string _turnId = null!;
    private string _modelId = null!;
    private string _stressId = null!;
    private string _lastStoragePath = null!;
    private ReportFigureGate _gate = null!;

    public ReportFollowsWorkbookTests()
    {
        _recalculator = new Recalculator(this);
        var services = new ServiceCollection();
        _ = services.AddSqliteTestDatabaseServices();
        _ = services.AddTestFileStorage().AddLogging().AddOpenFileFormats().AddScoped<RunDocumentStager>().AddScoped<ReportPendingWorkbooks>();
        _services = services.BuildServiceProvider();
        _context = _services.GetRequiredService<UserDataDbContext>();
        _userData = _services.GetRequiredService<IUserDataUnitOfWork>();
        _documents = _services.GetRequiredService<RunDocumentStager>();
        _pending = _services.GetRequiredService<ReportPendingWorkbooks>();
        _storage = _services.GetRequiredService<TestFileStorageService>();
    }

    public void Dispose()
    {
        _context.Dispose();
        _services.Dispose();
    }

    [Fact]
    public async Task AMovedModel_BringsEveryPlaceThatStatesAnOldFigure_AndNoLookAlike()
    {
        await SeedAsync(TABLE_IN_A_PARAGRAPH, ARABIC, RATIO, GROWTH, OTHER_PERCENTAGE, OTHER_RATIO);
        await ProposeModelAsync();

        string sent = Assert.IsType<string>((await EndRoundAsync(1, "I changed the growth.")).ContinueWith);

        Assert.Equal(["4,908,592", "586,837"], StatedIn(sent, TABLE_IN_A_PARAGRAPH));
        Assert.Equal(["4,908,592", "2%"], StatedIn(sent, ARABIC));
        Assert.Equal(["1.12"], StatedIn(sent, RATIO));
        Assert.Equal(["2%"], StatedIn(sent, GROWTH));
        Assert.Empty(StatedIn(sent, OTHER_PERCENTAGE));
        Assert.Empty(StatedIn(sent, OTHER_RATIO));
        Assert.Contains("(the table in Projections · Results) still states 4,908,592, 1.12.", sent, StringComparison.Ordinal);
        Assert.Contains($"{STRESS_FILE} holds typed copies of figures that a change of another workbook in the draft replaces: Stress!B2 (4,908,592, now 5,293,580), Stress!B3 (733,547, now 802,844).", sent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AShortFigurePastTheListedResults_IsStillFoundBesideItsLabel()
    {
        _model =
        [
            new("Sales growth", 0.02, 0.10, "0%", null),
            .. Enumerable.Range(1, ReportWorkbookCheck.MAX_MOVED_RESULTS + 10).Select(static line => new ModelRow($"Line {line}", 7000000 + line, 8000000 + line, WHOLE, "B2*2")),
            new("Stock turnover", 1.12, 1.23, "0.00", "B2*3"),
        ];
        const string TURNOVER = "<p>Stock turnover is 1.12 in the base case.</p>";
        await SeedAsync(TURNOVER, OTHER_RATIO);
        await ProposeModelAsync();

        string sent = Assert.IsType<string>((await EndRoundAsync(1, "I changed the growth.")).ContinueWith);

        Assert.Equal(["1.12"], StatedIn(sent, TURNOVER));
        Assert.Empty(StatedIn(sent, OTHER_RATIO));
    }

    [Fact]
    public async Task WithNoRecalculation_TheFiguresInTheFileStillBringTheParagraphs()
    {
        await SeedAsync(ARABIC, RATIO);
        _recalculator.Available = false;
        await ProposeModelAsync();

        string sent = Assert.IsType<string>((await EndRoundAsync(1, "I changed the growth.")).ContinueWith);

        Assert.Equal(["4,908,592", "2%"], StatedIn(sent, ARABIC));
        Assert.Equal(["1.12"], StatedIn(sent, RATIO));
    }

    [Fact]
    public async Task WhenTheLastRoundLeavesOldFigures_TheDraftNamesTheParagraphAndTheOtherWorkbook()
    {
        await SeedAsync(ARABIC);
        await ProposeModelAsync();

        AgentConversationRoundReview review = await EndRoundAsync(ReportFigureGate.MAX_ROUNDS, "I changed the growth. Tell me if you want the report to match.");

        Assert.Null(review.ContinueWith);
        string notice = Assert.IsType<string>((await SetAsync()).FigureNotice);
        Assert.Contains("Projections · Part 1", notice, StringComparison.Ordinal);
        Assert.Contains("still show old figures, such as 4,908,592. ", notice, StringComparison.Ordinal);
        Assert.Contains("Stress cases.xlsx, Stress!B2", notice, StringComparison.Ordinal);
        Assert.Contains("sk Inia to update", notice, StringComparison.Ordinal);
        Assert.DoesNotContain("on purpose", notice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WhenIniaKeepsALongFigure_TheDraftAsksTheAnalystToCheckIt()
    {
        await SeedAsync(ARABIC, RATIO);
        await ProposeModelAsync();
        string sent = Assert.IsType<string>((await EndRoundAsync(1, "I changed the growth.")).ContinueWith);
        string keep = string.Join('\n', Lines(sent).Select(static line => $"KEEP F{line.Groups["number"].Value}"));

        AgentConversationRoundReview review = await EndRoundAsync(2, keep + "\nThe report means other figures.");

        Assert.Null(review.ContinueWith);
        string notice = Assert.IsType<string>((await SetAsync()).FigureNotice);
        Assert.Contains(" 2 places still show the old figure 4,908,592. Inia left them on purpose. Please check: Projections · Part 1, the table in Projections · Results.", notice, StringComparison.Ordinal);
        Assert.DoesNotContain("1.12", notice, StringComparison.Ordinal);
        Assert.Contains("Stress!B2", notice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CopiesTheDraftChanges_AreNotNamed_InThisMessageOrTheNext()
    {
        await SeedAsync(ARABIC);
        await ProposeModelAsync();
        await ProposeWorkbookAsync(_stressId, Stress(), OUT_STRESS, ["Stress!B2", "Stress!B3"]);
        AgentRunRecarriedFile stress = Out(OUT_STRESS, Stress(NEW_REVENUE, NEW_PROFIT));

        string sent = Assert.IsType<string>((await EndRoundAsync(1, "I changed both.", stress)).ContinueWith);
        Assert.DoesNotContain(STRESS_FILE, sent, StringComparison.Ordinal);
        _ = await EndRoundAsync(ReportFigureGate.MAX_ROUNDS, "I changed both.", stress);
        Assert.DoesNotContain("Stress", (await SetAsync()).FigureNotice, StringComparison.Ordinal);

        await NextTurnAsync();
        await ProposeWorkbookAsync(_modelId, Model(edited: false), OUT_MODEL, [GROWTH_CELL], "The same test again.");
        _ = await EndRoundAsync(ReportFigureGate.MAX_ROUNDS, "The model again.");

        Assert.DoesNotContain("Stress", (await SetAsync()).FigureNotice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheAnalystReadsFileNamesWithoutTheirIds_AndEachCitationIsStillInTheAnswer()
    {
        const string PRINTED = "Revenue 4,908,592";
        const string NAME = "Model-3f2b8c1e-5d47-4a90-9c36-7e1f0a2b4d58.xlsx";
        const string CITED = $"\"{PRINTED}\" ({NAME}, page 2)";
        await SeedAsync(ARABIC);
        AgentConversationTurn turn = await _context.AgentConversationTurns.SingleAsync(row => row.Id == _turnId, _ct);
        turn.Status = AgentConversationTurnStatus.Completed;
        turn.AnswerMarkdown = $"Revenue is 4,908,592: {CITED}.";
        ReportAgentCitationDto stored = new() { Text = CITED, Quote = PRINTED, Document = NAME, Page = 2, DocumentId = _modelId, PageId = "page-2", PageNumber = 2 };
        _ = _context.Set<ReportAgentTurn>().Add(new ReportAgentTurn { TurnId = _turnId, ConversationId = turn.ConversationId, CitationsJson = JsonSerializer.Serialize(new[] { stored }, JsonSerializerOptions.Web) });
        _ = await _context.SaveChangesAsync(_ct);
        AgentConversation conversation = await _context.AgentConversations.SingleAsync(_ct);

        ReportAgentTurnDto view = Assert.Single(await new ReportAgentTurnViews(_userData, new AgentRunActivityFeed(), new ReportProposalSetViews(_userData)).ViewsAsync(conversation, [turn], _ct));

        ReportAgentCitationDto citation = Assert.Single(view.Citations);
        Assert.Equal("Revenue is 4,908,592: \"Revenue 4,908,592\" (Model.xlsx, page 2).", view.Answer);
        Assert.Contains(citation.Text, view.Answer, StringComparison.Ordinal);
        Assert.Equal((MODEL_FILE, _modelId, "page-2"), (citation.Document, citation.DocumentId, citation.PageId));
    }

    [Fact]
    public async Task TwoResultsThatWereEqual_AndMoveApart_GiveEachCopyItsOwnNewValue()
    {
        const double WAS = 1015440;
        _model =
        [
            new("Fees", 400000, 250000, WHOLE, null),
            new("Net income", WAS, 812300, WHOLE, "B2*2"),
            new("Profit before tax", WAS, 790115, WHOLE, "B2*3"),
        ];
        _stress = [new("Net  income:", WAS, WHOLE, null), new("Profit before tax", WAS, WHOLE, null), new("Net income before tax", WAS, WHOLE, null)];
        await SeedAsync("<p>No figure.</p>");
        await ProposeModelAsync();

        string sent = Assert.IsType<string>((await EndRoundAsync(1, "I changed the fees.")).ContinueWith);

        Assert.Contains(
            "Stress!B2 (1,015,440, now 812,300), Stress!B3 (1,015,440, now 790,115), Stress!B4 (1,015,440, now 812,300 for Net income or 790,115 for Profit before tax).",
            sent,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task AParagraphTheDraftCorrected_IsNotStale_WhenASeriesShifts()
    {
        const string OLD = "<p>The DSCR is 1.12 in year 1 and 1.23 in year 2.</p>";
        _model = [new("DSCR, year 1", 1.12, 1.23, "0.00", null), new("DSCR, year 2", 1.23, 1.35, "0.00", "B2+0.12")];
        _stress = [new("Deposits", 3120400, WHOLE, null)];
        await SeedAsync(OLD, "<p>The DSCR was 1.23 at its best.</p>");
        await ProposeModelAsync();
        await AddParagraphItemAsync(OLD, "<p>The DSCR is 1.23 in year 1 and 1.35 in year 2.</p>");

        string sent = Assert.IsType<string>((await EndRoundAsync(1, "I changed the cover.")).ContinueWith);

        Assert.Empty(StatedIn(sent, OLD));
        Assert.Equal(["1.23"], StatedIn(sent, "<p>The DSCR was 1.23 at its best.</p>"));
    }

    [Fact]
    public async Task ATextCellTheDraftCorrected_IsNotStale_WhenASeriesShifts()
    {
        _model = [new("DSCR, year 1", 1.12, 1.23, "0.00", null), new("DSCR, year 2", 1.23, 1.35, "0.00", "B2+0.12")];
        _stress = [new("The DSCR is 1.12 in year 1 and 1.23 in year 2.", 7, WHOLE, null), new("The DSCR was 1.23 at its best.", 8, WHOLE, null)];
        await SeedAsync("<p>No figure.</p>");
        await ProposeModelAsync();
        await ProposeWorkbookAsync(_stressId, Stress(), OUT_STRESS, ["Stress!A2"]);
        _stress = [_stress[0] with { Label = "The DSCR is 1.23 in year 1 and 1.35 in year 2." }, _stress[1]];

        string sent = Assert.IsType<string>((await EndRoundAsync(1, "I changed both.", Out(OUT_STRESS, Stress()))).ContinueWith);

        Assert.DoesNotContain("Stress!A2", sent, StringComparison.Ordinal);
        Assert.Contains("cell Stress!A3, still states 1.23", sent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AChangedDate_FlagsNoDateAndNoCount()
    {
        const string DATE = "dd/mm/yyyy";
        _model = [new("Year end", 46022, 46387, DATE, null), new("Next year end", 46387, 46752, DATE, "B2+365")];
        _stress = [new("Shares held", 46022, WHOLE, null), new("Audit date", 46022, DATE, null)];
        await SeedAsync("<p>The year ended on 31/12/2025, with 46,022 shares held.</p>");
        await ProposeModelAsync();

        AgentConversationRoundReview review = await EndRoundAsync(1, "I moved the year end.");

        Assert.Null(review.ContinueWith);
        Assert.Null((await SetAsync()).FigureNotice);
    }

    [Fact]
    public async Task ATypedDate_IsNoCopyOfANumber()
    {
        _model = [new("Shares held", 46022, 47100, WHOLE, null)];
        _stress = [new("Audit date", 46022, "dd/mm/yyyy", null)];
        await SeedAsync("<p>No figure.</p>");
        await ProposeModelAsync();

        Assert.Null((await EndRoundAsync(1, "I changed the shares.")).ContinueWith);
    }

    [Fact]
    public async Task ACopyIniaLeftOnPurpose_BuysNoOtherRound()
    {
        Cell[] before = [new("Revenue", OLD_REVENUE, WHOLE, null), new("Break-even revenue", OLD_REVENUE, WHOLE, null)];
        _stress = before;
        await SeedAsync("<p>No figure.</p>");
        await ProposeModelAsync();
        string sent = Assert.IsType<string>((await EndRoundAsync(1, "I changed the growth.")).ContinueWith);
        Assert.Contains("Stress!B2", sent, StringComparison.Ordinal);
        Assert.Contains("Stress!B3", sent, StringComparison.Ordinal);
        await ProposeWorkbookAsync(_stressId, Stress(), OUT_STRESS, ["Stress!B2"]);
        _stress = [before[0] with { Value = NEW_REVENUE }, before[1]];

        AgentConversationRoundReview review = await EndRoundAsync(2, "I changed both. The break-even stays.", Out(OUT_STRESS, Stress()));

        Assert.Null(review.ContinueWith);
        string notice = Assert.IsType<string>((await SetAsync()).FigureNotice);
        Assert.Contains("Stress!B3", notice, StringComparison.Ordinal);
        Assert.DoesNotContain("Stress!B2", notice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALossInBrackets_IsOneLine_AsTheCellShowsIt()
    {
        const string LOSS = "<p>The net result was (84,215) in year 1.</p>";
        _model = [new("Net result", -84215, -60110, "#,##0;(#,##0)", null)];
        _stress = [new("Deposits", 3120400, WHOLE, null)];
        await SeedAsync(LOSS);
        await ProposeModelAsync();

        Assert.Equal(["(84,215)"], StatedIn(Assert.IsType<string>((await EndRoundAsync(1, "I changed the loss.")).ContinueWith), LOSS));
    }

    [Fact]
    public async Task AWorkbookThatCannotBeRead_IsNamedToTheAnalyst()
    {
        await SeedAsync("<p>No figure.</p>");
        _storage.AddTestFile(ORG_ID, StorageCategories.Documents, _lastStoragePath, "not a workbook"u8.ToArray());
        await ProposeModelAsync();

        _ = await EndRoundAsync(ReportFigureGate.MAX_ROUNDS, "I changed the growth.");

        Assert.Contains(
            "Stress cases.xlsx could not be read, so it may still show old figures. Please open it and check.",
            (await SetAsync()).FigureNotice,
            StringComparison.Ordinal);
    }

    [Fact]
    public void TheAnalystsSentence_NamesOneFigureOfACell_AsAPersonWritesIt()
    {
        StaleWorkbookCell[] cells = [.. new[] { "412618", "18.4%", "1,204.5", "733546" }.Select(static figure => new StaleWorkbookCell(STRESS_FILE, "Stress!A9", figure))];

        Assert.Equal(
            "Stress cases.xlsx, Stress!A9 still shows old figures, such as 412,618. Please check it.",
            OldFigureNotice.ForUnanswered([], StaleFigureCause.Set, cells));
    }

    [Fact]
    public async Task TheDraftNamesItsWorkbooksWithoutTheirIds_EverywhereTheAnalystReadsThem()
    {
        const string NAME = "Fund-3f2b8c1e-5d47-4a90-9c36-7e1f0a2b4d58.xlsx";
        const string OTHER = "Fund-9a7c4d20-1b3e-4f58-8a6d-2c5e7f901b34.xlsx";
        await SeedAsync(ARABIC);
        string jobId = (await _context.WorkflowExecutions.SingleAsync(_ct)).JobId!;
        string id = AddWorkbook(jobId, NAME, Model(edited: false));
        _ = await _context.SaveChangesAsync(_ct);
        _recalculator.Available = false;
        await ProposeWorkbookAsync(id, Model(edited: false), OUT_MODEL, [GROWTH_CELL], $"Raised the growth in {NAME}.");
        _ = await EndRoundAsync(ReportFigureGate.MAX_ROUNDS, "I changed the growth.");

        AssertNamed("Fund.xlsx", await DraftAsync());

        _ = AddWorkbook(jobId, OTHER, Model(edited: false));
        _ = await _context.SaveChangesAsync(_ct);

        AssertNamed("Fund-3f2b8c1e.xlsx", await DraftAsync());

        static void AssertNamed(string name, ReportProposalSetDto draft)
        {
            ReportProposalItemDto item = Assert.Single(draft.Items);
            Assert.Equal((name, $"Raised the growth in {name}."), (item.Workbook!.Name, item.Explanation));
            Assert.Contains($"The workbook {name} could not be recalculated", Assert.Single(item.Workbook.Headline), StringComparison.Ordinal);
            Assert.Contains($"The workbook {name} could not be recalculated", draft.HeadlineWarning, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("See Model-3f2b8c1e-5d47-4a90-9c36-7e1f0a2b4d58.xlsx.", "See Model.xlsx.")]
    [InlineData("Model-2025-final.xlsx", "Model-2025-final.xlsx")]
    [InlineData("3f2b8c1e-5d47-4a90-9c36-7e1f0a2b4d58.xlsx", "3f2b8c1e-5d47-4a90-9c36-7e1f0a2b4d58.xlsx")]
    public void AFileName_LosesOnlyAnIdAtItsEnd(string text, string shown)
    {
        Assert.Equal(shown, ReportFileNames.Of([text]).Shown(text));
    }

    /// <summary>The figures the numbered lines of <paramref name="sent"/> name for the paragraph that holds <paramref name="content"/>.</summary>
    private List<string> StatedIn(string sent, string content)
    {
        return [.. Lines(sent).Where(line => line.Groups["paragraph"].Value == _paragraphs[content]).Select(static line => line.Groups["figure"].Value)];
    }

    private static IEnumerable<Match> Lines(string sent)
    {
        return FigureLineRegex().Matches(sent);
    }

    private async Task NextTurnAsync()
    {
        _context.ChangeTracker.Clear();
        AgentConversationTurn first = await _context.AgentConversationTurns.SingleAsync(row => row.Id == _turnId, _ct);
        first.Status = AgentConversationTurnStatus.Completed;
        var next = new AgentConversationTurn { ConversationId = first.ConversationId, UserId = ANALYST, Number = 2, UserMessage = "Again.", ModelId = "model", Status = AgentConversationTurnStatus.Running };
        _ = _context.AgentConversationTurns.Add(next);
        _ = _context.Set<ReportAgentTurn>().Add(new ReportAgentTurn { TurnId = next.Id, ConversationId = next.ConversationId, ProposalSetId = (await SetAsync()).Id });
        _ = await _context.SaveChangesAsync(_ct);
        _turnId = next.Id;
    }

    private async Task<ReportProposalSetDto> DraftAsync()
    {
        ReportProposalSet set = await SetAsync();
        return (await new ReportProposalSetViews(_userData).ByTurnAsync(set.ConversationId, [_turnId], new Dictionary<string, string>(), _ct))[_turnId];
    }

    /// <summary>Adds the draft's new text of the paragraph that holds <paramref name="oldText"/>, as Inia's proposal stores it.</summary>
    private async Task AddParagraphItemAsync(string oldText, string newText)
    {
        ReportProposalSet set = await SetAsync();
        _ = _context.Set<ReportProposalItem>().Add(new ReportProposalItem { SetId = set.Id, Kind = ReportProposalItemKind.Paragraph, TargetId = _paragraphs[oldText], OldContent = oldText, NewContent = newText, Explanation = "Follows the model.", TurnId = _turnId });
        _ = await _context.SaveChangesAsync(_ct);
        _context.ChangeTracker.Clear();
    }

    private Task<ReportProposalSet> SetAsync()
    {
        return _context.ReportProposalSets.AsNoTracking().Include(static set => set.Items).SingleAsync(_ct);
    }

    private async Task ProposeModelAsync()
    {
        await ProposeWorkbookAsync(_modelId, Model(edited: false), OUT_MODEL, [GROWTH_CELL]);
    }

    private async Task ProposeWorkbookAsync(string workbookId, byte[] original, string outPath, IReadOnlyList<string> cells, string explanation = "Raised the growth as a test.")
    {
        _context.ChangeTracker.Clear();
        ErrorOr<ProposeWorkbookEditResult> proposed = await new ProposeWorkbookEditCommandHandler(_userData, _documents, _pending).Handle(
            new ProposeWorkbookEditCommand(ORG_ID, _executionId, _turnId, workbookId, Sha256(original), "out/" + outPath, cells, explanation, null, WithdrawnCells: null),
            _ct);
        Assert.False(proposed.IsError, proposed.IsError ? proposed.FirstError.Description : null);
    }

    private async Task<AgentConversationRoundReview> EndRoundAsync(int round, string answer, params AgentRunRecarriedFile[] more)
    {
        _context.ChangeTracker.Clear();
        AgentConversationTurn turn = await _context.AgentConversationTurns.AsNoTracking().SingleAsync(row => row.Id == _turnId, _ct);
        AgentConversationRoundReview review = await _gate.ReviewAsync(
            turn,
            ORG_ID,
            _executionId,
            new AgentConversationRound(round, IsLastRound: round == ReportFigureGate.MAX_ROUNDS, answer, [Out(OUT_MODEL, Model(edited: true)), .. more]),
            _ct);
        _context.ChangeTracker.Clear();
        return review;
    }

    private static AgentRunRecarriedFile Out(string path, byte[] content)
    {
        return new AgentRunRecarriedFile(path, content, Sha256(content));
    }

    private byte[] Model(bool edited)
    {
        return Workbook("Projection", [.. _model.Select(row => new Cell(row.Label, edited ? row.New : row.Old, row.Format, row.Formula))]);
    }

    /// <summary>The second workbook: typed copies of the model's revenue as shown and its operating profit as stored, a stress case of its own, and look-alikes.</summary>
    private byte[] Stress(double revenue = OLD_REVENUE, double profit = 733546.542)
    {
        return Workbook("Stress", _stress ?? [
            new Cell("Revenue, base case", revenue, WHOLE, null),
            new Cell("Operating profit, base case", profit, WHOLE, null),
            new Cell("Revenue, down 10%", revenue * 0.9, WHOLE, "B2*0.9"),
            new Cell("Late payments", 0.02, "0%", null),
            new Cell("Deposits", 3120400, WHOLE, null),
        ]);
    }

    /// <summary>A workbook with one sheet: a heading row, then a label in A and a value in B for each cell.</summary>
    private static byte[] Workbook(string sheet, IReadOnlyList<Cell> cells)
    {
        List<string> formats = [.. cells.Select(static cell => cell.Format).Distinct()];
        var rows = new StringBuilder("<row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>Year 1</t></is></c></row>");
        foreach ((Cell cell, int index) in cells.Select(static (cell, index) => (cell, index)))
        {
            string formula = cell.Formula is null ? string.Empty : $"<f>{cell.Formula}</f>";
            string value = cell.Value.ToString("R", CultureInfo.InvariantCulture);
            _ = rows.Append(CultureInfo.InvariantCulture, $"<row r=\"{index + 2}\"><c r=\"A{index + 2}\" t=\"inlineStr\"><is><t>{cell.Label}</t></is></c><c r=\"B{index + 2}\" s=\"{formats.IndexOf(cell.Format) + 1}\">{formula}<v>{value}</v></c></row>");
        }

        const string MAIN = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string OFFICE = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const string PACKAGE = "http://schemas.openxmlformats.org/package/2006";
        const string CONTENT = "application/vnd.openxmlformats-officedocument.spreadsheetml";
        string numberFormats = string.Concat(formats.Select(static (format, index) => $"<numFmt numFmtId=\"{164 + index}\" formatCode=\"{format}\"/>"));
        string styles = string.Concat(formats.Select(static (_, index) => $"<xf numFmtId=\"{164 + index}\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>"));
        (string Part, string Xml)[] parts =
        [
            ("[Content_Types].xml", $"<Types xmlns=\"{PACKAGE}/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"{CONTENT}.sheet.main+xml\"/><Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"{CONTENT}.worksheet+xml\"/><Override PartName=\"/xl/styles.xml\" ContentType=\"{CONTENT}.styles+xml\"/></Types>"),
            ("_rels/.rels", $"<Relationships xmlns=\"{PACKAGE}/relationships\"><Relationship Id=\"rId1\" Type=\"{OFFICE}/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>"),
            ("xl/workbook.xml", $"<workbook xmlns=\"{MAIN}\" xmlns:r=\"{OFFICE}\"><sheets><sheet name=\"{sheet}\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>"),
            ("xl/_rels/workbook.xml.rels", $"<Relationships xmlns=\"{PACKAGE}/relationships\"><Relationship Id=\"rId1\" Type=\"{OFFICE}/worksheet\" Target=\"worksheets/sheet1.xml\"/><Relationship Id=\"rId2\" Type=\"{OFFICE}/styles\" Target=\"styles.xml\"/></Relationships>"),
            ("xl/styles.xml", $"<styleSheet xmlns=\"{MAIN}\"><numFmts count=\"{formats.Count}\">{numberFormats}</numFmts><fonts count=\"1\"><font/></fonts><fills count=\"1\"><fill/></fills><borders count=\"1\"><border/></borders><cellStyleXfs count=\"1\"><xf/></cellStyleXfs><cellXfs count=\"{formats.Count + 1}\"><xf numFmtId=\"0\" xfId=\"0\"/>{styles}</cellXfs></styleSheet>"),
            ("xl/worksheets/sheet1.xml", $"<worksheet xmlns=\"{MAIN}\"><sheetData>{rows}</sheetData></worksheet>"),
        ];
        using var target = new MemoryStream();
        using (var archive = new ZipArchive(target, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string part, string xml) in parts)
            {
                // A fixed time, so two builds of one workbook are the same bytes however slow the run is.
                ZipArchiveEntry entry = archive.CreateEntry(part);
                entry.LastWriteTime = _builtAt;
                using var writer = new StreamWriter(entry.Open());
                writer.Write("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" + xml);
            }
        }

        return target.ToArray();
    }

    private static string Sha256(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    /// <summary>A run with the two workbooks, a report with <paramref name="paragraphs"/> and one table that Inia cannot change, and a running message.</summary>
    private async Task SeedAsync(params string[] paragraphs)
    {
        _ = _context.Organizations.Add(new Organization("Follows organization", ORG_ID));
        string jobId = Guid.NewGuid().ToString("N");
        var execution = new WorkflowExecution { OrganizationId = ORG_ID, Title = "Model run", WorkflowState = WorkflowState.Confirmed, JobId = jobId, CompletedAt = DateTime.UtcNow };
        var workflow = new Workflow("Model") { Id = execution.Id, OrganizationId = ORG_ID };
        _ = new DocumentClass(workflow, OUTPUT_CLASS) { DisplayName = "Model", IsOutputDocument = true };
        _ = _context.Workflows.Add(workflow);
        _ = _context.WorkflowExecutions.Add(execution);
        _modelId = AddWorkbook(jobId, MODEL_FILE, Model(edited: false));
        _stressId = AddWorkbook(jobId, STRESS_FILE, Stress());

        var report = new WorkflowReport { WorkflowExecutionId = execution.Id, OrganizationId = ORG_ID, Title = "Report" };
        var section = new ReportSection { WorkflowReportId = report.Id, WorkflowReport = report, Title = "Projections" };
        foreach (string content in paragraphs)
        {
            var paragraph = new ReportParagraph { SectionId = section.Id, Section = section, Order = section.Paragraphs.Count, Subtitle = $"Part {section.Paragraphs.Count + 1}", Content = content };
            section.Paragraphs.Add(paragraph);
            _paragraphs[content] = paragraph.Id;
        }

        section.Paragraphs.Add(new ReportParagraph
        {
            SectionId = section.Id,
            Section = section,
            Order = section.Paragraphs.Count,
            Subtitle = "Results",
            Kind = ReportParagraphKind.Table,
            TablePayload = new TableOutput { TableName = "Results", TableData = [["Revenue", "4,908,592"], ["DSCR", "1.12"]] },
        });
        report.Sections.Add(section);
        _ = _context.WorkflowReports.Add(report);
        var conversation = new AgentConversation { OrganizationId = ORG_ID, UserId = ANALYST, Purpose = ReportAgentConversation.PURPOSE, SubjectId = execution.Id, ModelId = "model" };
        var turn = new AgentConversationTurn { ConversationId = conversation.Id, UserId = ANALYST, Number = 1, UserMessage = "Show me a higher revenue as a test.", ModelId = "model", Status = AgentConversationTurnStatus.Running };
        _ = _context.AgentConversations.Add(conversation);
        _ = _context.AgentConversationTurns.Add(turn);
        _ = await _context.SaveChangesAsync(_ct);
        _context.ChangeTracker.Clear();
        _executionId = execution.Id;
        _turnId = turn.Id;
        _gate = new ReportFigureGate(
            _userData,
            new ReportWorkbookGate(_userData, _documents, _pending, _recalculator, NullLogger<ReportWorkbookGate>.Instance),
            workbookEditsOffered: true,
            NullLogger<ReportFigureGate>.Instance);
    }

    private string AddWorkbook(string jobId, string name, byte[] content)
    {
        string storagePath = _lastStoragePath = Guid.NewGuid().ToString();
        _storage.AddTestFile(ORG_ID, StorageCategories.Documents, storagePath, content);
        var file = new FileMetadata(ORG_ID, name, content.Length, StorageProvider.Database, storagePath);
        var document = new Document(file, MediaType.ApplicationVndOpenXmlFormatsOfficeDocumentSpreadsheetMlSheet) { OrganizationId = ORG_ID, Name = Path.GetFileNameWithoutExtension(name) };
        _ = _context.FileMetadata.Add(file);
        _ = _context.Documents.Add(document);
        _ = _context.DocumentInfos.Add(new DocumentInfo(document.Id) { JobId = jobId, DocumentClass = OUTPUT_CLASS, ShouldBeDisplayedInOutput = true });
        return document.Id;
    }

    [GeneratedRegex(@"^\[F(?<number>\d+)\] (?:Paragraph|Table) (?<paragraph>\S+) .* still states (?<figure>.+)\.\r?$", RegexOptions.Multiline)]
    private static partial Regex FigureLineRegex();

    private sealed record ModelRow(string Label, double Old, double New, string Format, string? Formula);

    private sealed record Cell(string Label, double Value, string Format, string? Formula);

    /// <summary>The runtime's final recalculation at its boundary: it lists the model's moved formula results, and never a typed cell.</summary>
    private sealed class Recalculator(ReportFollowsWorkbookTests test) : IAgentWorkbookRecalculator
    {
        public bool Available { get; set; } = true;

        public Task<WorkbookRecalculation> RecalculateAsync(ReadOnlyMemory<byte> original, ReadOnlyMemory<byte> edited, bool macroEnabled, IReadOnlyList<string> watch, CancellationToken cancellationToken)
        {
            if (!Available)
            {
                return Task.FromResult(new WorkbookRecalculation { UnavailableReason = WorkbookRecalculationReasons.TIMEOUT });
            }

            if (test._stress is null && edited.Span.SequenceEqual(test.Stress(NEW_REVENUE, NEW_PROFIT)))
            {
                var stressed = new RecalculatedValue(Number: NEW_REVENUE * 0.9);
                RecalculatedChange[] moved = [new("Stress!B4", new RecalculatedValue(Number: OLD_REVENUE * 0.9), stressed, stressed, "B2*0.9", WHOLE)];
                return Task.FromResult(new WorkbookRecalculation { Recalculated = true, Changes = moved, ChangedCount = moved.Length });
            }

            if (!edited.Span.SequenceEqual(test.Model(edited: true)))
            {
                return Task.FromResult(new WorkbookRecalculation { Recalculated = true });
            }

            List<RecalculatedChange> changes = [.. test._model
                .Select(static (row, index) => (Row: row, Cell: $"Projection!B{index + 2}"))
                .Where(static entry => entry.Row.Formula is not null)
                .Select(static entry => new RecalculatedChange(entry.Cell, new RecalculatedValue(Number: entry.Row.Old), new RecalculatedValue(Number: entry.Row.New), new RecalculatedValue(Number: entry.Row.New), entry.Row.Formula, entry.Row.Format))];
            return Task.FromResult(new WorkbookRecalculation { Recalculated = true, Changes = changes, ChangedCount = changes.Count });
        }
    }
}
