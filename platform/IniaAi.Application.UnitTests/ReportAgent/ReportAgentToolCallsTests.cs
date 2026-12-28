using System.Data.Common;
using System.Text.Json;
using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.Application.Common.Reports;
using IniaAi.Application.ReportAgent;
using IniaAi.Application.RunDocuments;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Enums;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Infrastructure.Services;
using IniaAi.Testing;
using IniaAi.Testing.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace IniaAi.Application.UnitTests.ReportAgent;

/// <summary>
/// Each call to the MCP route's tools in a SQLite database: the turn, run, report and membership
/// check, the per-turn and per-organization limits counted from the audit rows, a repeat that
/// writes nothing and is answered past the limit, and an audit row and log line that hold ids,
/// codes and hashes but no text.
/// </summary>
public sealed class ReportAgentToolCallsTests : IDisposable
{
    private const string ORG_ID = "org-tools";
    private const string OTHER_ORG_ID = "org-other";
    private const string EXECUTION_ID = "exec-tools";
    private const string ANALYST = "analyst-tools";
    private const string PARAGRAPH_TEXT = "Revenue rose in 2025.";
    private const string NEW_TEXT = "<p>Revenue rose by a confidential 8% in 2025.</p>";
    private const string EXPLANATION = "Added the confidential growth rate.";

    private readonly Microsoft.Extensions.DependencyInjection.ServiceProvider _services;
    private readonly UserDataDbContext _context;
    private readonly CapturingLoggerProvider _logs = new();
    private readonly CancelWhenAProposalIsSaved _cancelOnProposal = new();
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private string _conversationId = string.Empty;
    private string _paragraphId = string.Empty;

    public ReportAgentToolCallsTests()
    {
        var services = new ServiceCollection();
        _ = services.AddSqliteTestDatabaseServices(_cancelOnProposal);
        _ = services.AddTestFileStorage()
            .AddLogging(logging => logging.AddProvider(_logs).SetMinimumLevel(LogLevel.Trace))
            .AddScoped<RunDocumentStager>()
            .AddScoped<ReportPendingWorkbooks>()
            .AddScoped<ReportAgentToolCalls>()
            .AddSingleton<InProcessReportAgentToolLocks>()
            .AddScoped<IReportAgentToolGate, ReportAgentToolGate>()
            .AddSingleton<IReportContentRule, EveryReportContent>()
            .AddRequestDispatching(typeof(ReportAgentToolCalls).Assembly);
        _services = services.BuildServiceProvider();
        _context = _services.GetRequiredService<UserDataDbContext>();
    }

    public void Dispose()
    {
        _context.Dispose();
        _services.Dispose();
    }

    [Fact]
    public async Task AProposal_IsWritten_AndItsAuditRowAndLogLine_HoldNoText()
    {
        string turnId = await SeedAsync();

        ReportAgentToolAnswer answer = await CallAsync(turnId);

        Assert.False(answer.IsError, answer.Text);
        ReportProposalItem item = Assert.Single(await _context.ReportProposalItems.AsNoTracking().ToListAsync(_ct));
        ReportAgentToolCall audit = Assert.Single(await AuditAsync());
        Assert.Equal(
            (ORG_ID, EXECUTION_ID, _conversationId, turnId, ANALYST, ReportAgentTools.PROPOSE_PARAGRAPH_EDIT, ReportAgentToolCall.OK, false),
            (audit.OrganizationId, audit.WorkflowExecutionId, audit.ConversationId, audit.TurnId, audit.UserId, audit.Tool, audit.Outcome, audit.Repeated));
        Assert.Equal((_paragraphId, Base(), item.Id), (audit.ParagraphId, audit.BaseSha256, audit.ProposalItemId));
        Assert.Matches("^[0-9a-f]{64}$", audit.ArgumentsSha256!);

        string[] texts = ["confidential", PARAGRAPH_TEXT];
        IEnumerable<string?> columns = typeof(ReportAgentToolCall).GetProperties()
            .Where(static property => property.PropertyType == typeof(string))
            .Select(property => (string?)property.GetValue(audit));
        Assert.DoesNotContain(columns, value => value is not null && texts.Any(text => value.Contains(text, StringComparison.OrdinalIgnoreCase)));
        CapturedLogEntry line = Assert.Single(_logs.Entries, static entry => entry.Category == typeof(ReportAgentToolCalls).FullName);
        Assert.DoesNotContain("confidential", line.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ARequestCancelledAfterItsProposalIsRecorded_LeavesTheAuditRowOk()
    {
        string turnId = await SeedAsync();
        using var request = new CancellationTokenSource();
        _cancelOnProposal.Armed = request;

        ErrorOr<ReportAgentToolAnswer> answer;
        using (IServiceScope scope = _services.CreateScope())
        {
            answer = await scope.ServiceProvider.GetRequiredService<ReportAgentToolCalls>()
                .CallAsync(Caller(turnId), ReportAgentTools.PROPOSE_PARAGRAPH_EDIT, Arguments(), request.Token);
        }

        Assert.True(request.IsCancellationRequested);
        Assert.False(answer.Value.IsError, answer.Value.Text);
        ReportProposalItem item = Assert.Single(await _context.ReportProposalItems.AsNoTracking().ToListAsync(_ct));
        ReportAgentToolCall audit = Assert.Single(await AuditAsync());
        Assert.Equal((ReportAgentToolCall.OK, item.Id), (audit.Outcome, audit.ProposalItemId));
    }

    [Fact]
    public async Task ARepeatedProposal_WritesNothingMore_AndIsAuditedAsARepeat()
    {
        string turnId = await SeedAsync();

        _ = await CallAsync(turnId);
        ReportAgentToolAnswer repeat = await CallAsync(turnId);

        Assert.False(repeat.IsError, repeat.Text);
        _ = Assert.Single(await _context.ReportProposalItems.AsNoTracking().ToListAsync(_ct));
        Assert.Equal([false, true], (await AuditAsync()).OrderBy(static call => call.CalledAt).Select(static call => call.Repeated));
    }

    [Fact]
    public async Task The81stCallOfATurn_IsRefused()
    {
        string turnId = await SeedAsync();
        await AddAuditRowsAsync(turnId, ReportAgentToolLimits.CALLS_PER_TURN, outcome: "BASE_CHANGED");

        ReportAgentToolAnswer answer = await CallAsync(turnId);

        Assert.True(answer.IsError);
        Assert.Equal("BUDGET_USED: this request has used its 80 tool calls. Finish with what you have, and tell the analyst what is left to do.", answer.Text);
        Assert.Empty(await _context.ReportProposalItems.AsNoTracking().ToListAsync(_ct));
    }

    [Fact]
    public async Task The41stParagraphProposal_IsRefused_ButRepeatsAndRefusalsDoNotCount()
    {
        string turnId = await SeedAsync();
        await AddAuditRowsAsync(turnId, ReportAgentToolLimits.PARAGRAPH_PROPOSALS_PER_TURN - 1, outcome: ReportAgentToolCall.OK);
        await AddAuditRowsAsync(turnId, 5, outcome: ReportAgentToolCall.OK, repeated: true);
        await AddAuditRowsAsync(turnId, 5, outcome: "BASE_CHANGED");

        ReportAgentToolAnswer fortieth = await CallAsync(turnId);
        ReportAgentToolAnswer fortyFirst = await CallAsync(turnId, newText: "<p>Revenue rose by 9% in 2025.</p>");

        Assert.False(fortieth.IsError, fortieth.Text);
        Assert.Equal("BUDGET_USED: this request has used its 40 paragraph proposals. Finish with what you have, and tell the analyst what is left to do.", fortyFirst.Text);
    }

    [Fact]
    public async Task The121stCallOfAnOrganizationInAMinute_IsRefused_AndOlderCallsDoNotCount()
    {
        string turnId = await SeedAsync();
        string otherTurnId = await AddTurnAsync(2, AgentConversationTurnStatus.Completed);
        await AddAuditRowsAsync(otherTurnId, ReportAgentToolLimits.CALLS_PER_ORGANIZATION_PER_MINUTE - 1, outcome: ReportAgentToolCall.OK);
        await AddAuditRowsAsync(otherTurnId, 10, outcome: ReportAgentToolCall.OK, at: DateTime.UtcNow.AddMinutes(-2));

        ReportAgentToolAnswer last = await CallAsync(turnId);
        ReportAgentToolAnswer refused = await CallAsync(turnId, newText: "<p>Revenue rose by 9% in 2025.</p>");

        Assert.False(last.IsError, last.Text);
        Assert.Equal("RATE_LIMITED: this organization made 120 tool calls in the last minute. Wait a minute and call again, or finish and tell the analyst.", refused.Text);
    }

    [Theory]
    [InlineData(AgentConversationTurnStatus.Cancelled, true)]
    [InlineData(AgentConversationTurnStatus.Completed, true)]
    [InlineData(AgentConversationTurnStatus.Queued, false)]
    public async Task ATurnThatIsNotRunning_IsRefused_AndAudited(AgentConversationTurnStatus status, bool dispatched)
    {
        string turnId = await SeedAsync(status, dispatched);

        ReportAgentToolAnswer answer = await CallAsync(turnId);

        Assert.Equal("TURN_CLOSED: this request has ended or was stopped, so no tool can be called for it. Stop now and answer the analyst.", answer.Text);
        Assert.Empty(await _context.ReportProposalItems.AsNoTracking().ToListAsync(_ct));
        Assert.Equal("TURN_CLOSED", Assert.Single(await AuditAsync()).Outcome);
    }

    [Fact]
    public async Task ADispatchedTurnNotYetMarkedRunning_MayCall()
    {
        string turnId = await SeedAsync(AgentConversationTurnStatus.Queued, dispatched: true);

        ReportAgentToolAnswer answer = await CallAsync(turnId);

        Assert.False(answer.IsError, answer.Text);
    }

    [Fact]
    public async Task AnAnalystNoLongerAMember_IsRefused()
    {
        string turnId = await SeedAsync();
        _ = await _context.UserOrganizations.Where(static row => row.UserId == ANALYST)
            .ExecuteUpdateAsync(static update => update.SetProperty(static row => row.IsActive, false), _ct);

        ReportAgentToolAnswer answer = await CallAsync(turnId);

        Assert.Equal("ACCESS_ENDED: the analyst who asked no longer has access to this report, so no tool can be called for them. Stop now.", answer.Text);
        Assert.Empty(await _context.ReportProposalItems.AsNoTracking().ToListAsync(_ct));
    }

    [Fact]
    public async Task AnOrganizationSwitchedOff_IsRefused()
    {
        string turnId = await SeedAsync();
        _ = await _context.Organizations.Where(static row => row.Id == ORG_ID)
            .ExecuteUpdateAsync(static update => update.SetProperty(static row => row.IsActive, false), _ct);

        ReportAgentToolAnswer answer = await CallAsync(turnId);

        Assert.StartsWith("ACCESS_ENDED:", answer.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AReportBeingRunAgain_IsRefused()
    {
        string turnId = await SeedAsync();
        _ = await _context.WorkflowExecutions.Where(static row => row.Id == EXECUTION_ID)
            .ExecuteUpdateAsync(static update => update.SetProperty(static row => row.WorkflowState, WorkflowState.Running), _ct);

        ReportAgentToolAnswer answer = await CallAsync(turnId);

        Assert.Equal("REPORT_UNAVAILABLE: this report is being run again, was deleted or can no longer be read, so no tool can be called for it. Stop now and tell the analyst.", answer.Text);
    }

    [Fact]
    public async Task ADeletedReport_IsRefused()
    {
        string turnId = await SeedAsync();
        _ = await _context.WorkflowReports.IgnoreQueryFilters().Where(static row => row.WorkflowExecutionId == EXECUTION_ID).ExecuteDeleteAsync(_ct);

        ReportAgentToolAnswer answer = await CallAsync(turnId);

        Assert.StartsWith("REPORT_UNAVAILABLE:", answer.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATurnTheAnalystStopped_IsRefused_ThoughItsRunHasNotEnded()
    {
        string turnId = await SeedAsync();
        _ = await _context.AgentConversationTurns.Where(row => row.Id == turnId)
            .ExecuteUpdateAsync(static update => update.SetProperty(static row => row.StopRequestedAt, DateTime.UtcNow), _ct);

        ReportAgentToolAnswer answer = await CallAsync(turnId);

        Assert.StartsWith("TURN_CLOSED:", answer.Text, StringComparison.Ordinal);
        Assert.Empty(await _context.ReportProposalItems.AsNoTracking().ToListAsync(_ct));
    }

    [Fact]
    public async Task ARepeat_IsAnsweredWithItsItem_WhenTheTurnHasUsedItsProposals()
    {
        string turnId = await SeedAsync();
        ReportAgentToolAnswer first = await CallAsync(turnId);
        await AddAuditRowsAsync(turnId, ReportAgentToolLimits.PARAGRAPH_PROPOSALS_PER_TURN - 1, outcome: ReportAgentToolCall.OK);

        ReportAgentToolAnswer repeat = await CallAsync(turnId);
        ReportAgentToolAnswer another = await CallAsync(turnId, newText: "<p>Revenue rose by 9% in 2025.</p>");

        Assert.False(first.IsError, first.Text);
        Assert.False(repeat.IsError, repeat.Text);
        Assert.StartsWith("BUDGET_USED:", another.Text, StringComparison.Ordinal);
        ReportProposalItem item = Assert.Single(await _context.ReportProposalItems.AsNoTracking().ToListAsync(_ct));
        Assert.Equal(NEW_TEXT, item.NewContent);
        Assert.Equal(
            [(ReportAgentToolCall.OK, false), (ReportAgentToolCall.OK, true), ("BUDGET_USED", false)],
            (await AuditAsync()).OrderBy(static call => call.CalledAt).Select(static call => (call.Outcome, call.Repeated)));
    }

    [Fact]
    public async Task RefusedCalls_DoNotCountTowardTheOrganizationsMinute()
    {
        string turnId = await SeedAsync();
        string otherTurnId = await AddTurnAsync(2, AgentConversationTurnStatus.Completed);
        await AddAuditRowsAsync(otherTurnId, ReportAgentToolLimits.CALLS_PER_ORGANIZATION_PER_MINUTE, outcome: "RATE_LIMITED");
        await AddAuditRowsAsync(otherTurnId, 10, outcome: "BASE_CHANGED");

        ReportAgentToolAnswer answer = await CallAsync(turnId);

        Assert.False(answer.IsError, answer.Text);
    }

    [Theory]
    [InlineData("not a paragraph id")]
    [InlineData("<p>a model's text where an id belongs</p>")]
    public async Task AnArgumentThatIsNotAnId_IsNotKeptInTheAuditRow(string paragraphId)
    {
        string turnId = await SeedAsync();
        JsonElement arguments = JsonSerializer.SerializeToElement(new { paragraphId, baseSha256 = "NOT-A-HASH", newText = NEW_TEXT, explanation = EXPLANATION });

        ReportAgentToolAnswer answer = (await CallRawAsync(Caller(turnId), ReportAgentTools.PROPOSE_PARAGRAPH_EDIT, arguments)).Value;

        Assert.StartsWith("INPUT_INVALID:", answer.Text, StringComparison.Ordinal);
        ReportAgentToolCall audit = Assert.Single(await _context.ReportAgentToolCalls.AsNoTracking().ToListAsync(_ct));
        Assert.Equal(("INPUT_INVALID", null, null), (audit.Outcome, audit.ParagraphId, audit.BaseSha256));
    }

    [Theory]
    [InlineData("conversation")]
    [InlineData("execution")]
    [InlineData("user")]
    [InlineData("purpose")]
    public async Task ATokenThatNamesAnotherConversationRunUserOrPurpose_IsRefused_AndLeavesNoAuditRow(string wrong)
    {
        string turnId = await SeedAsync();
        ReportAgentToolCaller caller = Caller(turnId) with
        {
            ConversationId = wrong == "conversation" ? "conv-elsewhere" : _conversationId,
            ExecutionId = wrong == "execution" ? "exec-elsewhere" : EXECUTION_ID,
            UserId = wrong == "user" ? "someone-else" : ANALYST,
            Purpose = wrong == "purpose" ? "editor" : ReportAgentConversation.PURPOSE,
        };

        ReportAgentToolAnswer answer = (await CallRawAsync(caller, ReportAgentTools.PROPOSE_PARAGRAPH_EDIT, Arguments())).Value;

        Assert.StartsWith("TURN_CLOSED:", answer.Text, StringComparison.Ordinal);
        Assert.Empty(await AuditAsync());
    }

    [Fact]
    public async Task AnUnknownToolOrMalformedArguments_IsAProtocolError_WithNoAuditRow()
    {
        string turnId = await SeedAsync();

        ErrorOr<ReportAgentToolAnswer> unknown = await CallRawAsync(Caller(turnId), "delete_report", Arguments());
        ErrorOr<ReportAgentToolAnswer> extra = await CallRawAsync(Caller(turnId), ReportAgentTools.PROPOSE_PARAGRAPH_EDIT, JsonSerializer.SerializeToElement(new { paragraphId = "p", baseSha256 = "b", newText = "n", explanation = "e", organizationId = OTHER_ORG_ID }));
        ErrorOr<ReportAgentToolAnswer> missing = await CallRawAsync(Caller(turnId), ReportAgentTools.PROPOSE_PARAGRAPH_EDIT, JsonSerializer.SerializeToElement(new { paragraphId = "p" }));
        ErrorOr<ReportAgentToolAnswer> none = await CallRawAsync(Caller(turnId), ReportAgentTools.PROPOSE_PARAGRAPH_EDIT, null);

        Assert.Equal(ReportAgentToolCalls.UNKNOWN_TOOL, unknown.FirstError.Code);
        Assert.Equal(
            [ReportAgentToolCalls.MALFORMED_ARGUMENTS, ReportAgentToolCalls.MALFORMED_ARGUMENTS, ReportAgentToolCalls.MALFORMED_ARGUMENTS],
            [extra.FirstError.Code, missing.FirstError.Code, none.FirstError.Code]);
        Assert.Empty(await AuditAsync());
    }

    [Fact]
    public async Task AnotherOrganizationsRun_CannotBeReached()
    {
        string turnId = await SeedAsync();
        _ = await _context.WorkflowExecutions.Where(static row => row.Id == EXECUTION_ID)
            .ExecuteUpdateAsync(static update => update.SetProperty(static row => row.OrganizationId, OTHER_ORG_ID), _ct);

        ReportAgentToolAnswer answer = await CallAsync(turnId);

        Assert.StartsWith("REPORT_UNAVAILABLE:", answer.Text, StringComparison.Ordinal);
        Assert.Empty(await _context.ReportProposalItems.AsNoTracking().ToListAsync(_ct));
    }

    [Fact]
    public async Task AWorkbookProposal_IsDispatchedToItsOwnTool_AndItsAuditRowNamesTheWorkbook()
    {
        string turnId = await SeedAsync();
        JsonElement arguments = JsonSerializer.SerializeToElement(new
        {
            workbookId = "no-such-workbook",
            baseSha256 = Base(),
            outPath = "out/spread.xlsx",
            cells = new[] { "Inputs!B2" },
            withdrawnCells = new[] { "Inputs!B3" },
            explanation = EXPLANATION,
        });

        ErrorOr<ReportAgentToolAnswer> answer = await CallRawAsync(Caller(turnId), ReportAgentTools.PROPOSE_WORKBOOK_EDIT, arguments);

        Assert.True(answer.Value.IsError);
        Assert.StartsWith("WORKBOOK_NOT_FOUND:", answer.Value.Text, StringComparison.Ordinal);
        ReportAgentToolCall audit = await _context.ReportAgentToolCalls.AsNoTracking().SingleAsync(call => call.Tool == ReportAgentTools.PROPOSE_WORKBOOK_EDIT, _ct);
        Assert.Equal(("no-such-workbook", Base(), (string?)null, ReportProposalErrors.WORKBOOK_NOT_FOUND), (audit.WorkbookId, audit.BaseSha256, audit.ParagraphId, audit.Outcome));
    }

    [Fact]
    public async Task AWorkbookProposalThatCarriesAFile_IsMalformed()
    {
        string turnId = await SeedAsync();
        JsonElement arguments = JsonSerializer.SerializeToElement(new
        {
            workbookId = "workbook",
            baseSha256 = Base(),
            outPath = "out/spread.xlsx",
            cells = new[] { "Inputs!B2" },
            explanation = EXPLANATION,
            file = "UEsDBA==",
        });

        ErrorOr<ReportAgentToolAnswer> answer = await CallRawAsync(Caller(turnId), ReportAgentTools.PROPOSE_WORKBOOK_EDIT, arguments);

        Assert.Equal(ReportAgentToolCalls.MALFORMED_ARGUMENTS, answer.FirstError.Code);
    }

    private async Task<ReportAgentToolAnswer> CallAsync(string turnId, string newText = NEW_TEXT)
    {
        ErrorOr<ReportAgentToolAnswer> answer = await CallRawAsync(Caller(turnId), ReportAgentTools.PROPOSE_PARAGRAPH_EDIT, Arguments(newText));
        Assert.False(answer.IsError);
        return answer.Value;
    }

    private async Task<ErrorOr<ReportAgentToolAnswer>> CallRawAsync(ReportAgentToolCaller caller, string tool, JsonElement? arguments)
    {
        using IServiceScope scope = _services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ReportAgentToolCalls>().CallAsync(caller, tool, arguments, _ct);
    }

    private ReportAgentToolCaller Caller(string turnId)
    {
        return new ReportAgentToolCaller(ANALYST, EXECUTION_ID, _conversationId, turnId, ReportAgentConversation.PURPOSE);
    }

    private JsonElement Arguments(string newText = NEW_TEXT)
    {
        return JsonSerializer.SerializeToElement(new { paragraphId = _paragraphId, baseSha256 = Base(), newText, explanation = EXPLANATION });
    }

    private string Base()
    {
        return ReportParagraphWriter.BaseOf(PARAGRAPH_TEXT);
    }

    private Task<List<ReportAgentToolCall>> AuditAsync()
    {
        return _context.ReportAgentToolCalls.AsNoTracking().Where(static call => call.Tool == ReportAgentTools.PROPOSE_PARAGRAPH_EDIT && call.ParagraphId != "seeded").ToListAsync(_ct);
    }

    private async Task AddAuditRowsAsync(string turnId, int count, string outcome, bool repeated = false, DateTime? at = null)
    {
        for (int index = 0; index < count; index++)
        {
            _ = _context.ReportAgentToolCalls.Add(new ReportAgentToolCall
            {
                OrganizationId = ORG_ID,
                WorkflowExecutionId = EXECUTION_ID,
                ConversationId = _conversationId,
                TurnId = turnId,
                UserId = ANALYST,
                Tool = ReportAgentTools.PROPOSE_PARAGRAPH_EDIT,
                Outcome = outcome,
                Repeated = repeated,
                CalledAt = at ?? DateTime.UtcNow,
                ParagraphId = "seeded",
            });
        }

        _ = await _context.SaveChangesAsync(_ct);
        _context.ChangeTracker.Clear();
    }

    private async Task<string> SeedAsync(AgentConversationTurnStatus status = AgentConversationTurnStatus.Running, bool dispatched = true)
    {
        _ = _context.Organizations.Add(new Organization("Tools organization", ORG_ID));
        _ = _context.Organizations.Add(new Organization("Other organization", OTHER_ORG_ID));
        _ = _context.Users.Add(new User { Id = ANALYST, OrganizationId = ORG_ID, UserName = ANALYST, FirstName = "Ana", LastName = "Lyst" });
        _ = _context.UserOrganizations.Add(new UserOrganization { UserId = ANALYST, OrganizationId = ORG_ID, IsActive = true, IsDefault = true });
        var report = new WorkflowReport { WorkflowExecutionId = EXECUTION_ID, OrganizationId = ORG_ID, Title = "Report" };
        var section = new ReportSection { WorkflowReportId = report.Id, WorkflowReport = report, Title = "Financial performance" };
        var paragraph = new ReportParagraph { SectionId = section.Id, Section = section, Order = 0, Subtitle = "Revenue", Content = PARAGRAPH_TEXT };
        section.Paragraphs.Add(paragraph);
        report.Sections.Add(section);
        _ = _context.WorkflowExecutions.Add(new WorkflowExecution { Id = EXECUTION_ID, OrganizationId = ORG_ID, Title = "Run", WorkflowState = WorkflowState.Confirmed });
        _ = _context.WorkflowReports.Add(report);
        var conversation = new AgentConversation
        {
            OrganizationId = ORG_ID,
            UserId = ANALYST,
            Purpose = ReportAgentConversation.PURPOSE,
            SubjectId = EXECUTION_ID,
            ModelId = "model",
        };
        _ = _context.AgentConversations.Add(conversation);
        _ = await _context.SaveChangesAsync(_ct);
        _context.ChangeTracker.Clear();
        _conversationId = conversation.Id;
        _paragraphId = paragraph.Id;
        return await AddTurnAsync(1, status, dispatched);
    }

    private async Task<string> AddTurnAsync(int number, AgentConversationTurnStatus status, bool dispatched = true)
    {
        var turn = new AgentConversationTurn
        {
            ConversationId = _conversationId,
            UserId = ANALYST,
            Number = number,
            UserMessage = "Add the growth rate.",
            ModelId = "model",
            Status = status,
            DispatchedAt = dispatched ? DateTime.UtcNow : null,
        };
        _ = _context.AgentConversationTurns.Add(turn);
        _ = await _context.SaveChangesAsync(_ct);
        _context.ChangeTracker.Clear();
        return turn.Id;
    }

    /// <summary>Cancels the armed request once a proposal is committed, as the runtime's tool timeout would after the tool recorded it.</summary>
    private sealed class CancelWhenAProposalIsSaved : DbTransactionInterceptor, ISaveChangesInterceptor
    {
        private bool _proposalSaving;

        public CancellationTokenSource? Armed { get; set; }

        public ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            _proposalSaving = eventData.Context?.ChangeTracker.Entries<ReportProposalItem>().Any(static entry => entry.State is EntityState.Added or EntityState.Modified) == true;
            return ValueTask.FromResult(result);
        }

        public override async Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            if (_proposalSaving && Armed is not null)
            {
                await Armed.CancelAsync();
            }
        }
    }
}
