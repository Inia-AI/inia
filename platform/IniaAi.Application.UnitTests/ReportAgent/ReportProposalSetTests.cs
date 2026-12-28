using System.Globalization;
using ErrorOr;
using IniaAi.Application.Common.Services;
using IniaAi.Application.ReportAgent;
using IniaAi.Application.RunDocuments;
using IniaAi.Common.Interfaces.Persistence;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.Citations;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Enums;
using IniaAi.Domain.UserData.Interfaces;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Testing.DependencyInjection;
using IniaAi.WebApi.Contracts.Requests.WorkflowReports;
using IniaAi.WebApi.Contracts.Responses.WorkflowReports;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace IniaAi.Application.UnitTests.ReportAgent;

/// <summary>
/// Inia's proposals in a SQLite database: each <c>propose_paragraph_edit</c> refusal with its text,
/// the replace and repeat rules, one set per request, Accept writing every item or none, Discard,
/// Restore undoing an accepted set, a set going stale when its paragraph is written another way,
/// and a paragraph's History with the restore of an earlier version.
/// </summary>
public sealed class ReportProposalSetTests : IDisposable
{
    private const string ORG_ID = "org-proposals";
    private const string EXECUTION_ID = "exec-proposals";
    private const string ANALYST = "analyst-1";
    private const string SECTION_TITLE = "Financial performance";
    private const string REVENUE = "Revenue rose to <fact id=\"c0\">$412m</fact> in 2025.";
    private const string MARGIN = "Margin held at 12%.";
    private const string NEW_REVENUE = "<p>Revenue rose to <fact id=\"c0\">$412m</fact> in 2025, up 8%.</p>";
    private const string NEW_MARGIN = "<p>Margin held at 12.4%.</p>";
    private const string EXPLANATION = "Added the growth rate the analyst asked for.";
    private const string ARABIC_TABLE = "<table><tbody><tr><th>Owner</th><th>Share</th></tr><tr><td><span dir=\"rtl\">شركة المثال</span></td><td>{0}</td></tr></tbody></table>";

    private readonly Microsoft.Extensions.DependencyInjection.ServiceProvider _services;
    private readonly UserDataDbContext _context;
    private readonly IUserDataUnitOfWork _userData;
    private readonly ReportParagraphWriter _writer;
    private readonly RunDocumentStager _documents;
    private readonly EndTheTurnOnceItWasRead _endTheTurn = new();
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private string _conversationId = string.Empty;

    public ReportProposalSetTests()
    {
        var services = new ServiceCollection();
        _ = services.AddSqliteTestDatabaseServices(_endTheTurn);
        _ = services.AddTestFileStorage().AddLogging().AddScoped<RunDocumentStager>();
        _services = services.BuildServiceProvider();
        _context = _services.GetRequiredService<UserDataDbContext>();
        _userData = _services.GetRequiredService<IUserDataUnitOfWork>();
        _writer = new ReportParagraphWriter(_userData, NullLogger<ReportParagraphWriter>.Instance);
        _documents = _services.GetRequiredService<RunDocumentStager>();
    }

    private ReportPendingWorkbooks PendingWorkbooks()
    {
        return new ReportPendingWorkbooks(_userData, _services.GetRequiredService<IFileStorageManager>(), NullLogger<ReportPendingWorkbooks>.Instance);
    }

    public void Dispose()
    {
        _context.Dispose();
        _services.Dispose();
    }

    public static TheoryData<string, string, string, string, string> Refusals => new()
    {
        { ReportProposalErrors.INPUT_INVALID, "not an id!", "{base}", "<p>x</p>", "INPUT_INVALID: paragraphId is not a paragraph id from report.json. Send it as the tool's input schema describes." },
        { ReportProposalErrors.INPUT_INVALID, "revenue", "ABC", "<p>x</p>", "INPUT_INVALID: baseSha256 is not 64 lowercase hex characters. Send it as the tool's input schema describes." },
        { ReportProposalErrors.PARAGRAPH_NOT_FOUND, "missing", "{base}", "<p>x</p>", "PARAGRAPH_NOT_FOUND: no paragraph of kind Paragraph has id missing in this report. Take the id of a Paragraph from report.json and call again." },
        { ReportProposalErrors.PARAGRAPH_NOT_FOUND, "table", "{base}", "<p>x</p>", "PARAGRAPH_NOT_FOUND: no paragraph of kind Paragraph has id {id} in this report. Take the id of a Paragraph from report.json and call again." },
        { ReportProposalErrors.BASE_CHANGED, "revenue", "0000000000000000000000000000000000000000000000000000000000000000", "<p>x</p>", "BASE_CHANGED: the paragraph changed after report.json was staged, or baseSha256 is not its sha256 there. Tell the analyst the paragraph changed, and propose nothing more for it in this request." },
        { ReportHtml.TAG_NOT_ALLOWED, "revenue", "{base}", "<p>See <img src=\"x.png\"></p>", "TAG_NOT_ALLOWED: new text has <img> at character 8. Remove it and call again." },
        { ReportHtml.INVISIBLE_CHARACTER, "revenue", "{base}", "<p>Revenue​ rose</p>", "INVISIBLE_CHARACTER: new text has an invisible character (U+200B) at character 11. Remove it and call again." },
        { ReportProposalErrors.CITATION_NOT_FOUND, "revenue", "{base}", "<p><fact id=\"c9\">$9m</fact></p>", "CITATION_NOT_FOUND: newText has a <fact id=\"c9\"> marker that is not one of this paragraph's citations. Keep only the paragraph's own markers, give a new figure's source in sources, and call again." },
        { ReportProposalErrors.NO_CHANGE, "revenue", "{base}", REVENUE, "NO_CHANGE: newText is the paragraph's current text, and the draft holds no change of this paragraph to take out. Change the text, or leave the paragraph as it is." },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task ARefusedProposal_ReturnsItsCodeAndText_AndRecordsNothing(string code, string paragraph, string baseSha256, string newText, string message)
    {
        Seeded seeded = await SeedAsync();
        string id = paragraph switch
        {
            "revenue" => seeded.RevenueId,
            "table" => seeded.TableId,
            _ => paragraph,
        };

        ErrorOr<ProposeParagraphEditResult> result = await ProposeAsync(seeded.TurnId, id, newText, baseSha256 == "{base}" ? Base(id) : baseSha256);

        Assert.Equal(code, result.FirstError.Code);
        Assert.Equal(message.Replace("{id}", id, StringComparison.Ordinal), result.FirstError.Description);
        Assert.Empty(await _context.ReportProposalItems.ToListAsync(_ct));
    }

    [Fact]
    public async Task AnEmptyOrLongExplanation_IsRefusedWithItsCode()
    {
        Seeded seeded = await SeedAsync();

        ErrorOr<ProposeParagraphEditResult> empty = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE, explanation: " ");
        ErrorOr<ProposeParagraphEditResult> longOne = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE, explanation: new string('a', ReportAgentTools.EXPLANATION_MAX_LENGTH + 1));

        Assert.Equal("EXPLANATION_MISSING: explanation is empty. Say in one or two sentences what you changed and why, and call again.", empty.FirstError.Description);
        Assert.Equal("EXPLANATION_TOO_LONG: explanation is longer than 500 characters. Shorten it to one or two sentences and call again.", longOne.FirstError.Description);
    }

    [Fact]
    public async Task ASourceWhoseFigureIsNotInTheText_IsRefused_AndOneThatIs_IsRecorded()
    {
        Seeded seeded = await SeedAsync();

        ErrorOr<ProposeParagraphEditResult> missing = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE, sources: [new ProposedFigureSource("9%", ReportAgentTools.FROM_ANALYST)]);
        ErrorOr<ProposeParagraphEditResult> found = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE, sources: [new ProposedFigureSource("8%", ReportAgentTools.FROM_ANALYST)]);

        Assert.Equal(
            "SOURCE_NOT_IN_TEXT: sources item 1 names a figure that newText does not contain. Write the figure exactly as newText writes it, and call again.",
            missing.FirstError.Description);
        Assert.False(found.IsError);
        ReportProposalItem item = await _context.ReportProposalItems.SingleAsync(_ct);
        Assert.Contains("\"analyst\"", item.SourcesJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AProposalFromASettledTurn_IsRefused()
    {
        Seeded seeded = await SeedAsync();
        await SettleAsync(seeded.TurnId);

        ErrorOr<ProposeParagraphEditResult> result = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);

        Assert.Equal(ReportProposalErrors.TURN_CLOSED, result.FirstError.Code);
        Assert.Equal("TURN_CLOSED: this request has ended, so no proposal can join it. Stop and answer the analyst.", result.FirstError.Description);
    }

    [Fact]
    public async Task OneRequestsProposals_FormOneSet_AndALaterCallForTheSameParagraphReplacesItsItem()
    {
        Seeded seeded = await SeedAsync();

        ErrorOr<ProposeParagraphEditResult> first = await ProposeAsync(seeded.TurnId, seeded.RevenueId, "<p>First try.</p>");
        ErrorOr<ProposeParagraphEditResult> margin = await ProposeAsync(seeded.TurnId, seeded.MarginId, NEW_MARGIN);
        ErrorOr<ProposeParagraphEditResult> second = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);

        Assert.Equal(first.Value.SetId, margin.Value.SetId);
        Assert.Equal(first.Value.ItemId, second.Value.ItemId);
        Assert.Equal("OK: recorded. The draft now changes 2 paragraphs. A later call for this paragraph replaces this proposal.", second.Value.Message);
        ReportProposalSet set = await _context.ReportProposalSets.Include(static row => row.Items).SingleAsync(_ct);
        Assert.Equal(ReportProposalSetState.Open, set.State);
        Assert.Equal(NEW_REVENUE, set.Items.Single(item => item.TargetId == seeded.RevenueId).NewContent);
        Assert.Equal(REVENUE, set.Items.Single(item => item.TargetId == seeded.RevenueId).OldContent);
    }

    [Fact]
    public async Task TheSameCallTwice_WritesNothingTheSecondTime()
    {
        Seeded seeded = await SeedAsync();

        ErrorOr<ProposeParagraphEditResult> first = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        string version = (await _context.ReportProposalSets.AsNoTracking().SingleAsync(_ct)).Version;
        ErrorOr<ProposeParagraphEditResult> repeat = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);

        Assert.Equal(first.Value.ItemId, repeat.Value.ItemId);
        Assert.Equal(version, (await _context.ReportProposalSets.AsNoTracking().SingleAsync(_ct)).Version);
        _ = Assert.Single(await _context.ReportProposalItems.ToListAsync(_ct));
    }

    [Fact]
    public async Task AMessageThatJoinsAnOpenSet_AddsItsProposalsToThatSet()
    {
        Seeded seeded = await SeedAsync();
        string setId = (await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE)).Value.SetId;
        await SettleAsync(seeded.TurnId);
        string joining = await AddTurnAsync(2, joinsSetId: setId);

        ErrorOr<ProposeParagraphEditResult> joined = await ProposeAsync(joining, seeded.MarginId, NEW_MARGIN);

        Assert.Equal(setId, joined.Value.SetId);
        _ = Assert.Single(await _context.ReportProposalSets.ToListAsync(_ct));
        Assert.Equal(2, await _context.ReportProposalItems.CountAsync(_ct));
    }

    [Fact]
    public async Task AMessageWhoseDraftClosesWhileItRuns_StartsANewDraft_AndLeavesTheClosedOneAsItIs()
    {
        Seeded seeded = await SeedAsync();
        string setId = (await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE)).Value.SetId;
        await SettleAsync(seeded.TurnId);
        string joining = await AddTurnAsync(2, joinsSetId: setId);
        _ = await new DiscardReportProposalSetCommandHandler(_userData, PendingWorkbooks()).Handle(
            new DiscardReportProposalSetCommand(ORG_ID, ANALYST, EXECUTION_ID, setId), _ct);

        ErrorOr<ProposeParagraphEditResult> first = await ProposeAsync(joining, seeded.MarginId, NEW_MARGIN);
        ErrorOr<ProposeParagraphEditResult> second = await ProposeAsync(joining, seeded.RevenueId, NEW_REVENUE);
        Dictionary<string, ReportProposalSetDto> views = await new ReportProposalSetViews(_userData).ByTurnAsync(
            _conversationId, [seeded.TurnId, joining], new Dictionary<string, string> { [joining] = setId }, _ct);

        Assert.NotEqual(setId, first.Value.SetId);
        Assert.Equal(first.Value.SetId, second.Value.SetId);
        ReportProposalSet started = await SetAsync(joining);
        Assert.Equal(ReportProposalSetState.Open, started.State);
        Assert.Equal(2, started.Items.Count);
        ReportProposalSet closed = await SetAsync(seeded.TurnId);
        Assert.Equal(ReportProposalSetState.Discarded, closed.State);
        _ = Assert.Single(closed.Items);
        Assert.Equal(started.Id, views[joining].Id);
        Assert.Equal(setId, views[seeded.TurnId].Id);
    }

    [Fact]
    public async Task Accept_CreditsEachParagraphToTheMessageThatLastProposedIt()
    {
        Seeded seeded = await SeedAsync();
        string setId = (await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE)).Value.SetId;
        await SettleAsync(seeded.TurnId);
        string joining = await AddTurnAsync(2, joinsSetId: setId);
        _ = await ProposeAsync(joining, seeded.MarginId, NEW_MARGIN, sources: [new ProposedFigureSource("12.4%", ReportAgentTools.FROM_ANALYST)]);
        await SettleAsync(joining);

        ErrorOr<Success> result = await AcceptAsync(await SetAsync());

        Assert.False(result.IsError);
        List<ReportParagraphRevision> revisions = await _context.ReportParagraphRevisions.AsNoTracking().ToListAsync(_ct);
        ReportParagraphRevision revenue = revisions.Single(revision => revision.ReportParagraphId == seeded.RevenueId);
        ReportParagraphRevision margin = revisions.Single(revision => revision.ReportParagraphId == seeded.MarginId);
        Assert.Equal(seeded.TurnId, revenue.TurnId);
        Assert.Equal("Add the growth rate.", revenue.Request);
        Assert.Equal(joining, margin.TurnId);
        Assert.Equal("Update it too.", margin.Request);
        Assert.Contains(joining, margin.FigureSources, StringComparison.Ordinal);
        Assert.DoesNotContain(seeded.TurnId, margin.FigureSources, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AskingAgainForTheSameChange_ClearsTheBlockAnUnfinishedMessageLeft()
    {
        Seeded seeded = await SeedAsync();
        string setId = (await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE)).Value.SetId;
        await SettleAsync(seeded.TurnId);
        string stopped = await AddTurnAsync(2, joinsSetId: setId);
        _ = await ProposeAsync(stopped, seeded.MarginId, NEW_MARGIN);
        _ = await _context.AgentConversationTurns.Where(row => row.Id == stopped)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, AgentConversationTurnStatus.Cancelled), _ct);
        string again = await AddTurnAsync(3, joinsSetId: setId);

        ErrorOr<ProposeParagraphEditResult> repeated = await ProposeAsync(again, seeded.MarginId, NEW_MARGIN);
        await SettleAsync(again);
        Dictionary<string, ReportProposalSetDto> views = await new ReportProposalSetViews(_userData).ByTurnAsync(
            _conversationId, [seeded.TurnId], new Dictionary<string, string>(), _ct);
        ErrorOr<Success> accepted = await AcceptAsync(await SetAsync());

        Assert.True(repeated.Value.Repeated);
        Assert.False(views[seeded.TurnId].Incomplete);
        Assert.False(accepted.IsError);
        Assert.Equal(NEW_MARGIN, await ContentAsync(seeded.MarginId));
    }

    [Fact]
    public async Task Accept_WritesEveryItemWithARevision_AndTheSetIsAccepted()
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE, sources: [new ProposedFigureSource("8%", ReportAgentTools.FROM_ANALYST)]);
        _ = await ProposeAsync(seeded.TurnId, seeded.MarginId, NEW_MARGIN);
        await SettleAsync(seeded.TurnId);
        ReportProposalSet set = await SetAsync();

        ErrorOr<Success> result = await AcceptAsync(set);

        Assert.False(result.IsError);
        Assert.Equal(NEW_REVENUE, await ContentAsync(seeded.RevenueId));
        Assert.Equal(NEW_MARGIN, await ContentAsync(seeded.MarginId));
        List<ReportParagraphRevision> revisions = await _context.ReportParagraphRevisions.AsNoTracking().ToListAsync(_ct);
        Assert.Equal(2, revisions.Count);
        Assert.All(revisions, revision =>
        {
            Assert.Equal(ReportParagraphRevisionOrigin.Accept, revision.Origin);
            Assert.Equal(set.Id, revision.ProposalSetId);
            Assert.Equal(seeded.TurnId, revision.TurnId);
            Assert.Equal("Add the growth rate.", revision.Request);
            Assert.Equal(EXPLANATION, revision.Explanation);
            Assert.Equal(ReportParagraphWriter.SetSha256(set.Items), revision.SeenSha256);
        });
        Assert.Contains(seeded.TurnId, revisions.Single(revision => revision.ReportParagraphId == seeded.RevenueId).FigureSources, StringComparison.Ordinal);
        ReportProposalSet accepted = await SetAsync();
        Assert.Equal(ReportProposalSetState.Accepted, accepted.State);
        Assert.Equal(ANALYST, accepted.DecidedByUserId);
        Assert.Equal(set.Version, accepted.AcceptedVersion);
        Assert.NotEqual(set.Version, accepted.Version);
    }

    [Fact]
    public async Task AnArabicNameInARightToLeftSpan_SurvivesAProposalAndItsAccept_Unchanged()
    {
        Seeded seeded = await SeedAsync();
        string current = string.Format(CultureInfo.InvariantCulture, ARABIC_TABLE, "40%");
        string proposed = string.Format(CultureInfo.InvariantCulture, ARABIC_TABLE, "45%");
        await HandEditAsync(seeded.MarginId, current);

        ErrorOr<ProposeParagraphEditResult> unchanged = await ProposeAsync(seeded.TurnId, seeded.MarginId, current);
        ErrorOr<ProposeParagraphEditResult> recorded = await ProposeAsync(seeded.TurnId, seeded.MarginId, proposed);
        await SettleAsync(seeded.TurnId);
        ReportProposalSet set = await SetAsync();
        ErrorOr<Success> accepted = await AcceptAsync(set);

        Assert.Equal(ReportProposalErrors.NO_CHANGE, unchanged.FirstError.Code);
        Assert.False(recorded.IsError);
        ReportProposalItem item = Assert.Single(set.Items);
        Assert.Equal(current, item.OldContent);
        Assert.Equal(proposed, item.NewContent);
        Assert.False(accepted.IsError);
        Assert.Equal(proposed, await ContentAsync(seeded.MarginId));
    }

    [Fact]
    public async Task AcceptingTheSameVersionAgain_SucceedsAndWritesNothing()
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        await SettleAsync(seeded.TurnId);
        ReportProposalSet set = await SetAsync();

        ErrorOr<Success> first = await AcceptAsync(set);
        ErrorOr<Success> again = await AcceptAsync(set);

        Assert.False(first.IsError);
        Assert.False(again.IsError);
        _ = Assert.Single(await _context.ReportParagraphRevisions.ToListAsync(_ct));
    }

    [Fact]
    public async Task WhenOneItemsBaseMoved_AcceptWritesNone_AnswersChanged_AndMarksTheDraftStale()
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        _ = await ProposeAsync(seeded.TurnId, seeded.MarginId, NEW_MARGIN);
        await SettleAsync(seeded.TurnId);
        ReportProposalSet set = await SetAsync();
        _ = await _context.ReportParagraphs.Where(row => row.Id == seeded.MarginId).ExecuteUpdateAsync(update => update.SetProperty(row => row.Content, "Changed elsewhere."), _ct);

        ErrorOr<Success> result = await AcceptAsync(set);

        Assert.Equal(ErrorType.Conflict, result.FirstError.Type);
        Assert.Equal($"The paragraph \"{SECTION_TITLE} · Margin\" changed since this was proposed, so nothing was accepted. Ask Inia to propose the change again.", result.FirstError.Description);
        Assert.Equal(REVENUE, await ContentAsync(seeded.RevenueId));
        Assert.Empty(await _context.ReportParagraphRevisions.ToListAsync(_ct));
        ReportProposalSet stale = await SetAsync();
        Assert.Equal(ReportProposalSetState.Stale, stale.State);
        Assert.Equal(ReportProposalStaleReason.ParagraphChanged, stale.StaleReason);
        Assert.NotEqual(set.Version, stale.Version);
    }

    [Fact]
    public async Task AHandEditAfterTheTurn_MakesTheSetStale_AndAcceptAnswersChanged()
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        await SettleAsync(seeded.TurnId);
        ReportProposalSet set = await SetAsync();

        ErrorOr<Success> edit = await _writer.EditAsync(
            new ParagraphTarget(ORG_ID, EXECUTION_ID, seeded.RevenueId, ANALYST),
            new ParagraphEdit(null, null, null, "Revenue was flat.", Base(seeded.RevenueId)),
            _ct);
        _context.ChangeTracker.Clear();
        ErrorOr<Success> result = await AcceptAsync(set);

        Assert.False(edit.IsError);
        ReportProposalSet stale = await SetAsync();
        Assert.Equal(ReportProposalSetState.Stale, stale.State);
        Assert.Equal(ReportProposalStaleReason.HandEdit, stale.StaleReason);
        Assert.NotEqual(set.Version, stale.Version);
        Assert.Equal(ErrorType.Conflict, result.FirstError.Type);
        Assert.Equal("Revenue was flat.", await ContentAsync(seeded.RevenueId));
    }

    [Fact]
    public async Task AHeadingEdit_LeavesTheSetOpen_AndAHandDelete_MakesItStale()
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        await SettleAsync(seeded.TurnId);

        _ = await _writer.EditAsync(
            new ParagraphTarget(ORG_ID, EXECUTION_ID, seeded.RevenueId, ANALYST),
            new ParagraphEdit(null, "Turnover", null, null, null),
            _ct);
        ReportProposalSetState afterHeading = (await SetAsync()).State;
        _context.ChangeTracker.Clear();
        _ = await _writer.DeleteAsync(new ParagraphTarget(ORG_ID, EXECUTION_ID, seeded.RevenueId, ANALYST), null, _ct);

        Assert.Equal(ReportProposalSetState.Open, afterHeading);
        Assert.Equal(ReportProposalSetState.Stale, (await SetAsync()).State);
    }

    [Fact]
    public async Task AcceptingOneSet_MakesAnotherOpenSetOnTheSameParagraphStale()
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        await SettleAsync(seeded.TurnId);
        string second = await AddTurnAsync(2);
        _ = await ProposeAsync(second, seeded.RevenueId, "<p>Revenue was $412m.</p>");
        await SettleAsync(second);

        ErrorOr<Success> result = await AcceptAsync(await SetAsync(seeded.TurnId));

        Assert.False(result.IsError);
        ReportProposalSet other = await SetAsync(second);
        Assert.Equal(ReportProposalSetState.Stale, other.State);
        Assert.Equal(ReportProposalStaleReason.OtherSet, other.StaleReason);
    }

    [Fact]
    public async Task AcceptWhileTheTurnRuns_IsRefused_AndAHeadlineWarningNeedsConfirmation()
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);

        ErrorOr<Success> running = await AcceptAsync(await SetAsync());
        await SettleAsync(seeded.TurnId);
        _ = await _context.ReportProposalSets.ExecuteUpdateAsync(update => update.SetProperty(row => row.HeadlineWarning, "The rating moves from BB to B."), _ct);
        ErrorOr<Success> unconfirmed = await AcceptAsync(await SetAsync());
        ErrorOr<Success> confirmed = await AcceptAsync(await SetAsync(), confirmed: true);

        Assert.Equal(ReportProposalErrors.SET_IN_PROGRESS_CODE, running.FirstError.Code);
        Assert.Equal(ReportProposalErrors.SET_NEEDS_CONFIRMATION_CODE, unconfirmed.FirstError.Code);
        Assert.False(confirmed.IsError);
    }

    [Fact]
    public async Task Discard_ClosesTheSet_WritesNothing_AndTheSetCannotThenBeAccepted()
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        await SettleAsync(seeded.TurnId);
        ReportProposalSet set = await SetAsync();
        var handler = new DiscardReportProposalSetCommandHandler(_userData, PendingWorkbooks());

        ErrorOr<Success> discarded = await handler.Handle(new DiscardReportProposalSetCommand(ORG_ID, ANALYST, EXECUTION_ID, set.Id), _ct);
        ErrorOr<Success> again = await handler.Handle(new DiscardReportProposalSetCommand(ORG_ID, ANALYST, EXECUTION_ID, set.Id), _ct);
        ErrorOr<Success> accepted = await AcceptAsync(set);

        Assert.False(discarded.IsError);
        Assert.False(again.IsError);
        Assert.Equal(ReportProposalErrors.SET_DISCARDED_CODE, accepted.FirstError.Code);
        Assert.Equal(REVENUE, await ContentAsync(seeded.RevenueId));
        Assert.Empty(await _context.ReportParagraphRevisions.ToListAsync(_ct));
        ReportProposalSet closed = await SetAsync();
        Assert.Equal(ReportProposalSetState.Discarded, closed.State);
        Assert.NotEqual(set.Version, closed.Version);
    }

    [Theory]
    [InlineData("<p><fact id='c0'>$412m</fact> in 2025.</p>")]
    [InlineData("<p><fact id=c0>$412m</fact> in 2025.</p>")]
    [InlineData("<p><fact id=\"c0\" >$412m</fact> in 2025.</p>")]
    [InlineData("<p><FACT id=\"c0\">$412m</FACT> in 2025.</p>")]
    public async Task AFactMarkerNotWrittenExactly_IsRefused(string newText)
    {
        Seeded seeded = await SeedAsync();

        ErrorOr<ProposeParagraphEditResult> result = await ProposeAsync(seeded.TurnId, seeded.RevenueId, newText);

        Assert.Equal(
            "MARKER_NOT_EXACT: newText has a fact marker not written exactly as <fact id=\"...\">. Write each marker in lower case, with the id in double quotes and nothing else in the tag, and call again.",
            result.FirstError.Description);
    }

    [Fact]
    public async Task AnAddressTheParagraphAlreadyHolds_StaysThroughAnEditAndItsAccept_AndAnotherOneIsRefused()
    {
        Seeded seeded = await SeedAsync();
        await SetContentAsync(seeded.RevenueId, "Revenue rose to $412m in 2025. Ask ir@host.example.");
        const string KEPT = "Revenue rose to $412m in 2025, up 8%. Ask ir@host.example.";

        ErrorOr<ProposeParagraphEditResult> other = await ProposeAsync(seeded.TurnId, seeded.RevenueId, "Revenue rose to $412m in 2025. Ask ir@other.example.");
        ErrorOr<ProposeParagraphEditResult> kept = await ProposeAsync(seeded.TurnId, seeded.RevenueId, KEPT);
        await SettleAsync(seeded.TurnId);
        ErrorOr<Success> accepted = await AcceptAsync(await SetAsync());

        Assert.Equal(ReportHtml.LINK_NOT_ALLOWED, other.FirstError.Code);
        Assert.False(kept.IsError);
        Assert.False(accepted.IsError);
        Assert.Equal(KEPT, await ContentAsync(seeded.RevenueId));
    }

    [Theory]
    [InlineData("See [the filing](https://host.example/a).")]
    [InlineData("See https://host.example/a now.")]
    public async Task AWebLinkTheParagraphAlreadyHolds_IsStillRefusedInTheNewText(string link)
    {
        Seeded seeded = await SeedAsync();
        await SetContentAsync(seeded.RevenueId, "Revenue rose. " + link);

        ErrorOr<ProposeParagraphEditResult> result = await ProposeAsync(seeded.TurnId, seeded.RevenueId, "Revenue rose 8%. " + link);

        Assert.Equal(ReportHtml.LINK_NOT_ALLOWED, result.FirstError.Code);
    }

    [Theory]
    [InlineData("Revenue rose, see http</strong>s://host.example/a.")]
    [InlineData("Revenue rose, ask ir</strong>@host.example.")]
    [InlineData("Revenue rose to <fact id=\"c0\">$412m</fact>, see http<fact id=\"c0\">s://host.example/a</fact>.")]
    public async Task ALinkThatTheWriteOrAnExportWouldJoin_IsRefusedAtTheProposalAndAtAccept(string newText)
    {
        Seeded seeded = await SeedAsync();

        ErrorOr<ProposeParagraphEditResult> proposed = await ProposeAsync(seeded.TurnId, seeded.RevenueId, newText);
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        await SettleAsync(seeded.TurnId);
        _ = await _context.ReportProposalItems.ExecuteUpdateAsync(update => update.SetProperty(row => row.NewContent, newText), _ct);
        ErrorOr<Success> accepted = await AcceptAsync(await SetAsync());

        Assert.True(proposed.IsError);
        Assert.True(accepted.IsError);
        Assert.Equal(REVENUE, await ContentAsync(seeded.RevenueId));
    }

    [Fact]
    public async Task ADraftRecordedWithALink_IsNotAccepted_SaysWhy_AndStaysOpenForANewProposal()
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        await SettleAsync(seeded.TurnId);
        _ = await _context.ReportProposalItems.ExecuteUpdateAsync(
            update => update.SetProperty(row => row.NewContent, "Revenue rose, see [the accounts][1].\n\n[1]: //host.example/a"), _ct);

        ErrorOr<Success> result = await AcceptAsync(await SetAsync());

        Assert.Equal(ReportProposalErrors.SET_CHANGED_CODE, result.FirstError.Code);
        Assert.Contains("holds a link or other markup", result.FirstError.Description, StringComparison.Ordinal);
        Assert.Equal(ReportProposalSetState.Open, (await SetAsync()).State);
        Assert.Equal(REVENUE, await ContentAsync(seeded.RevenueId));
    }

    [Fact]
    public async Task ADraftRecordedWithTooManyMarks_IsNotAccepted_AndSaysThatIsWhy()
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        await SettleAsync(seeded.TurnId);
        string marks = string.Concat(Enumerable.Repeat("[1] ", 3_001));
        _ = await _context.ReportProposalItems.ExecuteUpdateAsync(update => update.SetProperty(row => row.NewContent, marks), _ct);

        ErrorOr<Success> result = await AcceptAsync(await SetAsync());

        Assert.Equal(ReportProposalErrors.SET_CHANGED_CODE, result.FirstError.Code);
        Assert.Contains("cannot be checked, because it has more than 3,000 asterisks, underscores, tildes and opening square brackets, so nothing was accepted.", result.FirstError.Description, StringComparison.Ordinal);
        Assert.DoesNotContain("link", result.FirstError.Description, StringComparison.Ordinal);
        Assert.Equal(REVENUE, await ContentAsync(seeded.RevenueId));
    }

    [Fact]
    public async Task AProposalToASetNoLongerOpen_IsRefusedAsSetClosed()
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        _ = await _context.ReportProposalSets.ExecuteUpdateAsync(update => update.SetProperty(row => row.State, ReportProposalSetState.Discarded), _ct);

        ErrorOr<ProposeParagraphEditResult> result = await ProposeAsync(seeded.TurnId, seeded.MarginId, NEW_MARGIN);

        Assert.Equal(
            "SET_CLOSED: the draft this request adds to is no longer open: the analyst accepted, discarded or changed it. Tell the analyst, and propose nothing more in this request.",
            result.FirstError.Description);
    }

    [Theory]
    [InlineData(AgentConversationTurnStatus.Failed)]
    [InlineData(AgentConversationTurnStatus.Cancelled)]
    public async Task ASetWhoseRequestDidNotComplete_IsNotAccepted_AndStaysOpen(AgentConversationTurnStatus status)
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        _ = await _context.AgentConversationTurns.ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, status), _ct);

        ErrorOr<Success> result = await AcceptAsync(await SetAsync());

        Assert.Equal("Inia stopped before it finished these changes, so they cannot be accepted. Discard them, or ask Inia again.", result.FirstError.Description);
        Assert.Equal(ReportProposalSetState.Open, (await SetAsync()).State);
        Assert.Equal(REVENUE, await ContentAsync(seeded.RevenueId));
    }

    [Fact]
    public async Task ALaterMessagesProposalForADraftParagraph_ReplacesItsText_AndKeepsItsFirstBase_SoAMovedParagraphStillBlocksAccept()
    {
        Seeded seeded = await SeedAsync();
        string itemId = (await ProposeAsync(seeded.TurnId, seeded.RevenueId, "<p>First try.</p>")).Value.ItemId;
        await SettleAsync(seeded.TurnId);
        string firstBase = Base(seeded.RevenueId);
        _ = await _context.ReportParagraphs.Where(row => row.Id == seeded.RevenueId).ExecuteUpdateAsync(update => update.SetProperty(row => row.Content, "Changed elsewhere."), _ct);
        string joining = await AddTurnAsync(2, joinsSetId: (await SetAsync()).Id);

        ErrorOr<ProposeParagraphEditResult> later = await ProposeAsync(joining, seeded.RevenueId, NEW_REVENUE);
        await SettleAsync(joining);

        Assert.Equal(itemId, later.Value.ItemId);
        ReportProposalItem item = Assert.Single((await SetAsync()).Items);
        Assert.Equal(firstBase, item.BaseSha256);
        Assert.Equal(REVENUE, item.OldContent);
        Assert.Equal(joining, item.TurnId);
        Assert.Equal(ErrorType.Conflict, (await AcceptAsync(await SetAsync())).FirstError.Type);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AJoiningMessageThatDidNotComplete_BlocksTheDraft_OnlyWhenItWroteOneOfItsChanges(bool wroteAChange)
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        await SettleAsync(seeded.TurnId);
        string joining = await AddTurnAsync(2, joinsSetId: (await SetAsync()).Id);
        if (wroteAChange)
        {
            _ = await ProposeAsync(joining, seeded.MarginId, NEW_MARGIN);
        }

        _ = await _context.AgentConversationTurns.Where(row => row.Id == joining)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, AgentConversationTurnStatus.Cancelled), _ct);
        Dictionary<string, ReportProposalSetDto> views = await new ReportProposalSetViews(_userData).ByTurnAsync(
            _conversationId, [seeded.TurnId], new Dictionary<string, string>(), _ct);
        ErrorOr<Success> accepted = await AcceptAsync(await SetAsync());

        Assert.Equal(wroteAChange, views[seeded.TurnId].Incomplete);
        Assert.Equal(wroteAChange, accepted.IsError);
        Assert.Equal(wroteAChange ? REVENUE : NEW_REVENUE, await ContentAsync(seeded.RevenueId));
    }

    [Fact]
    public async Task ProposingTheReportsOwnText_TakesTheParagraphOutOfTheDraft_AndLeavesTheRestAcceptable()
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        _ = await ProposeAsync(seeded.TurnId, seeded.MarginId, NEW_MARGIN);
        await SettleAsync(seeded.TurnId);
        ReportProposalSet before = await SetAsync();
        string next = await AddTurnAsync(2, joinsSetId: before.Id);

        ErrorOr<ProposeParagraphEditResult> takenOut = await ProposeAsync(next, seeded.RevenueId, REVENUE);
        ErrorOr<ProposeParagraphEditResult> repeated = await ProposeAsync(next, seeded.RevenueId, REVENUE);
        ErrorOr<Success> whileItRuns = await AcceptAsync(await SetAsync());
        await SettleAsync(next);

        Assert.Equal("OK: taken out. The draft no longer changes this paragraph, and now changes 1 paragraph.", takenOut.Value.Message);
        Assert.False(takenOut.Value.Repeated);
        Assert.True(repeated.Value.Repeated);
        Assert.True(whileItRuns.IsError);
        ReportProposalSet after = await SetAsync();
        Assert.NotEqual(before.Version, after.Version);
        Assert.Equal(seeded.MarginId, Assert.Single((await ViewsAsync(seeded.TurnId))[seeded.TurnId].Items).ParagraphId);
        Assert.False((await AcceptAsync(after)).IsError);
        Assert.Equal(REVENUE, await ContentAsync(seeded.RevenueId));
        Assert.Equal(NEW_MARGIN, await ContentAsync(seeded.MarginId));
    }

    [Fact]
    public async Task AMessageThatTookAParagraphOut_AndEndsUnfinished_PutsItsChangeBack()
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        _ = await ProposeAsync(seeded.TurnId, seeded.MarginId, NEW_MARGIN);
        await SettleAsync(seeded.TurnId);
        string stopped = await AddTurnAsync(2, joinsSetId: (await SetAsync()).Id);
        Assert.False((await ProposeAsync(stopped, seeded.RevenueId, REVENUE)).IsError);
        _ = await _context.AgentConversationTurns.Where(row => row.Id == stopped)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, AgentConversationTurnStatus.Cancelled), _ct);

        ErrorOr<Success> beforeItIsPutBack = await AcceptAsync(await SetAsync());
        _context.ChangeTracker.Clear();
        await new ReportDraftRestore(_userData, PendingWorkbooks(), NullLogger<ReportDraftRestore>.Instance).RestoreAsync(stopped, _ct);
        ErrorOr<Success> accepted = await AcceptAsync(await SetAsync());

        Assert.True(beforeItIsPutBack.IsError);
        Assert.False(accepted.IsError);
        Assert.Equal(NEW_REVENUE, await ContentAsync(seeded.RevenueId));
        Assert.Equal(NEW_MARGIN, await ContentAsync(seeded.MarginId));
    }

    [Fact]
    public async Task TheNextMessage_PutsBackAParagraph_WhoseUndoWasLostWithItsHost()
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        await SettleAsync(seeded.TurnId);
        string stopped = await AddTurnAsync(2, joinsSetId: (await SetAsync()).Id);
        Assert.False((await ProposeAsync(stopped, seeded.RevenueId, REVENUE)).IsError);
        _ = await _context.AgentConversationTurns.Where(row => row.Id == stopped)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, AgentConversationTurnStatus.Failed), _ct);
        _context.ChangeTracker.Clear();

        await new ReportDraftRestore(_userData, PendingWorkbooks(), NullLogger<ReportDraftRestore>.Instance).RestoreUnfinishedAsync(_conversationId, _ct);

        ReportProposalItem item = Assert.Single((await SetAsync()).Items);
        Assert.Equal((ReportProposalItemKind.Paragraph, NEW_REVENUE, seeded.TurnId), (item.Kind, item.NewContent, item.TurnId));
        Assert.False((await AcceptAsync(await SetAsync())).IsError);
    }

    /// <summary>
    /// The host dies after round 2 changed the draft, and recovery completes the message with round
    /// 1's saved answer. Nothing of the runner runs, so only what is stored with the draft blocks it.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMessageCompletedWithoutItsLaterRoundsCheck_CannotHaveItsDraftAccepted_UntilTheNextMessagePutsItBack(bool discardedInBetween)
    {
        (Seeded seeded, string turnId, _) = await SecondRoundAsync();
        if (discardedInBetween)
        {
            Assert.False((await new DiscardReportProposalSetCommandHandler(_userData, PendingWorkbooks()).Handle(
                new DiscardReportProposalSetCommand(ORG_ID, ANALYST, EXECUTION_ID, (await SetAsync()).Id), _ct)).IsError);
        }

        Assert.False((await ProposeAsync(turnId, seeded.RevenueId, "<p>Revenue rose, and the margin was 9%.</p>")).IsError);
        await SettleAsync(turnId);
        ReportProposalSet lost = await _context.ReportProposalSets.AsNoTracking().Include(static row => row.Items).SingleAsync(static row => row.State == ReportProposalSetState.Open, _ct);

        Assert.Equal(ReportProposalErrors.SetIncomplete, (await AcceptAsync(lost)).FirstError);
        Assert.True((await new ReportProposalSetViews(_userData).ByTurnAsync(_conversationId, [lost.TurnId], new Dictionary<string, string>(), _ct))[lost.TurnId].Incomplete);
        Assert.Contains("cannot accept your draft", await new ReportSinceLastAnswer(_userData).NoteAsync(ORG_ID, EXECUTION_ID, _conversationId, 3, _ct), StringComparison.Ordinal);

        _context.ChangeTracker.Clear();
        await new ReportDraftRestore(_userData, PendingWorkbooks(), NullLogger<ReportDraftRestore>.Instance).RestoreUnfinishedAsync(_conversationId, _ct);

        Assert.DoesNotContain(await _context.ReportProposalItems.AsNoTracking().ToListAsync(_ct), static item => item.Kind == ReportProposalItemKind.CheckedDraft);
        if (discardedInBetween)
        {
            Assert.False(await _context.ReportProposalSets.AnyAsync(static row => row.State == ReportProposalSetState.Open, _ct));
            return;
        }

        ReportProposalSet back = await SetAsync();
        ReportProposalItem item = Assert.Single(back.Items);
        Assert.Equal((seeded.MarginId, NEW_MARGIN), (item.TargetId, item.NewContent));
        Assert.False((await AcceptAsync(back)).IsError);
    }

    [Fact]
    public async Task AMessageCompletedInALaterRoundThatChangedNothing_LeavesTheDraftAcceptable_AndLaterChangesInIt()
    {
        (Seeded seeded, string turnId, _) = await SecondRoundAsync();
        await SettleAsync(turnId);
        var restore = new ReportDraftRestore(_userData, PendingWorkbooks(), NullLogger<ReportDraftRestore>.Instance);
        ReportProposalSet asChecked = await SetAsync();

        await restore.RestoreUnfinishedAsync(_conversationId, _ct);
        Assert.Equal(asChecked.Version, (await SetAsync()).Version);
        string next = await AddTurnAsync(3, joinsSetId: asChecked.Id);
        Assert.False((await ProposeAsync(next, seeded.RevenueId, NEW_REVENUE)).IsError);
        await SettleAsync(next);
        _context.ChangeTracker.Clear();
        await restore.RestoreUnfinishedAsync(_conversationId, _ct);

        ReportProposalSet after = await SetAsync();
        Assert.Equal(2, after.Items.Count);
        Assert.False((await AcceptAsync(after)).IsError);
    }

    [Fact]
    public async Task ALaterRoundThatWasChecked_LeavesNothingThatBlocksTheDraft()
    {
        (Seeded seeded, string turnId, ReportFigureGate gate) = await SecondRoundAsync();
        Assert.False((await ProposeAsync(turnId, seeded.RevenueId, "<p>Revenue rose, and the margin was 9%.</p>")).IsError);
        _context.ChangeTracker.Clear();

        AgentConversationRoundReview review = await gate.ReviewAsync(await TurnAsync(turnId), ORG_ID, EXECUTION_ID, new AgentConversationRound(2, IsLastRound: true, "Done.", []), _ct);
        await SettleAsync(turnId);

        Assert.Null(review.ContinueWith);
        ReportProposalSet set = await SetAsync();
        Assert.DoesNotContain(set.Items, static item => item.Kind == ReportProposalItemKind.CheckedDraft);
        Assert.False((await AcceptAsync(set)).IsError);
    }

    /// <summary>
    /// Round 2 is declared lost while its run is still alive: the draft goes back, then a late call
    /// of that run lands before the turn settles.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ALateProposalOfALostRound_IsNeverAccepted_AndGoesAtTheNextMessage(bool roundTwoChangedTheDraft)
    {
        (Seeded seeded, string turnId, _) = await SecondRoundAsync();
        if (roundTwoChangedTheDraft)
        {
            Assert.False((await ProposeAsync(turnId, seeded.RevenueId, "<p>Revenue rose, and the margin was 9%.</p>")).IsError);
        }

        ReportDraftRestore restore = DraftRestore();
        await restore.ReturnToCheckedAsync(turnId, _ct);
        Assert.False((await ProposeAsync(turnId, seeded.RevenueId, "<p>Revenue rose, and the margin was 8%.</p>")).IsError);
        await SettleAsync(turnId);

        Assert.Equal(ReportProposalErrors.SetIncomplete, (await AcceptAsync(await SetAsync())).FirstError);

        _context.ChangeTracker.Clear();
        await restore.RestoreUnfinishedAsync(_conversationId, _ct);
        ReportProposalSet back = await SetAsync();
        Assert.Equal((seeded.MarginId, NEW_MARGIN), (Assert.Single(back.Items).TargetId, back.Items.First().NewContent));
        Assert.False((await AcceptAsync(back)).IsError);
    }

    [Fact]
    public async Task ALostRoundThatWasPutBack_LeavesTheDraftAcceptable_BeforeTheNextMessage()
    {
        (Seeded seeded, string turnId, _) = await SecondRoundAsync();
        Assert.False((await ProposeAsync(turnId, seeded.RevenueId, "<p>Revenue rose, and the margin was 9%.</p>")).IsError);

        await DraftRestore().ReturnToCheckedAsync(turnId, _ct);
        await SettleAsync(turnId);

        Assert.False((await AcceptAsync(await SetAsync())).IsError);
    }

    /// <summary>
    /// The checked state names a workbook file that a later check deleted, so it cannot be put back.
    /// Whatever then blocks the draft is a change that Inia is told about.
    /// </summary>
    [Fact]
    public async Task ACheckedStateWhoseFileIsGone_PutsTakenOutParagraphsBack_AndNamesWhatStillBlocksTheDraft()
    {
        (Seeded seeded, string turnId) = await SecondRoundWhoseFileIsGoneAsync();
        Assert.False((await ProposeAsync(turnId, seeded.MarginId, MARGIN)).IsError);
        Assert.False((await ProposeAsync(turnId, seeded.RevenueId, "<p>Revenue rose, and the margin was 9%.</p>")).IsError);
        await SettleAsync(turnId);
        _context.ChangeTracker.Clear();

        await DraftRestore().RestoreUnfinishedAsync(_conversationId, _ct);

        ReportProposalSet set = await SetAsync();
        Assert.DoesNotContain(set.Items, static item => item.Kind == ReportProposalItemKind.RemovedParagraph);
        Assert.Equal(NEW_MARGIN, set.Items.Single(item => item.TargetId == seeded.MarginId).NewContent);
        Assert.Equal(ReportProposalErrors.SetIncomplete, (await AcceptAsync(set)).FirstError);
        Assert.Contains("did not finish", await new ReportSinceLastAnswer(_userData).NoteAsync(ORG_ID, EXECUTION_ID, _conversationId, 3, _ct), StringComparison.Ordinal);
        string next = await AddTurnAsync(3, joinsSetId: set.Id);
        Assert.False((await ProposeAsync(next, seeded.RevenueId, "<p>Revenue rose, and the margin was 9%.</p>")).IsError);
        await SettleAsync(next);
        Assert.False((await AcceptAsync(await SetAsync())).IsError);
    }

    /// <summary>The message after the crash ran on a release that knows nothing of the stored state, so it did not put the draft back first.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStoredStateOlderThanALaterMessagesChange_NeverUndoesThatChange(bool theLostRoundChangedTheDraft)
    {
        (Seeded seeded, string turnId, _) = await SecondRoundAsync();
        if (theLostRoundChangedTheDraft)
        {
            Assert.False((await ProposeAsync(turnId, seeded.RevenueId, "<p>Revenue rose, and the margin was 9%.</p>")).IsError);
        }

        await SettleAsync(turnId);
        string later = await AddTurnAsync(3, joinsSetId: (await SetAsync()).Id);
        string changed = theLostRoundChangedTheDraft ? seeded.MarginId : seeded.RevenueId;
        const string LATER_TEXT = "<p>The later message wrote this.</p>";
        Assert.False((await ProposeAsync(later, changed, LATER_TEXT)).IsError);
        await SettleAsync(later);
        _context.ChangeTracker.Clear();

        await DraftRestore().RestoreUnfinishedAsync(_conversationId, _ct);

        ReportProposalSet set = await SetAsync();
        Assert.Equal((LATER_TEXT, later), set.Items.Where(item => item.TargetId == changed).Select(static item => (item.NewContent, item.TurnId)).Single());
        Assert.Equal(2, set.Changes.Count());
        ErrorOr<Success> accepted = await AcceptAsync(set);
        Assert.Equal(theLostRoundChangedTheDraft ? ReportProposalErrors.SetIncomplete : (Error?)null, accepted.IsError ? accepted.FirstError : null);
    }

    /// <summary>The older release proposed the paragraph again and left the marker of the message that took it out.</summary>
    [Fact]
    public async Task AMarkerWhoseParagraphIsInTheDraftAgain_IsDropped()
    {
        (Seeded seeded, string turnId, _) = await SecondRoundAsync();
        Assert.False((await ProposeAsync(turnId, seeded.MarginId, MARGIN)).IsError);
        await SettleAsync(turnId);
        ReportProposalSet set = await SetAsync();
        ReportProposalItem marker = set.Items.Single(static item => item.Kind == ReportProposalItemKind.RemovedParagraph);
        string later = await AddTurnAsync(3, joinsSetId: set.Id);
        _ = _context.ReportProposalItems.Add(new ReportProposalItem
        {
            SetId = set.Id,
            TargetId = seeded.MarginId,
            BaseSha256 = marker.BaseSha256,
            OldContent = marker.OldContent,
            NewContent = "<p>Margin held at 12.6%.</p>",
            Explanation = EXPLANATION,
            ArgumentsSha256 = marker.ArgumentsSha256,
            TurnId = later,
        });
        _ = await _context.SaveChangesAsync(_ct);
        await SettleAsync(later);
        _context.ChangeTracker.Clear();

        await DraftRestore().RestoreUnfinishedAsync(_conversationId, _ct);

        ReportProposalSet after = await SetAsync();
        Assert.Equal("<p>Margin held at 12.6%.</p>", Assert.Single(after.Items).NewContent);
        Assert.False((await AcceptAsync(after)).IsError);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task AStopWhileACheckSaves_LeavesTheRepeatedCheckAbleToFinish(int round)
    {
        (_, string turnId, ReportFigureGate gate) = await SecondRoundAsync(reviewed: round == 2);
        using var stop = new CancellationTokenSource();
        void Stop(object? sender, SavingChangesEventArgs args)
        {
            stop.Cancel();
        }

        var answered = new AgentConversationRound(round, IsLastRound: false, "KEEP F1\nDone.", []);
        _context.SavingChanges += Stop;
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await gate.ReviewAsync(await TurnAsync(turnId), ORG_ID, EXECUTION_ID, answered, stop.Token));
        _context.SavingChanges -= Stop;

        AgentConversationRoundReview review = await gate.ReviewAsync(await TurnAsync(turnId), ORG_ID, EXECUTION_ID, answered with { IsLastRound = true }, _ct);
        _ = await _userData.CompleteAsync(_ct);

        Assert.Null(review.ContinueWith);
        Assert.DoesNotContain(await _context.ReportProposalItems.AsNoTracking().ToListAsync(_ct), static item => item.Kind == ReportProposalItemKind.CheckedDraft);
        await SettleAsync(turnId);
        Assert.False((await AcceptAsync(await SetAsync())).IsError);
    }

    /// <summary>
    /// Two hosts died in a row. The second message's checked state cannot be put back, so what it left
    /// unchecked blocks the draft; the third message took that over and ended without its undo. Its
    /// undo brings the second message's change back, which must still find what blocks it.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUncheckedChangeThatALaterMessagesUndoBringsBack_StillBlocksTheDraft(bool theLaterMessageAnswered)
    {
        const string UNCHECKED = "<p>Revenue rose, and the margin was 9%.</p>";
        (Seeded seeded, string turnId) = await SecondRoundWhoseFileIsGoneAsync();
        Assert.False((await ProposeAsync(turnId, seeded.RevenueId, UNCHECKED)).IsError);
        await SettleAsync(turnId);
        _context.ChangeTracker.Clear();
        await DraftRestore().RestoreUnfinishedAsync(_conversationId, _ct);
        ReportProposalSet set = await SetAsync();
        string later = await AddTurnAsync(3, joinsSetId: set.Id);
        if (theLaterMessageAnswered)
        {
            _ = _context.ReportProposalItems.Add(ReportCheckedDraft.Of(set).ItemOf(set.Id, later));
            _ = await _context.SaveChangesAsync(_ct);
            Assert.False((await ProposeAsync(later, seeded.RevenueId, "<p>Revenue rose, and the margin was 8%.</p>")).IsError);
        }
        else
        {
            Assert.False((await ProposeAsync(later, seeded.RevenueId, "Revenue rose, and the margin was 12%.")).IsError);
        }

        await SettleAsync(later, theLaterMessageAnswered ? AgentConversationTurnStatus.Completed : AgentConversationTurnStatus.Failed);
        _context.ChangeTracker.Clear();

        await DraftRestore().RestoreUnfinishedAsync(_conversationId, _ct);

        set = await SetAsync();
        Assert.Equal((UNCHECKED, turnId), set.Items.Where(item => item.Kind == ReportProposalItemKind.Paragraph && item.TargetId == seeded.RevenueId).Select(static item => (item.NewContent, item.TurnId)).Single());
        Assert.Equal(ReportProposalErrors.SetIncomplete, (await AcceptAsync(set)).FirstError);
    }

    /// <summary>The call read its message as running, and saves once the message has settled or was stopped, when nothing looks at the draft again.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ACallThatSavesAfterItsMessageEnded_IsRefused_AndLeavesTheDraftAcceptable(bool stopped, bool takesOut)
    {
        (Seeded seeded, string turnId, _) = await SecondRoundAsync();
        await DraftRestore().ReturnToCheckedAsync(turnId, _ct);
        ReportProposalSet before = await SetAsync();
        _endTheTurn.Armed = (turnId, stopped);

        ErrorOr<ProposeParagraphEditResult> late = await ProposeAsync(turnId, seeded.MarginId, takesOut ? MARGIN : "<p>Margin held at 9%.</p>");

        Assert.Null(_endTheTurn.Armed);
        Assert.True(late.IsError);
        Assert.Equal(ReportProposalErrors.TurnClosed, late.FirstError);
        await SettleAsync(turnId);
        _context.ChangeTracker.Clear();
        await DraftRestore().RestoreUnfinishedAsync(_conversationId, _ct);
        ReportProposalSet after = await SetAsync();
        Assert.Equal(before.Version, after.Version);
        Assert.Equal(NEW_MARGIN, Assert.Single(after.Items).NewContent);
        Assert.False((await AcceptAsync(after)).IsError);
    }

    [Fact]
    public async Task AFirstCallThatSavesAfterItsMessageEnded_OpensNoDraft()
    {
        Seeded seeded = await SeedAsync();
        _endTheTurn.Armed = (seeded.TurnId, false);

        ErrorOr<ProposeParagraphEditResult> late = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        _ = await _userData.CompleteAsync(_ct);

        Assert.True(late.IsError);
        Assert.Equal(ReportProposalErrors.TurnClosed, late.FirstError);
        Assert.Empty(await _context.ReportProposalSets.AsNoTracking().ToListAsync(_ct));
    }

    private ReportDraftRestore DraftRestore()
    {
        return new ReportDraftRestore(_userData, PendingWorkbooks(), NullLogger<ReportDraftRestore>.Instance);
    }

    /// <summary>A message that joined a draft changed the margin; its check found the old figure in the revenue paragraph and asked for round 2.</summary>
    private async Task<(Seeded Seeded, string TurnId, ReportFigureGate Gate)> SecondRoundAsync(bool reviewed = true)
    {
        Seeded seeded = await SeedAsync();
        _ = await _context.ReportParagraphs.Where(row => row.Id == seeded.RevenueId)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.Content, "Revenue rose, and the margin was 12%."), _ct);
        _ = await ProposeAsync(seeded.TurnId, seeded.MarginId, "<p>Margin held at 12.1%.</p>");
        await SettleAsync(seeded.TurnId);
        string turnId = await AddTurnAsync(2, joinsSetId: (await SetAsync()).Id);
        Assert.False((await ProposeAsync(turnId, seeded.MarginId, NEW_MARGIN)).IsError);
        var workbooks = new ReportWorkbookGate(_userData, _documents, PendingWorkbooks(), Substitute.For<IAgentWorkbookRecalculator>(), NullLogger<ReportWorkbookGate>.Instance);
        var gate = new ReportFigureGate(_userData, workbooks, workbookEditsOffered: false, NullLogger<ReportFigureGate>.Instance);
        _context.ChangeTracker.Clear();
        if (!reviewed)
        {
            return (seeded, turnId, gate);
        }

        AgentConversationRoundReview review = await gate.ReviewAsync(await TurnAsync(turnId), ORG_ID, EXECUTION_ID, new AgentConversationRound(1, IsLastRound: false, "Done.", []), _ct);
        Assert.NotNull(review.ContinueWith);
        return (seeded, turnId, gate);
    }

    /// <summary>The second round, with a checked state that also names a workbook file no longer stored, so it cannot be put back.</summary>
    private async Task<(Seeded Seeded, string TurnId)> SecondRoundWhoseFileIsGoneAsync()
    {
        (Seeded seeded, string turnId, _) = await SecondRoundAsync();
        ReportProposalItem stored = await _context.ReportProposalItems.AsNoTracking().SingleAsync(static row => row.Kind == ReportProposalItemKind.CheckedDraft, _ct);
        ReportCheckedDraft reviewed = ReportCheckedDraft.FromJson(stored.NewContent)!;
        string sha256 = new('0', 64);
        string workbook = new ReportWorkbookProposal("Spread.xlsx", "spread.xlsx", ["Inputs!B2"], [])
        {
            Check = new ReportWorkbookCheck(1, true, [], true) { File = new ReportPendingWorkbook("gone", sha256, 16, "application/xlsx") },
        }.ToJson();
        string withFile = (reviewed with { Items = [.. reviewed.Items, new ReportCheckedItem(ReportProposalItemKind.Workbook, "workbook", sha256, null, workbook, "Changed it.", null, sha256, turnId)] })
            .ItemOf(stored.SetId, turnId).NewContent;
        _ = await _context.ReportProposalItems.Where(row => row.Id == stored.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.NewContent, withFile), _ct);
        return (seeded, turnId);
    }

    private Task<AgentConversationTurn> TurnAsync(string turnId)
    {
        return _context.AgentConversationTurns.AsNoTracking().SingleAsync(row => row.Id == turnId, _ct);
    }

    [Fact]
    public async Task ADraftWhoseLastChangeWasTakenOut_IsShownAsNoDraft_CannotBeAccepted_AndTakesTheNextProposal()
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        ErrorOr<ProposeParagraphEditResult> takenOut = await ProposeAsync(seeded.TurnId, seeded.RevenueId, REVENUE);
        await SettleAsync(seeded.TurnId);

        Assert.Equal("OK: taken out. The draft no longer changes this paragraph, and now holds no change.", takenOut.Value.Message);
        Assert.Empty(await ViewsAsync(seeded.TurnId));
        Assert.True((await AcceptAsync(await SetAsync())).IsError);
        string next = await AddTurnAsync(2, joinsSetId: (await SetAsync()).Id);
        Assert.False((await ProposeAsync(next, seeded.RevenueId, NEW_REVENUE)).IsError);
        await SettleAsync(next);
        Assert.False((await AcceptAsync(await SetAsync())).IsError);
        Assert.Equal(NEW_REVENUE, await ContentAsync(seeded.RevenueId));
    }

    [Fact]
    public async Task ASetThatGrewAfterTheAnalystOpenedIt_IsNotAccepted_AndSaysToReviewIt()
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        await SettleAsync(seeded.TurnId);
        ReportProposalSet seen = await SetAsync();
        string joining = await AddTurnAsync(2, joinsSetId: seen.Id);
        _ = await ProposeAsync(joining, seeded.MarginId, NEW_MARGIN);
        await SettleAsync(joining);

        ErrorOr<Success> result = await AcceptAsync(seen);

        Assert.Equal(ReportProposalErrors.SET_REVISED_CODE, result.FirstError.Code);
        Assert.Equal("Inia added to these changes after you opened them, so nothing was accepted. Open the conversation again, review the changes, then accept.", result.FirstError.Description);
        Assert.False((await AcceptAsync(await SetAsync())).IsError);
    }

    [Fact]
    public async Task ASetHoldingAWorkbookChange_IsNotAccepted_SoNothingIsSkipped()
    {
        Seeded seeded = await SeedAsync();
        string setId = (await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE)).Value.SetId;
        await SettleAsync(seeded.TurnId);
        _ = _context.ReportProposalItems.Add(new ReportProposalItem
        {
            SetId = setId,
            Kind = ReportProposalItemKind.Workbook,
            TargetId = "workbook-1",
            BaseSha256 = new string('0', 64),
            NewContent = "workbook",
            Explanation = EXPLANATION,
            ArgumentsSha256 = new string('0', 64),
        });
        _ = await _context.SaveChangesAsync(_ct);
        _context.ChangeTracker.Clear();

        ErrorOr<Success> result = await AcceptAsync(await SetAsync());

        Assert.Equal(ReportProposalErrors.SET_HAS_WORKBOOK_CODE, result.FirstError.Code);
        Assert.Equal(REVENUE, await ContentAsync(seeded.RevenueId));
    }

    [Fact]
    public async Task Restore_WritesBackTheTextFromBeforeTheAccept_WithARestoreRevision_AndKeepsEveryRevision()
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        _ = await ProposeAsync(seeded.TurnId, seeded.MarginId, NEW_MARGIN);
        await SettleAsync(seeded.TurnId);
        ReportProposalSet set = await SetAsync();
        _ = await AcceptAsync(set);
        string second = await AddTurnAsync(2);
        _ = await ProposeAsync(second, seeded.MarginId, "<p>Margin held at 12.5%.</p>");
        await SettleAsync(second);

        ErrorOr<Success> restored = await RestoreAsync(set.Id);
        ErrorOr<Success> again = await RestoreAsync(set.Id);

        Assert.False(restored.IsError);
        Assert.False(again.IsError);
        Assert.Equal(REVENUE, await ContentAsync(seeded.RevenueId));
        Assert.Equal(MARGIN, await ContentAsync(seeded.MarginId));
        List<ReportParagraphRevision> revisions = await _context.ReportParagraphRevisions.AsNoTracking().ToListAsync(_ct);
        Assert.Equal(2, revisions.Count(static revision => revision.Origin == ReportParagraphRevisionOrigin.Accept));
        List<ReportParagraphRevision> restores = [.. revisions.Where(static revision => revision.Origin == ReportParagraphRevisionOrigin.Undo)];
        Assert.Equal(2, restores.Count);
        Assert.All(restores, revision => Assert.Equal(set.Id, revision.ProposalSetId));
        Assert.Equal(REVENUE, restores.Single(revision => revision.ReportParagraphId == seeded.RevenueId).NewContent);
        Assert.Equal(ReportProposalSetState.Restored, (await SetAsync(seeded.TurnId)).State);
        ReportProposalSet other = await SetAsync(second);
        Assert.Equal(ReportProposalSetState.Stale, other.State);
        Assert.Equal(ReportProposalStaleReason.Restore, other.StaleReason);
    }

    [Fact]
    public async Task Undo_BringsBackACitationWhoseMarkerTheAcceptedTextRemoved()
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, "<p>Revenue rose in 2025.</p>");
        await SettleAsync(seeded.TurnId);
        ReportProposalSet set = await SetAsync();
        _ = await AcceptAsync(set);
        Assert.Empty(await CitationIdsAsync(seeded.RevenueId));

        ErrorOr<Success> undone = await RestoreAsync(set.Id);

        Assert.False(undone.IsError);
        Assert.Equal(REVENUE, await ContentAsync(seeded.RevenueId));
        Assert.Equal(["c0"], await CitationIdsAsync(seeded.RevenueId));
    }

    [Fact]
    public async Task History_ListsEachVersionNewestFirst_WithWhatMadeItWhoAndTheText()
    {
        Seeded seeded = await SeedAsync();
        _ = _context.Organizations.Add(new Organization("Test organization", ORG_ID));
        _ = _context.Users.Add(new User(ORG_ID) { Id = ANALYST, FirstName = "Ada", LastName = "Lovelace" });
        _ = await _context.SaveChangesAsync(_ct);
        await HandEditAsync(seeded.RevenueId, "Revenue rose to <fact id=\"c0\">$412m</fact>.");
        await HandEditHeadingAsync(seeded.RevenueId, "Turnover");
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        await SettleAsync(seeded.TurnId);
        ReportProposalSet set = await SetAsync();
        _ = await AcceptAsync(set);
        _ = await RestoreAsync(set.Id);

        List<ReportParagraphVersionDto> versions = await VersionsAsync(seeded.RevenueId);

        Assert.Equal([4, 3, 2, 1], versions.Select(static version => version.Number));
        Assert.Equal(["undo", "accept", "hand", "earliest"], versions.Select(static version => version.Kind));
        Assert.Equal([true, false, false, false], versions.Select(static version => version.Current));
        Assert.Equal("Add the growth rate.", versions[1].Request);
        Assert.Equal(NEW_REVENUE, versions[1].Content);
        Assert.Equal(REVENUE, versions[3].Content);
        Assert.Equal("Ada Lovelace", versions[0].By);
        Assert.Null(versions[3].By);
    }

    [Fact]
    public async Task VersionOne_IsTheOriginalText_OnlyForAParagraphWrittenAfterItsOrganizationsFirstRevision()
    {
        Seeded seeded = await SeedAsync();
        await HandEditAsync(seeded.MarginId, "Margin held.");
        DateTime later = (await _context.ReportParagraphRevisions.AsNoTracking().SingleAsync(_ct)).CreatedAt.AddSeconds(1);
        _ = await _context.ReportParagraphs.Where(row => row.Id == seeded.RevenueId)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.CreatedAt, later), _ct);

        List<ReportParagraphVersionDto> revenue = await VersionsAsync(seeded.RevenueId);
        List<ReportParagraphVersionDto> margin = await VersionsAsync(seeded.MarginId);

        Assert.Equal("original", Assert.Single(revenue).Kind);
        Assert.Equal("earliest", margin[^1].Kind);
    }

    [Fact]
    public async Task ACitationDroppedTwice_ComesBackOnce()
    {
        Seeded seeded = await SeedAsync();
        await HandEditAsync(seeded.RevenueId, "Revenue rose in 2025.");
        Assert.False((await RestoreVersionAsync(seeded.RevenueId, 1, null)).IsError);
        await HandEditAsync(seeded.RevenueId, "Revenue rose this year.");

        ErrorOr<Success> restored = await RestoreVersionAsync(seeded.RevenueId, 1, null);

        Assert.False(restored.IsError);
        Assert.Equal(2, (await _context.ReportParagraphRevisions.AsNoTracking().ToListAsync(_ct)).Count(static revision => revision.DroppedCitations.Count > 0));
        Assert.Equal(["c0"], await CitationIdsAsync(seeded.RevenueId));
    }

    [Fact]
    public async Task AnotherRunsParagraph_InTheSameOrganization_HasNoHistory_AndCannotBeRestored()
    {
        Seeded seeded = await SeedAsync();
        await HandEditAsync(seeded.RevenueId, "Revenue rose in 2025.");
        _ = _context.WorkflowExecutions.Add(new WorkflowExecution { Id = "exec-other", OrganizationId = ORG_ID, Title = "Other run" });
        _ = await _context.SaveChangesAsync(_ct);
        _context.ChangeTracker.Clear();

        ErrorOr<List<ReportParagraphVersionDto>> listed = await new ListReportParagraphVersionsQueryHandler(_userData, new UserDisplayNameResolver(_userData))
            .Handle(new ListReportParagraphVersionsQuery(ORG_ID, "exec-other", seeded.RevenueId), _ct);
        ErrorOr<Success> restored = await new RestoreReportParagraphVersionCommandHandler(_writer)
            .Handle(new RestoreReportParagraphVersionCommand(ORG_ID, ANALYST, "exec-other", seeded.RevenueId, 1, null), _ct);

        Assert.Equal(ErrorType.NotFound, listed.FirstError.Type);
        Assert.Equal(ErrorType.NotFound, restored.FirstError.Type);
        Assert.Equal("Revenue rose in 2025.", await ContentAsync(seeded.RevenueId));
    }

    [Fact]
    public async Task RestoringVersionOne_WritesItBackWithARestoreRevision_BringsBackItsCitation_AndMakesAnOpenSetStale()
    {
        Seeded seeded = await SeedAsync();
        await HandEditAsync(seeded.RevenueId, "Revenue rose in 2025.");
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, "<p>Revenue rose sharply in 2025.</p>");
        await SettleAsync(seeded.TurnId);

        ErrorOr<Success> restored = await RestoreVersionAsync(seeded.RevenueId, 1, Base(seeded.RevenueId));

        Assert.False(restored.IsError);
        Assert.Equal(REVENUE, await ContentAsync(seeded.RevenueId));
        Assert.Equal(["c0"], await CitationIdsAsync(seeded.RevenueId));
        ReportParagraphRevision revision = await _context.ReportParagraphRevisions.AsNoTracking()
            .SingleAsync(static row => row.Origin == ReportParagraphRevisionOrigin.Restore, _ct);
        Assert.Equal(1, revision.RestoredVersion);
        Assert.Equal(ANALYST, revision.UserId);
        Assert.Equal("Revenue rose in 2025.", revision.OldContent);
        ReportProposalSet set = await SetAsync();
        Assert.Equal(ReportProposalSetState.Stale, set.State);
        Assert.Equal(ReportProposalStaleReason.Restore, set.StaleReason);
        List<ReportParagraphVersionDto> versions = await VersionsAsync(seeded.RevenueId);
        Assert.Equal(3, versions[0].Number);
        Assert.Equal("restore", versions[0].Kind);
        Assert.Equal(1, versions[0].RestoredVersion);
    }

    [Fact]
    public async Task ARestoreThatReplacesAFigureAnotherParagraphStillStates_KeepsOneSentenceForItsVersion_AndOneThatLeavesNone_KeepsNone()
    {
        Seeded seeded = await SeedAsync();
        await HandEditAsync(seeded.RevenueId, "Revenue rose to $415m in 2025.");
        await HandEditAsync(seeded.MarginId, "Margin held at 12% on revenue of $415m.");

        ErrorOr<Success> revenueBack = await RestoreVersionAsync(seeded.RevenueId, 1, Base(seeded.RevenueId));
        ErrorOr<Success> marginBack = await RestoreVersionAsync(seeded.MarginId, 1, Base(seeded.MarginId));

        Assert.False(revenueBack.IsError);
        Assert.False(marginBack.IsError);
        List<ReportParagraphVersionDto> revenue = await VersionsAsync(seeded.RevenueId);
        Assert.Equal(
            "Financial performance · Margin still shows $415m, the figure from before this restore. Please check it.",
            revenue[0].FigureNotice);
        Assert.Null(revenue[1].FigureNotice);
        Assert.Null((await VersionsAsync(seeded.MarginId))[0].FigureNotice);
    }

    [Fact]
    public async Task AnUndoThatReplacesAFigureAnotherParagraphStillStates_KeepsOneSentenceOnTheSet()
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.MarginId, NEW_MARGIN);
        await SettleAsync(seeded.TurnId);
        ReportProposalSet set = await SetAsync();
        _ = await AcceptAsync(set);
        await HandEditAsync(seeded.RevenueId, "Revenue rose to <fact id=\"c0\">$412m</fact> in 2025, at a margin of 12.4%.");

        ErrorOr<Success> undone = await RestoreAsync(set.Id);

        Assert.False(undone.IsError);
        const string NOTICE = "Financial performance · Revenue still shows 12.4%, the figure from before this undo. Please check it.";
        Assert.Equal(NOTICE, (await SetAsync(seeded.TurnId)).FigureNotice);
        Dictionary<string, ReportProposalSetDto> views = await new ReportProposalSetViews(_userData).ByTurnAsync(_conversationId, [seeded.TurnId], new Dictionary<string, string>(), _ct);
        Assert.Equal(NOTICE, views[seeded.TurnId].FigureNotice);
    }

    [Fact]
    public async Task ARestoreFromAnOldBase_IsRefusedAsChanged_AndAnUnknownVersionIsNotFound_AndTheCurrentTextWritesNothing()
    {
        Seeded seeded = await SeedAsync();
        string seen = Base(seeded.RevenueId);
        await HandEditAsync(seeded.RevenueId, "Revenue rose in 2025.");

        ErrorOr<Success> changed = await RestoreVersionAsync(seeded.RevenueId, 1, seen);
        ErrorOr<Success> unknown = await RestoreVersionAsync(seeded.RevenueId, 9, null);
        ErrorOr<Success> current = await RestoreVersionAsync(seeded.RevenueId, 2, null);

        Assert.Equal(ErrorType.Conflict, changed.FirstError.Type);
        Assert.Equal(
            "This paragraph changed after you opened its history, so nothing was restored. Read the newest version, then restore again if you still want to.",
            changed.FirstError.Description);
        Assert.Equal(ReportParagraphWriter.VERSION_NOT_FOUND_CODE, unknown.FirstError.Code);
        Assert.False(current.IsError);
        Assert.Equal("Revenue rose in 2025.", await ContentAsync(seeded.RevenueId));
        Assert.DoesNotContain(await _context.ReportParagraphRevisions.AsNoTracking().ToListAsync(_ct), static revision => revision.Origin == ReportParagraphRevisionOrigin.Restore);
    }

    [Fact]
    public async Task AnotherOrganizationsParagraph_HasNoHistory_AndCannotBeRestored()
    {
        Seeded seeded = await SeedAsync();
        await HandEditAsync(seeded.RevenueId, "Revenue rose in 2025.");
        _context.ChangeTracker.Clear();

        ErrorOr<List<ReportParagraphVersionDto>> listed = await new ListReportParagraphVersionsQueryHandler(_userData, new UserDisplayNameResolver(_userData))
            .Handle(new ListReportParagraphVersionsQuery("org-other", EXECUTION_ID, seeded.RevenueId), _ct);
        ErrorOr<Success> restored = await new RestoreReportParagraphVersionCommandHandler(_writer)
            .Handle(new RestoreReportParagraphVersionCommand("org-other", ANALYST, EXECUTION_ID, seeded.RevenueId, 1, null), _ct);

        Assert.Equal(ErrorType.NotFound, listed.FirstError.Type);
        Assert.Equal(ErrorType.NotFound, restored.FirstError.Type);
        Assert.Equal("Revenue rose in 2025.", await ContentAsync(seeded.RevenueId));
    }

    [Fact]
    public async Task Restore_AfterAHandEdit_NamesTheParagraph_AndWritesNothing()
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        await SettleAsync(seeded.TurnId);
        ReportProposalSet set = await SetAsync();
        _ = await AcceptAsync(set);
        _context.ChangeTracker.Clear();
        _ = await _writer.EditAsync(
            new ParagraphTarget(ORG_ID, EXECUTION_ID, seeded.RevenueId, ANALYST),
            new ParagraphEdit(null, null, null, "Revenue was flat.", null),
            _ct);

        ErrorOr<Success> result = await RestoreAsync(set.Id);

        Assert.Equal(ErrorType.Conflict, result.FirstError.Type);
        Assert.Equal(
            $"The paragraph \"{SECTION_TITLE} · Revenue\" changed after these changes were accepted, so nothing was undone. Edit it by hand to change it back.",
            result.FirstError.Description);
        Assert.Equal("Revenue was flat.", await ContentAsync(seeded.RevenueId));
        Assert.DoesNotContain(await _context.ReportParagraphRevisions.AsNoTracking().ToListAsync(_ct), static revision => revision.Origin == ReportParagraphRevisionOrigin.Undo);
        Assert.Equal(ReportProposalSetState.Accepted, (await SetAsync()).State);
    }

    [Fact]
    public async Task Restore_OfASetNotAccepted_IsRefused_AndAColleague_IsToldItDoesNotExist()
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        await SettleAsync(seeded.TurnId);
        ReportProposalSet set = await SetAsync();

        ErrorOr<Success> open = await RestoreAsync(set.Id);
        _ = await AcceptAsync(set);
        ErrorOr<Success> colleague = await RestoreAsync(set.Id, "colleague");

        Assert.Equal(ReportProposalErrors.SET_NOT_ACCEPTED_CODE, open.FirstError.Code);
        Assert.Equal(ReportProposalErrors.SET_NOT_FOUND_CODE, colleague.FirstError.Code);
        Assert.Equal(NEW_REVENUE, await ContentAsync(seeded.RevenueId));
    }

    [Fact]
    public async Task Restore_AfterTheParagraphWasRemoved_NamesIt_AndWritesNothing()
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        _ = await ProposeAsync(seeded.TurnId, seeded.MarginId, NEW_MARGIN);
        await SettleAsync(seeded.TurnId);
        ReportProposalSet set = await SetAsync();
        _ = await AcceptAsync(set);
        _context.ChangeTracker.Clear();
        _ = await _writer.DeleteAsync(new ParagraphTarget(ORG_ID, EXECUTION_ID, seeded.RevenueId, ANALYST), null, _ct);

        ErrorOr<Success> result = await RestoreAsync(set.Id);

        Assert.Equal(ReportProposalErrors.CHANGED_AFTER_ACCEPT_CODE, result.FirstError.Code);
        Assert.Equal(
            $"The paragraph \"{SECTION_TITLE} · Revenue\" was removed after these changes were accepted, so nothing was undone. Edit the other paragraphs by hand to change them back.",
            result.FirstError.Description);
        Assert.Equal(NEW_MARGIN, await ContentAsync(seeded.MarginId));
        Assert.DoesNotContain(await _context.ReportParagraphRevisions.AsNoTracking().ToListAsync(_ct), static revision => revision.Origin == ReportParagraphRevisionOrigin.Undo);
    }

    [Fact]
    public async Task Restore_OfAOneParagraphSetWhoseParagraphWasRemoved_SaysItCannotBeUndone()
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        await SettleAsync(seeded.TurnId);
        ReportProposalSet set = await SetAsync();
        _ = await AcceptAsync(set);
        _context.ChangeTracker.Clear();
        _ = await _writer.DeleteAsync(new ParagraphTarget(ORG_ID, EXECUTION_ID, seeded.RevenueId, ANALYST), null, _ct);

        ErrorOr<Success> result = await RestoreAsync(set.Id);

        Assert.Equal(
            $"The paragraph \"{SECTION_TITLE} · Revenue\" was removed after this change was accepted, so it cannot be undone. Ask Inia to write the paragraph again if you need it.",
            result.FirstError.Description);
    }

    [Fact]
    public async Task Accept_OfAParagraphRemovedBehindTheSetsBack_SaysItWasRemoved()
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        await SettleAsync(seeded.TurnId);
        ReportProposalSet set = await SetAsync();
        _ = await _context.ReportParagraphs.Where(row => row.Id == seeded.RevenueId).ExecuteUpdateAsync(update => update.SetProperty(row => row.IsDeleted, true), _ct);

        ErrorOr<Success> result = await AcceptAsync(set);

        Assert.Equal(ReportProposalErrors.SET_CHANGED_CODE, result.FirstError.Code);
        Assert.Equal(
            $"The paragraph \"{SECTION_TITLE} · Revenue\" was removed since this was proposed, so nothing was accepted. Discard these changes, or ask Inia to propose them again.",
            result.FirstError.Description);
        Assert.Empty(await _context.ReportParagraphRevisions.AsNoTracking().ToListAsync(_ct));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASetInARemovedSectionOrReport_CannotBeAcceptedOrUndone(bool sectionRemoved)
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        await SettleAsync(seeded.TurnId);
        string second = await AddTurnAsync(2);
        _ = await ProposeAsync(second, seeded.MarginId, NEW_MARGIN);
        await SettleAsync(second);
        _ = await AcceptAsync(await SetAsync(second));

        if (sectionRemoved)
        {
            _ = await _context.ReportSections.ExecuteUpdateAsync(update => update.SetProperty(row => row.IsDeleted, true), _ct);
        }
        else
        {
            _ = await _context.WorkflowReports.ExecuteUpdateAsync(update => update.SetProperty(row => row.IsDeleted, true), _ct);
        }

        ErrorOr<Success> accepted = await AcceptAsync(await SetAsync(seeded.TurnId));
        ErrorOr<Success> restored = await RestoreAsync((await SetAsync(second)).Id);

        Assert.Equal(ReportProposalErrors.SET_CHANGED_CODE, accepted.FirstError.Code);
        Assert.Contains("was removed since this was proposed", accepted.FirstError.Description, StringComparison.Ordinal);
        Assert.Equal(ReportProposalErrors.CHANGED_AFTER_ACCEPT_CODE, restored.FirstError.Code);
        Assert.Contains("was removed after this change was accepted", restored.FirstError.Description, StringComparison.Ordinal);
        Assert.Equal(REVENUE, await ContentAsync(seeded.RevenueId));
        Assert.Equal(NEW_MARGIN, await ContentAsync(seeded.MarginId));
    }

    [Fact]
    public async Task Restore_OfAnotherOrganizationsSet_IsNotFound()
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        await SettleAsync(seeded.TurnId);
        ReportProposalSet set = await SetAsync();
        _ = await AcceptAsync(set);
        _context.ChangeTracker.Clear();

        ErrorOr<Success> result = await new RestoreReportProposalSetCommandHandler(_writer).Handle(
            new RestoreReportProposalSetCommand("another-org", ANALYST, EXECUTION_ID, set.Id), _ct);

        Assert.Equal(ReportProposalErrors.SET_NOT_FOUND_CODE, result.FirstError.Code);
        Assert.Equal(NEW_REVENUE, await ContentAsync(seeded.RevenueId));
    }

    [Fact]
    public async Task AColleagueWhoDidNotSendTheRequest_IsToldTheSetDoesNotExist_AndChangesNothing()
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        await SettleAsync(seeded.TurnId);
        ReportProposalSet set = await SetAsync();
        _context.ChangeTracker.Clear();

        ErrorOr<Success> accepted = await new AcceptReportProposalSetCommandHandler(_writer).Handle(
            new AcceptReportProposalSetCommand(ORG_ID, "colleague", EXECUTION_ID, set.Id, new AcceptReportProposalSetRequest { Version = set.Version }), _ct);
        ErrorOr<Success> discarded = await new DiscardReportProposalSetCommandHandler(_userData, PendingWorkbooks()).Handle(
            new DiscardReportProposalSetCommand(ORG_ID, "colleague", EXECUTION_ID, set.Id), _ct);

        Assert.Equal(ReportProposalErrors.SET_NOT_FOUND_CODE, accepted.FirstError.Code);
        Assert.Equal(ReportProposalErrors.SET_NOT_FOUND_CODE, discarded.FirstError.Code);
        ReportProposalSet unchanged = await SetAsync();
        Assert.Equal(ReportProposalSetState.Open, unchanged.State);
        Assert.Equal(set.Version, unchanged.Version);
        Assert.Equal(REVENUE, await ContentAsync(seeded.RevenueId));
    }

    [Fact]
    public async Task AnotherOrganizationsSet_IsNotFound()
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE);
        await SettleAsync(seeded.TurnId);
        ReportProposalSet set = await SetAsync();

        ErrorOr<Success> accepted = await new AcceptReportProposalSetCommandHandler(_writer).Handle(
            new AcceptReportProposalSetCommand("org-other", ANALYST, EXECUTION_ID, set.Id, new AcceptReportProposalSetRequest { Version = set.Version }), _ct);
        ErrorOr<Success> discarded = await new DiscardReportProposalSetCommandHandler(_userData, PendingWorkbooks()).Handle(
            new DiscardReportProposalSetCommand("org-other", ANALYST, EXECUTION_ID, set.Id), _ct);

        Assert.Equal(ErrorType.NotFound, accepted.FirstError.Type);
        Assert.Equal(ErrorType.NotFound, discarded.FirstError.Type);
        Assert.Equal(ReportProposalSetState.Open, (await SetAsync()).State);
    }

    [Fact]
    public async Task TheReadModel_ShowsEachItemWithItsSectionSubheadingTextsAndExplanation()
    {
        Seeded seeded = await SeedAsync();
        _ = await ProposeAsync(seeded.TurnId, seeded.RevenueId, NEW_REVENUE, sources: [new ProposedFigureSource("8%", ReportAgentTools.FROM_ANALYST)]);
        string joining = await AddTurnAsync(2, joinsSetId: (await SetAsync()).Id);

        Dictionary<string, ReportProposalSetDto> sets = await new ReportProposalSetViews(_userData).ByTurnAsync(
            _conversationId, [seeded.TurnId, joining], new Dictionary<string, string> { [joining] = (await SetAsync()).Id }, _ct);

        ReportProposalSetDto set = sets[seeded.TurnId];
        Assert.Same(set, sets[joining]);
        Assert.Equal("open", set.State);
        Assert.Null(set.StaleReason);
        Assert.Equal("1 paragraph", set.Summary);
        ReportProposalItemDto item = Assert.Single(set.Items);
        Assert.Equal("paragraph", item.Kind);
        Assert.Equal(SECTION_TITLE, item.Section);
        Assert.Equal("Revenue", item.Subheading);
        Assert.Equal(REVENUE, item.OldText);
        Assert.Equal(NEW_REVENUE, item.NewText);
        Assert.Equal(EXPLANATION, item.Explanation);
        Assert.True(Assert.Single(item.Sources).FromYou);
    }

    private Task<ErrorOr<ProposeParagraphEditResult>> ProposeAsync(
        string turnId,
        string paragraphId,
        string newText,
        string? baseSha256 = null,
        string explanation = EXPLANATION,
        IReadOnlyList<ProposedFigureSource>? sources = null)
    {
        _context.ChangeTracker.Clear();
        return new ProposeParagraphEditCommandHandler(_userData, _documents).Handle(
            new ProposeParagraphEditCommand(ORG_ID, EXECUTION_ID, turnId, paragraphId, baseSha256 ?? Base(paragraphId), newText, explanation, sources),
            _ct);
    }

    private Task<Dictionary<string, ReportProposalSetDto>> ViewsAsync(string turnId)
    {
        return new ReportProposalSetViews(_userData).ByTurnAsync(_conversationId, [turnId], new Dictionary<string, string>(), _ct);
    }

    private Task<ErrorOr<Success>> AcceptAsync(ReportProposalSet set, bool confirmed = false)
    {
        _context.ChangeTracker.Clear();
        return new AcceptReportProposalSetCommandHandler(_writer).Handle(
            new AcceptReportProposalSetCommand(ORG_ID, ANALYST, EXECUTION_ID, set.Id, new AcceptReportProposalSetRequest { Version = set.Version, Confirmed = confirmed }),
            _ct);
    }

    private Task<ErrorOr<Success>> RestoreAsync(string setId, string userId = ANALYST)
    {
        _context.ChangeTracker.Clear();
        return new RestoreReportProposalSetCommandHandler(_writer).Handle(new RestoreReportProposalSetCommand(ORG_ID, userId, EXECUTION_ID, setId), _ct);
    }

    private async Task SetContentAsync(string paragraphId, string content)
    {
        _ = await _context.ReportParagraphs.Where(row => row.Id == paragraphId).ExecuteUpdateAsync(update => update.SetProperty(row => row.Content, content), _ct);
        _context.ChangeTracker.Clear();
    }

    private async Task HandEditAsync(string paragraphId, string content)
    {
        _context.ChangeTracker.Clear();
        ErrorOr<Success> written = await _writer.EditAsync(
            new ParagraphTarget(ORG_ID, EXECUTION_ID, paragraphId, ANALYST),
            new ParagraphEdit(null, null, null, content, null),
            _ct);
        Assert.False(written.IsError);
    }

    private async Task HandEditHeadingAsync(string paragraphId, string subtitle)
    {
        _context.ChangeTracker.Clear();
        ErrorOr<Success> written = await _writer.EditAsync(
            new ParagraphTarget(ORG_ID, EXECUTION_ID, paragraphId, ANALYST),
            new ParagraphEdit(null, subtitle, null, null, null),
            _ct);
        Assert.False(written.IsError);
    }

    private Task<ErrorOr<Success>> RestoreVersionAsync(string paragraphId, int version, string? baseSha256)
    {
        _context.ChangeTracker.Clear();
        return new RestoreReportParagraphVersionCommandHandler(_writer).Handle(
            new RestoreReportParagraphVersionCommand(ORG_ID, ANALYST, EXECUTION_ID, paragraphId, version, baseSha256),
            _ct);
    }

    private async Task<List<ReportParagraphVersionDto>> VersionsAsync(string paragraphId)
    {
        _context.ChangeTracker.Clear();
        ErrorOr<List<ReportParagraphVersionDto>> versions = await new ListReportParagraphVersionsQueryHandler(_userData, new UserDisplayNameResolver(_userData))
            .Handle(new ListReportParagraphVersionsQuery(ORG_ID, EXECUTION_ID, paragraphId), _ct);
        return versions.Value;
    }

    private async Task<List<string>> CitationIdsAsync(string paragraphId)
    {
        ReportParagraph paragraph = await _context.ReportParagraphs.AsNoTracking().SingleAsync(row => row.Id == paragraphId, _ct);
        return [.. paragraph.Citations.Select(static citation => citation.Id)];
    }

    private string Base(string paragraphId)
    {
        return ReportParagraphWriter.BaseOf(_context.ReportParagraphs.AsNoTracking().Where(row => row.Id == paragraphId).Select(static row => row.Content).FirstOrDefault());
    }

    private async Task<string?> ContentAsync(string paragraphId)
    {
        return await _context.ReportParagraphs.IgnoreQueryFilters().AsNoTracking().Where(row => row.Id == paragraphId).Select(static row => row.Content).SingleAsync(_ct);
    }

    private Task<ReportProposalSet> SetAsync(string? turnId = null)
    {
        return _context.ReportProposalSets.AsNoTracking().Include(static row => row.Items).SingleAsync(row => turnId == null || row.TurnId == turnId, _ct);
    }

    private async Task SettleAsync(string turnId, AgentConversationTurnStatus status = AgentConversationTurnStatus.Completed)
    {
        _ = await _context.AgentConversationTurns
            .Where(row => row.Id == turnId)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, status), _ct);
    }

    private async Task<string> AddTurnAsync(int number, string? joinsSetId = null)
    {
        var turn = new AgentConversationTurn
        {
            ConversationId = _conversationId,
            UserId = ANALYST,
            Number = number,
            UserMessage = "Update it too.",
            ModelId = "model",
            Status = AgentConversationTurnStatus.Running,
        };
        _ = _context.AgentConversationTurns.Add(turn);
        if (joinsSetId is not null)
        {
            _ = _context.ReportAgentTurns.Add(new ReportAgentTurn { TurnId = turn.Id, ConversationId = _conversationId, ProposalSetId = joinsSetId });
        }

        _ = await _context.SaveChangesAsync(_ct);
        _context.ChangeTracker.Clear();
        return turn.Id;
    }

    private async Task<Seeded> SeedAsync()
    {
        var report = new WorkflowReport { WorkflowExecutionId = EXECUTION_ID, OrganizationId = ORG_ID, Title = "Report" };
        var section = new ReportSection { WorkflowReportId = report.Id, WorkflowReport = report, Title = SECTION_TITLE };
        var revenue = new ReportParagraph
        {
            SectionId = section.Id,
            Section = section,
            Order = 0,
            Subtitle = "Revenue",
            Content = REVENUE,
            Citations = [new Citation { Id = "c0", IsNumerical = true }],
        };
        var margin = new ReportParagraph { SectionId = section.Id, Section = section, Order = 1, Subtitle = "Margin", Content = MARGIN };
        var table = new ReportParagraph { SectionId = section.Id, Section = section, Order = 2, Kind = ReportParagraphKind.Table, Content = "table" };
        section.Paragraphs.Add(revenue);
        section.Paragraphs.Add(margin);
        section.Paragraphs.Add(table);
        report.Sections.Add(section);
        _ = _context.WorkflowExecutions.Add(new WorkflowExecution { Id = EXECUTION_ID, OrganizationId = ORG_ID, Title = "Run" });
        _ = _context.WorkflowReports.Add(report);
        var conversation = new AgentConversation
        {
            OrganizationId = ORG_ID,
            UserId = ANALYST,
            Purpose = ReportAgentConversation.PURPOSE,
            SubjectId = EXECUTION_ID,
            ModelId = "model",
        };
        var turn = new AgentConversationTurn
        {
            ConversationId = conversation.Id,
            UserId = ANALYST,
            Number = 1,
            UserMessage = "Add the growth rate.",
            ModelId = "model",
            Status = AgentConversationTurnStatus.Running,
        };
        _ = _context.AgentConversations.Add(conversation);
        _ = _context.AgentConversationTurns.Add(turn);
        _ = await _context.SaveChangesAsync(_ct);
        _context.ChangeTracker.Clear();
        _conversationId = conversation.Id;
        return new Seeded(turn.Id, revenue.Id, margin.Id, table.Id);
    }

    private sealed record Seeded(string TurnId, string RevenueId, string MarginId, string TableId);
}
