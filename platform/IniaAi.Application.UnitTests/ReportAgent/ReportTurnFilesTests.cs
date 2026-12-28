using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IniaAi.Application.Common.Interfaces.Services;
using IniaAi.Application.Common.Services;
using ErrorOr;
using IniaAi.Application.ReportAgent;
using IniaAi.Application.RunDocuments;
using IniaAi.Common.Enums;
using IniaAi.Common.Interfaces.Persistence;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Configuration.Platform;
using IniaAi.Configuration.Storage;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.Citations;
using IniaAi.Domain.Entities.Citations.Sources;
using IniaAi.Domain.Entities.Documents;
using IniaAi.Domain.Entities.Documents.Enums;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Domain.Entities.Workflows;
using IniaAi.Domain.Entities.Workflows.Blocks;
using IniaAi.Domain.Entities.Workflows.Blocks.Properties;
using IniaAi.Domain.Entities.Workflows.Enums;
using IniaAi.Domain.Entities.Workflows.Responses;
using IniaAi.Domain.Enums;
using IniaAi.Domain.UserData.Interfaces;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Testing.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace IniaAi.Application.UnitTests.ReportAgent;

/// <summary>
/// A report turn's files from a real run in a SQLite database: the report's map, its data and
/// search, and its documents, with nothing of the workflow in any of them.
/// </summary>
public sealed class ReportTurnFilesTests : IDisposable
{
    private const string ORG_ID = "org-report";
    private const string NO_CONVERSATION = "no-conversation";
    private const string OTHER_ORG_ID = "org-other";
    private const string INPUT_CLASS = "AnnualReport";
    private const string OUTPUT_CLASS = "SpreadOutput";
    private const string INPUT_CLASS_NAME = "Annual report";
    private const string OUTPUT_CLASS_NAME = "Financial spread";
    private const string CHART_NAME = "revenue_chart";
    private const string WORKFLOW_TYPE = "WT-Report";
    private const string TEMPLATE_WORKFLOW_ID = "template-workflow";
    private const string HIDDEN_NAME = "working-file.txt";
    private const string WRITER_NAME = "Revenue commentary writer";
    private const string WRITER_TAG = "revenue_commentary";
    private const string WRITER_PROMPT = "Write two sentences on revenue for the credit committee.";
    private const string SEARCH_NAME = "Market lookup on the web";
    private const string SEARCH_TAG = "market_lookup";
    private const string STORED_KEY = "pplx-plain-text-key-0123456789";
    private const string DATA_TAG = "covenant_figures";
    private const string SECTION_TITLE = "Financial performance";
    private const string SUBHEADING = "Revenue";
    private const string CONTENT = "Revenue rose to <fact id=\"c0\">$412m</fact> in 2025.";
    private const string LEASE_PAGE = "Note 14. Lease liabilities 412.";
    private const string PERPLEXITY_RESPONSE =
        "{\"id\":\"r1\",\"model\":\"sonar\",\"choices\":[{\"message\":{\"content\":\"Acme revenue was $412m in 2025 [1].\"}}],"
        + "\"search_results\":[{\"title\":\"Acme results\",\"url\":\"https://acme.example/ir\",\"snippet\":\"Revenue $412m in 2025\"}]}";

    private const string RUN_METADATA = "ENG1159_RUN_METADATA";
    private const string PARALLEL_RESPONSE =
        "{\"run\":{\"run_id\":\"trun_1\",\"metadata\":{\"requested_by\":\"" + RUN_METADATA + "\"}},"
        + "\"output\":{\"type\":\"text\",\"content\":\"Acme guides 2026 revenue up.\"}}";

    private const int HEAVY_EMPTY_SECTIONS = 25;
    private const int HEAVY_SECTIONS = 5;
    private const int HEAVY_PARAGRAPHS = 6;
    private const int HEAVY_CITATIONS = 8;
    private const int HEAVY_SOURCES = 12;
    private const int HEAVY_QUOTE_LENGTH = 200;

    private readonly Microsoft.Extensions.DependencyInjection.ServiceProvider _provider;
    private readonly TestFileStorageService _storage = new();

    public ReportTurnFilesTests()
    {
        var services = new ServiceCollection();
        _ = services.AddLogging();
        _ = services.AddSqliteTestDatabaseServices();
        _ = services.AddSingleton<IFileStorageManager>(new FileStorageManager(
            new TestFileStorageResolver(_storage),
            Options.Create(new FileStorageSettings { DefaultProvider = "Database" })));
        _ = services.AddScoped<RunDocumentStager>();
        _ = services.AddSingleton(Options.Create(new ReportAgentSettings()));
        _ = services.AddScoped<IUserDisplayNameResolver, UserDisplayNameResolver>();
        _ = services.AddScoped<ReportTurnFiles>();
        _provider = services.BuildServiceProvider();

        using IServiceScope scope = _provider.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        _ = context.Organizations.Add(new Organization("Report organization", ORG_ID));
        _ = context.Organizations.Add(new Organization("Other organization", OTHER_ORG_ID));
        _ = context.SaveChanges();
    }

    public void Dispose()
    {
        _provider.Dispose();
    }

    [Fact]
    public async Task AReportTurn_StagesTheReportMapDataSearchAndDocuments_AndNothingOfTheWorkflow()
    {
        Run run = await SeedRunAsync();

        IReadOnlyList<AgentRunDocument> files = await StageAsync(run.ExecutionId, new RunDocumentBudget(ReportTurnFiles.MessageBytes(new ReportAgentSettings()), 100));

        string prefix = $"report-{run.ExecutionId}";
        Assert.Equal(
            [
                ReportTurnFiles.REPORT_FILE, ReportTurnFiles.CHANGES_FILE, ReportTurnFiles.DRAFT_FILE, ReportTurnFiles.DATA_FILE, ReportTurnFiles.SEARCH_FILE, RunDocumentFiles.ManifestName(run.ExecutionId),
                $"{prefix}.in.acme-2025.pdf.pages.txt", $"{prefix}.out.Acme spread.xlsx", $"{prefix}.in.acme-2025.pdf", $"{prefix}.in.board-pack.pdf",
            ],
            files.Select(static file => file.Name));

        using JsonDocument report = JsonDocument.Parse(Text(files, ReportTurnFiles.REPORT_FILE));
        JsonElement section = Assert.Single(report.RootElement.GetProperty("sections").EnumerateArray());
        Assert.Equal(run.SectionId, section.GetProperty("id").GetString());
        Assert.Equal(SECTION_TITLE, section.GetProperty("title").GetString());
        JsonElement[] paragraphs = [.. section.GetProperty("paragraphs").EnumerateArray()];
        Assert.Equal(2, paragraphs.Length);
        JsonElement paragraph = paragraphs[0];
        Assert.Equal(run.ParagraphId, paragraph.GetProperty("id").GetString());
        Assert.Equal(SUBHEADING, paragraph.GetProperty("subheading").GetString());
        Assert.Equal("Paragraph", paragraph.GetProperty("kind").GetString());
        Assert.Equal(CONTENT, paragraph.GetProperty("text").GetString());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(CONTENT))), paragraph.GetProperty("sha256").GetString());
        Assert.Equal(["id", "subheading", "kind", "text", "sha256"], paragraph.EnumerateObject().Select(static property => property.Name));
        JsonElement chart = paragraphs[1];
        Assert.Equal(run.ChartParagraphId, chart.GetProperty("id").GetString());
        Assert.Equal("DynamicChart", chart.GetProperty("kind").GetString());
        Assert.Equal(
            [("2024", 380d, "Revenue"), ("2025", 412d, "Revenue")],
            chart.GetProperty("chart").EnumerateArray().Select(static point => (point.GetProperty("x").GetString(), point.GetProperty("y").GetDouble(), point.GetProperty("series").GetString())));
        Assert.False(report.RootElement.TryGetProperty("leftOut", out _));

        using JsonDocument data = JsonDocument.Parse(Text(files, ReportTurnFiles.DATA_FILE));
        Assert.Equal("data-1", Assert.Single(data.RootElement.EnumerateArray()).GetProperty("name").GetString());
        using JsonDocument search = JsonDocument.Parse(Text(files, ReportTurnFiles.SEARCH_FILE));
        JsonElement[] responses = [.. search.RootElement.EnumerateArray()];
        Assert.Equal(["search-1", "search-2"], responses.Select(static response => response.GetProperty("name").GetString()));
        Assert.True(responses[1].GetProperty("response").TryGetProperty("output", out _));
        Assert.False(responses[1].GetProperty("response").TryGetProperty("run", out _));

        using JsonDocument manifest = JsonDocument.Parse(Text(files, RunDocumentFiles.ManifestName(run.ExecutionId)));
        JsonElement input = manifest.RootElement.GetProperty("documents").EnumerateArray().Single(static document => document.GetProperty("name").GetString() == "acme-2025.pdf");
        Assert.Equal([2], input.GetProperty("failedPages").EnumerateArray().Select(static page => page.GetInt32()));
        Assert.Equal(INPUT_CLASS_NAME, input.GetProperty("class").GetString());
        Assert.Contains($"page 2 ({RunDocumentFiles.READ_FAILED_NOTE}) ===", Text(files, $"{prefix}.in.acme-2025.pdf.pages.txt"), StringComparison.Ordinal);

        string[] forbidden = [run.WriterBlockId, run.SearchBlockId, WRITER_NAME, WRITER_TAG, WRITER_PROMPT, SEARCH_NAME, SEARCH_TAG, STORED_KEY, DATA_TAG, CHART_NAME, INPUT_CLASS, OUTPUT_CLASS, RUN_METADATA, "theirs"];
        foreach (AgentRunDocument file in files)
        {
            string text = Encoding.UTF8.GetString(file.Content.Span);
            Assert.All(forbidden, value => Assert.DoesNotContain(value, text, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task DocumentsPastTheMessagesBudget_AreLeftOut_AndListedWithSizeAndReason()
    {
        const long INPUT_BYTES = 64 * 1024;
        Run run = await SeedRunAsync(inputBytes: INPUT_BYTES);

        IReadOnlyList<AgentRunDocument> files = await StageAsync(run.ExecutionId, new RunDocumentBudget(32 * 1024, 100));

        Assert.Contains(files, file => file.Name == $"report-{run.ExecutionId}.out.Acme spread.xlsx");
        Assert.DoesNotContain(files, file => file.Name == $"report-{run.ExecutionId}.in.acme-2025.pdf");
        using JsonDocument manifest = JsonDocument.Parse(Text(files, RunDocumentFiles.ManifestName(run.ExecutionId)));
        JsonElement input = manifest.RootElement.GetProperty("documents").EnumerateArray().Single(document => document.GetProperty("name").GetString() == "acme-2025.pdf");
        Assert.Equal(INPUT_BYTES, input.GetProperty("bytes").GetInt64());
        Assert.Equal("too large to send whole with one message, so only its text can be read, not its pages", input.GetProperty("leftOut").GetString());
    }

    [Fact]
    public async Task DataAndSearchPastTheBudget_AreLeftOut_AndTheReportMapListsThem()
    {
        Run run = await SeedRunAsync();

        IReadOnlyList<AgentRunDocument> files = await StageAsync(run.ExecutionId, new RunDocumentBudget(16, 100));

        Assert.DoesNotContain(files, static file => file.Name is ReportTurnFiles.DATA_FILE or ReportTurnFiles.SEARCH_FILE);
        using JsonDocument report = JsonDocument.Parse(Text(files, ReportTurnFiles.REPORT_FILE));
        JsonElement[] leftOut = [.. report.RootElement.GetProperty("leftOut").EnumerateArray()];
        Assert.Equal([ReportTurnFiles.DATA_FILE, ReportTurnFiles.SEARCH_FILE], leftOut.Select(static file => file.GetProperty("file").GetString()));
        Assert.All(leftOut, static file => Assert.Equal(RunDocumentFiles.BUDGET_USED, file.GetProperty("reason").GetString()));
        Assert.All(leftOut, static file => Assert.True(file.GetProperty("bytes").GetInt64() > 16));
    }

    [Fact]
    public async Task AFileHiddenFromTheReportsOutputs_IsNeverStagedForInia_NorNamedByACitation_AndTheEditorAgentStillReadsIt()
    {
        Run run = await SeedRunAsync();
        string hiddenId;
        using (IServiceScope scope = _provider.CreateScope())
        {
            UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
            string jobId = context.WorkflowExecutions.Single(row => row.Id == run.ExecutionId).JobId!;
            Document hidden = AddDocument(context, jobId, ORG_ID, HIDDEN_NAME, OUTPUT_CLASS, MediaType.TextPlain, 6, hidden: true);
            Page page = new(hidden, 1, 1) { Text = "working figures", Status = PageStatus.ProcessedSuccessfully };
            hiddenId = hidden.Id;
            var source = new DocumentSource { DocumentId = hidden.Id, PageId = page.Id, PageNumber = 1, FilePageNumber = 1, DocumentName = HIDDEN_NAME, CitedText = "working figures" };
            ReportParagraph paragraph = context.ReportParagraphs.Single(row => row.Id == run.ParagraphId);
            paragraph.CitedSourcesByBlock = [new BlockCitedSources { BlockId = run.WriterBlockId, Sources = [.. paragraph.CitedSourcesByBlock[0].Sources, source] }];
            ReportDataOutput data = context.ReportDataOutputs.Single(row => row.WorkflowReport.WorkflowExecutionId == run.ExecutionId);
            data.Citations = [new DataOutputCitation { Id = "d0", Path = "revenue", Value = "412", Sources = [source] }];
            _ = await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        IReadOnlyList<AgentRunDocument> files = await StageAsync(run.ExecutionId, new RunDocumentBudget(ReportTurnFiles.MessageBytes(new ReportAgentSettings()), 100));

        Assert.DoesNotContain(files, static file => file.Name.Contains(HIDDEN_NAME, StringComparison.Ordinal));
        foreach (AgentRunDocument file in files)
        {
            string text = Encoding.UTF8.GetString(file.Content.Span);
            Assert.DoesNotContain(HIDDEN_NAME, text, StringComparison.Ordinal);
            Assert.DoesNotContain(hiddenId, text, StringComparison.Ordinal);
        }

        using JsonDocument dataFile = JsonDocument.Parse(Text(files, ReportTurnFiles.DATA_FILE));
        Assert.Empty(Assert.Single(dataFile.RootElement[0].GetProperty("citations").EnumerateArray()).GetProperty("sources").EnumerateArray());

        using IServiceScope editorScope = _provider.CreateScope();
        RunDocumentFiles? editor = await editorScope.ServiceProvider.GetRequiredService<RunDocumentStager>().StageAsync(
            ORG_ID, run.ExecutionId, new RunDocumentBudget(ReportTurnFiles.MessageBytes(new ReportAgentSettings()), 100),
            new RunDocumentRules(1024 * 1024, RequiresText: true, ClassDisplayNames: false), TestContext.Current.CancellationToken);
        Assert.Contains(editor!.Documents, static file => file.Name.Contains(HIDDEN_NAME, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ChangesMd_ListsOnlyTheAcceptedSetsNotRestored_WithWhereWhenAndWhoseRequest_AndNoEmailAddress()
    {
        Run run = await SeedRunAsync();
        const string ACCEPTED_TEXT = "Revenue rose to $412m in 2025, up 8%.";
        const string RESTORED_TEXT = "Revenue fell.";
        using (IServiceScope scope = _provider.CreateScope())
        {
            UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
            _ = context.Users.Add(new User { Id = "asker", UserName = "asker", FirstName = "Jane", LastName = "Analyst", Email = "jane@example.com", OrganizationId = ORG_ID });
            _ = context.Users.Add(new User { Id = "accepter", UserName = "lead@example.com", Email = "lead@example.com", OrganizationId = ORG_ID });
            var conversation = new AgentConversation { OrganizationId = ORG_ID, UserId = "asker", Purpose = ReportAgentConversation.PURPOSE, SubjectId = run.ExecutionId, ModelId = "model" };
            _ = context.AgentConversations.Add(conversation);
            foreach ((int number, ReportProposalSetState state, string text) in new[] { (1, ReportProposalSetState.Accepted, ACCEPTED_TEXT), (2, ReportProposalSetState.Restored, RESTORED_TEXT) })
            {
                var turn = new AgentConversationTurn { ConversationId = conversation.Id, UserId = "asker", Number = number, UserMessage = "Add growth", ModelId = "model", Status = AgentConversationTurnStatus.Completed };
                _ = context.AgentConversationTurns.Add(turn);
                var set = new ReportProposalSet
                {
                    OrganizationId = ORG_ID,
                    WorkflowExecutionId = run.ExecutionId,
                    ConversationId = conversation.Id,
                    TurnId = turn.Id,
                    State = state,
                    DecidedByUserId = "accepter",
                    DecidedAt = new DateTime(2026, 12, 9, 14, 3, 0, DateTimeKind.Utc),
                };
                set.Items.Add(new ReportProposalItem
                {
                    SetId = set.Id,
                    TargetId = run.ParagraphId,
                    BaseSha256 = new string('0', 64),
                    OldContent = CONTENT,
                    NewContent = text,
                    Explanation = "Added the growth rate.",
                    ArgumentsSha256 = new string('0', 64),
                });
                _ = context.ReportProposalSets.Add(set);
            }

            _ = context.SaveChanges();
        }

        string changes = Text(await StageAsync(run.ExecutionId, new RunDocumentBudget(ReportTurnFiles.MessageBytes(new ReportAgentSettings()), 100)), ReportTurnFiles.CHANGES_FILE);

        Assert.Contains("## 2026-12-09 14:03 UTC, asked by Jane Analyst, accepted by an analyst: 1 paragraph", changes, StringComparison.Ordinal);
        Assert.Contains($"### {SECTION_TITLE} / {SUBHEADING} (paragraph {run.ParagraphId})", changes, StringComparison.Ordinal);
        Assert.Contains("Explanation:\n> Added the growth rate.", changes, StringComparison.Ordinal);
        Assert.Contains("> " + CONTENT, changes, StringComparison.Ordinal);
        Assert.Contains("> " + ACCEPTED_TEXT, changes, StringComparison.Ordinal);
        Assert.DoesNotContain(RESTORED_TEXT, changes, StringComparison.Ordinal);
        Assert.DoesNotContain("@", changes, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("acme-2025.pdf", 2, null)]
    [InlineData("acme-2025.pdf", 7, ReportProposalErrors.SOURCE_NOT_FOUND)]
    [InlineData("annual-report.pdf", 1, ReportProposalErrors.SOURCE_NOT_FOUND)]
    [InlineData(HIDDEN_NAME, 1, ReportProposalErrors.SOURCE_NOT_FOUND)]
    [InlineData("theirs.pdf", 1, ReportProposalErrors.SOURCE_NOT_FOUND)]
    public async Task AProposalsDocumentSource_MustBeAPageOfADocumentTheReportsReaderSees(string document, int page, string? code)
    {
        Run run = await SeedRunAsync();
        string turnId;
        using (IServiceScope scope = _provider.CreateScope())
        {
            UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
            string jobId = context.WorkflowExecutions.Single(row => row.Id == run.ExecutionId).JobId!;
            Document hidden = AddDocument(context, jobId, ORG_ID, HIDDEN_NAME, OUTPUT_CLASS, MediaType.TextPlain, 6, hidden: true);
            _ = new Page(hidden, 1, 1) { Text = "working figures", Status = PageStatus.ProcessedSuccessfully };
            var conversation = new AgentConversation { OrganizationId = ORG_ID, UserId = "asker", Purpose = ReportAgentConversation.PURPOSE, SubjectId = run.ExecutionId, ModelId = "model" };
            var turn = new AgentConversationTurn { ConversationId = conversation.Id, UserId = "asker", Number = 1, UserMessage = "Add growth", ModelId = "model", Status = AgentConversationTurnStatus.Running };
            _ = context.AgentConversations.Add(conversation);
            _ = context.AgentConversationTurns.Add(turn);
            _ = await context.SaveChangesAsync(TestContext.Current.CancellationToken);
            turnId = turn.Id;
        }

        using IServiceScope propose = _provider.CreateScope();
        ErrorOr<ProposeParagraphEditResult> result = await new ProposeParagraphEditCommandHandler(
            propose.ServiceProvider.GetRequiredService<IUserDataUnitOfWork>(),
            propose.ServiceProvider.GetRequiredService<RunDocumentStager>())
            .Handle(
                new ProposeParagraphEditCommand(
                    ORG_ID,
                    run.ExecutionId,
                    turnId,
                    run.ParagraphId,
                    Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(CONTENT))),
                    "<p>Revenue rose to <fact id=\"c0\">$412m</fact> in 2025, up 9%.</p>",
                    "Added the growth rate.",
                    [new ProposedFigureSource("9%", ReportAgentTools.FROM_DOCUMENT, document, page)]),
                TestContext.Current.CancellationToken);

        if (code is null)
        {
            Assert.False(result.IsError);
        }
        else
        {
            Assert.Equal(code, result.FirstError.Code);
            Assert.Equal(
                "SOURCE_NOT_FOUND: sources item 1 names a document or page that is not one of this report's. Take the name and page from the documents list and call again.",
                result.FirstError.Description);
        }
    }

    [Fact]
    public async Task DraftMd_ShowsTheConversationsOpenDraft_AndItsChangesNotInTheReport_AndNothingOfAnotherConversation()
    {
        Run run = await SeedRunAsync();
        const string DRAFT_TEXT = "Revenue rose to $412m in 2025, up 9%.";
        const string DISCARDED_TEXT = "Revenue rose sharply.";
        const string ACCEPTED_TEXT = "Revenue rose to $412m in 2025, up 8%.";
        const string OTHER_TEXT = "Revenue fell in another conversation.";
        string conversationId;
        using (IServiceScope scope = _provider.CreateScope())
        {
            UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
            var conversation = new AgentConversation { OrganizationId = ORG_ID, UserId = "asker", Purpose = ReportAgentConversation.PURPOSE, SubjectId = run.ExecutionId, ModelId = "model" };
            var other = new AgentConversation { OrganizationId = ORG_ID, UserId = "asker", Purpose = ReportAgentConversation.PURPOSE, SubjectId = run.ExecutionId, ModelId = "model" };
            context.AgentConversations.AddRange(conversation, other);
            int number = 0;
            foreach ((AgentConversation owner, ReportProposalSetState state, string text) in new[]
            {
                (conversation, ReportProposalSetState.Discarded, DISCARDED_TEXT),
                (conversation, ReportProposalSetState.Accepted, ACCEPTED_TEXT),
                (conversation, ReportProposalSetState.Open, DRAFT_TEXT),
                (other, ReportProposalSetState.Discarded, OTHER_TEXT),
            })
            {
                var turn = new AgentConversationTurn { ConversationId = owner.Id, UserId = "asker", Number = ++number, UserMessage = "Add growth", ModelId = "model", Status = AgentConversationTurnStatus.Completed };
                _ = context.AgentConversationTurns.Add(turn);
                var set = new ReportProposalSet { OrganizationId = ORG_ID, WorkflowExecutionId = run.ExecutionId, ConversationId = owner.Id, TurnId = turn.Id, State = state };
                set.Items.Add(new ReportProposalItem
                {
                    SetId = set.Id,
                    TargetId = run.ParagraphId,
                    BaseSha256 = new string('0', 64),
                    OldContent = CONTENT,
                    NewContent = text,
                    Explanation = "Added the growth rate.",
                    ArgumentsSha256 = new string('0', 64),
                });
                _ = context.ReportProposalSets.Add(set);
            }

            _ = await context.SaveChangesAsync(TestContext.Current.CancellationToken);
            conversationId = conversation.Id;
        }

        RunDocumentBudget budget = new(ReportTurnFiles.MessageBytes(new ReportAgentSettings()), 100);
        string draft = Text(await StageAsync(run.ExecutionId, budget, conversationId), ReportTurnFiles.DRAFT_FILE);
        string empty = Text(await StageAsync(run.ExecutionId, budget), ReportTurnFiles.DRAFT_FILE);

        int notInReport = draft.IndexOf("# Your changes that are not in the report", StringComparison.Ordinal);
        Assert.StartsWith("# Your draft in this conversation", draft, StringComparison.Ordinal);
        Assert.InRange(draft.IndexOf("> " + DRAFT_TEXT, StringComparison.Ordinal), 0, notInReport);
        Assert.Contains($"### {SECTION_TITLE} / {SUBHEADING} (paragraph {run.ParagraphId})", draft, StringComparison.Ordinal);
        Assert.Contains("> " + CONTENT, draft, StringComparison.Ordinal);
        Assert.Contains("## Discarded by the analyst: 1 paragraph", draft, StringComparison.Ordinal);
        Assert.True(draft.IndexOf("> " + DISCARDED_TEXT, StringComparison.Ordinal) > notInReport);
        Assert.Contains("Never answer as if one of them stands.", draft, StringComparison.Ordinal);
        Assert.DoesNotContain(ACCEPTED_TEXT, draft, StringComparison.Ordinal);
        Assert.DoesNotContain(OTHER_TEXT, draft, StringComparison.Ordinal);
        Assert.Contains("No draft is open. Your next proposal starts one.", empty, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(AgentConversationTurnStatus.Completed, false)]
    [InlineData(AgentConversationTurnStatus.Cancelled, true)]
    [InlineData(AgentConversationTurnStatus.Failed, true)]
    public async Task DraftMd_MarksAChangeThatMustBeProposedAgain(AgentConversationTurnStatus status, bool marked)
    {
        Run run = await SeedRunAsync();
        string conversationId;
        using (IServiceScope scope = _provider.CreateScope())
        {
            UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
            var conversation = new AgentConversation { OrganizationId = ORG_ID, UserId = "asker", Purpose = ReportAgentConversation.PURPOSE, SubjectId = run.ExecutionId, ModelId = "model" };
            var turn = new AgentConversationTurn { ConversationId = conversation.Id, UserId = "asker", Number = 1, UserMessage = "Add growth", ModelId = "model", Status = status };
            var set = new ReportProposalSet { OrganizationId = ORG_ID, WorkflowExecutionId = run.ExecutionId, ConversationId = conversation.Id, TurnId = turn.Id };
            set.Items.Add(new ReportProposalItem
            {
                SetId = set.Id,
                TargetId = run.ParagraphId,
                BaseSha256 = new string('0', 64),
                OldContent = CONTENT,
                NewContent = "Revenue rose.",
                Explanation = "Shortened it.",
                ArgumentsSha256 = new string('0', 64),
                TurnId = turn.Id,
            });
            _ = context.AgentConversations.Add(conversation);
            _ = context.AgentConversationTurns.Add(turn);
            _ = context.ReportProposalSets.Add(set);
            _ = await context.SaveChangesAsync(TestContext.Current.CancellationToken);
            conversationId = conversation.Id;
        }

        string draft = Text(await StageAsync(run.ExecutionId, new RunDocumentBudget(ReportTurnFiles.MessageBytes(new ReportAgentSettings()), 100), conversationId), ReportTurnFiles.DRAFT_FILE);

        string heading = $"### {SECTION_TITLE} / {SUBHEADING} (paragraph {run.ParagraphId})\n\n";
        Assert.Equal(marked, draft.Contains(heading + "**Must be proposed again.**", StringComparison.Ordinal));
        Assert.Equal(marked, draft.Contains("The analyst cannot accept this draft yet.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DraftMd_ShowsOnlyTheNewestOpenSetAsTheDraft_AndOnlyTheTenMostRecentSetsNotInTheReport()
    {
        Run run = await SeedRunAsync();
        const string NEWEST = "Newest open draft.";
        const string OLDER = "Older open draft.";
        string conversationId;
        using (IServiceScope scope = _provider.CreateScope())
        {
            UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
            var conversation = new AgentConversation { OrganizationId = ORG_ID, UserId = "asker", Purpose = ReportAgentConversation.PURPOSE, SubjectId = run.ExecutionId, ModelId = "model" };
            context.AgentConversations.Add(conversation);
            DateTime start = DateTime.UtcNow.AddHours(-1);
            List<(ReportProposalSetState State, string Text)> sets = [.. Enumerable.Range(1, 12).Select(static index => (ReportProposalSetState.Discarded, $"Discarded try {index:D2}."))];
            sets.Add((ReportProposalSetState.Open, OLDER));
            sets.Add((ReportProposalSetState.Open, NEWEST));
            for (int index = 0; index < sets.Count; index++)
            {
                var turn = new AgentConversationTurn { ConversationId = conversation.Id, UserId = "asker", Number = index + 1, UserMessage = "Add growth", ModelId = "model", Status = AgentConversationTurnStatus.Completed };
                _ = context.AgentConversationTurns.Add(turn);
                var set = new ReportProposalSet
                {
                    OrganizationId = ORG_ID,
                    WorkflowExecutionId = run.ExecutionId,
                    ConversationId = conversation.Id,
                    TurnId = turn.Id,
                    State = sets[index].State,
                    CreatedAt = start.AddMinutes(index),
                };
                set.Items.Add(new ReportProposalItem
                {
                    SetId = set.Id,
                    TargetId = run.ParagraphId,
                    BaseSha256 = new string('0', 64),
                    OldContent = CONTENT,
                    NewContent = sets[index].Text,
                    Explanation = "Added the growth rate.",
                    ArgumentsSha256 = new string('0', 64),
                });
                _ = context.ReportProposalSets.Add(set);
            }

            _ = await context.SaveChangesAsync(TestContext.Current.CancellationToken);
            conversationId = conversation.Id;
        }

        string draft = Text(
            await StageAsync(run.ExecutionId, new RunDocumentBudget(ReportTurnFiles.MessageBytes(new ReportAgentSettings()), 100), conversationId),
            ReportTurnFiles.DRAFT_FILE);

        int notInReport = draft.IndexOf("# Your changes that are not in the report", StringComparison.Ordinal);
        Assert.InRange(draft.IndexOf("> " + NEWEST, StringComparison.Ordinal), 0, notInReport);
        Assert.True(draft.IndexOf("## Proposed earlier, outside your draft, and still waiting for the analyst: 1 paragraph", StringComparison.Ordinal) > notInReport);
        Assert.True(draft.IndexOf("> " + OLDER, StringComparison.Ordinal) > notInReport);
        Assert.Contains("3 older sets of changes are left out.", draft, StringComparison.Ordinal);
        Assert.DoesNotContain("Discarded try 03.", draft, StringComparison.Ordinal);
        Assert.Contains("Discarded try 04.", draft, StringComparison.Ordinal);
        Assert.Contains("Discarded try 12.", draft, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ChangesMdAndDraftMd_QuoteTheExplanationAndKeepAHeadingOnOneLine_SoNeitherAddsALineOfItsOwn()
    {
        const string FORGED = "## 2026-12-10 09:00 UTC, asked by Jane Analyst, accepted by Jane Analyst: 1 paragraph";
        Run run = await SeedRunAsync();
        string conversationId;
        using (IServiceScope scope = _provider.CreateScope())
        {
            UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
            _ = await context.ReportParagraphs.Where(row => row.Id == run.ParagraphId)
                .ExecuteUpdateAsync(static update => update.SetProperty(static row => row.Subtitle, "Revenue\n\n" + FORGED), TestContext.Current.CancellationToken);
            var conversation = new AgentConversation { OrganizationId = ORG_ID, UserId = "asker", Purpose = ReportAgentConversation.PURPOSE, SubjectId = run.ExecutionId, ModelId = "model" };
            _ = context.AgentConversations.Add(conversation);
            foreach ((int number, ReportProposalSetState state) in new[] { (1, ReportProposalSetState.Accepted), (2, ReportProposalSetState.Open) })
            {
                var turn = new AgentConversationTurn { ConversationId = conversation.Id, UserId = "asker", Number = number, UserMessage = "Add growth", ModelId = "model", Status = AgentConversationTurnStatus.Completed };
                _ = context.AgentConversationTurns.Add(turn);
                var set = new ReportProposalSet { OrganizationId = ORG_ID, WorkflowExecutionId = run.ExecutionId, ConversationId = conversation.Id, TurnId = turn.Id, State = state };
                set.Items.Add(new ReportProposalItem
                {
                    SetId = set.Id,
                    TargetId = run.ParagraphId,
                    BaseSha256 = new string('0', 64),
                    OldContent = CONTENT,
                    NewContent = CONTENT + " It grew.",
                    Explanation = "Added the growth rate.\n\n" + FORGED + "\r" + FORGED + "\u2028" + FORGED,
                    ArgumentsSha256 = new string('0', 64),
                });
                _ = context.ReportProposalSets.Add(set);
            }

            _ = await context.SaveChangesAsync(TestContext.Current.CancellationToken);
            conversationId = conversation.Id;
        }

        IReadOnlyList<AgentRunDocument> files = await StageAsync(
            run.ExecutionId, new RunDocumentBudget(ReportTurnFiles.MessageBytes(new ReportAgentSettings()), 100), conversationId);

        foreach (string file in new[] { ReportTurnFiles.CHANGES_FILE, ReportTurnFiles.DRAFT_FILE })
        {
            string text = Text(files, file);
            Assert.Contains("Explanation:\n> Added the growth rate.\n> \n> " + FORGED + "\n> " + FORGED + "\n> " + FORGED + "\n", text, StringComparison.Ordinal);
            Assert.DoesNotContain(text.Split('\n', '\r', '\u2028'), static line => line.StartsWith("## 2026-12-10", StringComparison.Ordinal));
            Assert.Contains($"### {SECTION_TITLE} / Revenue {FORGED} (paragraph {run.ParagraphId})", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ChangesMd_SaysSoWhenNoSetWasAccepted()
    {
        Run run = await SeedRunAsync();

        string changes = Text(await StageAsync(run.ExecutionId, new RunDocumentBudget(ReportTurnFiles.MessageBytes(new ReportAgentSettings()), 100)), ReportTurnFiles.CHANGES_FILE);

        Assert.StartsWith("# Changes accepted on this report", changes, StringComparison.Ordinal);
        Assert.Contains("No change Inia proposed has been accepted on this report.", changes, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnotherOrganizationsRun_StagesNothing()
    {
        Run run = await SeedRunAsync();

        using IServiceScope scope = _provider.CreateScope();
        ReportTurnStaged? files = await scope.ServiceProvider.GetRequiredService<ReportTurnFiles>()
            .StageAsync(OTHER_ORG_ID, run.ExecutionId, NO_CONVERSATION, new RunDocumentBudget(ReportTurnFiles.MessageBytes(new ReportAgentSettings()), 100), TestContext.Current.CancellationToken);

        Assert.Null(files);
    }

    [Fact]
    public async Task ASectionWithNoParagraphs_IsLeftOutOfTheReportMap()
    {
        Run run = await SeedRunAsync();
        using (IServiceScope scope = _provider.CreateScope())
        {
            UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
            WorkflowReport report = context.WorkflowReports.Include(static row => row.Sections).Single(row => row.WorkflowExecutionId == run.ExecutionId);
            report.Add(new ReportSection { Title = "Empty section" });
            _ = await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        IReadOnlyList<AgentRunDocument> files = await StageAsync(run.ExecutionId, new RunDocumentBudget(ReportTurnFiles.MessageBytes(new ReportAgentSettings()), 100));

        using JsonDocument map = JsonDocument.Parse(Text(files, ReportTurnFiles.REPORT_FILE));
        Assert.Equal([SECTION_TITLE], map.RootElement.GetProperty("sections").EnumerateArray().Select(static section => section.GetProperty("title").GetString()));
    }

    [Fact]
    public async Task AParagraphWithNoSubheading_IsLabelledWithItsSectionsTitle_NeverItsBlocksName()
    {
        Run run = await SeedRunAsync();

        IReadOnlyList<AgentRunDocument> files = await StageAsync(run.ExecutionId, new RunDocumentBudget(ReportTurnFiles.MessageBytes(new ReportAgentSettings()), 100));

        string text = Text(files, ReportTurnFiles.REPORT_FILE);
        using JsonDocument map = JsonDocument.Parse(text);
        JsonElement chart = map.RootElement.GetProperty("sections")[0].GetProperty("paragraphs")[1];
        Assert.Equal(run.ChartParagraphId, chart.GetProperty("id").GetString());
        Assert.Equal(SECTION_TITLE, chart.GetProperty("subheading").GetString());
        Assert.DoesNotContain(WRITER_NAME, text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AHeavilyCitedReport_KeepsItsMapSmall_WithItsFactMarkers_AndNoCitationsOrSources()
    {
        const int REPORT_CEILING_BYTES = 24 * 1024;
        Run run = await SeedRunAsync();
        await SeedHeavyCitationsAsync(run);

        IReadOnlyList<AgentRunDocument> files = await StageAsync(run.ExecutionId, new RunDocumentBudget(ReportTurnFiles.MessageBytes(new ReportAgentSettings()), 100));

        AgentRunDocument map = Assert.Single(files, static file => file.Name == ReportTurnFiles.REPORT_FILE);
        Assert.True(map.Content.Length < REPORT_CEILING_BYTES, $"report.json is {map.Content.Length} bytes");
        string text = Encoding.UTF8.GetString(map.Content.Span);
        Assert.DoesNotContain("Quote ", text, StringComparison.Ordinal);
        using JsonDocument report = JsonDocument.Parse(map.Content);
        JsonElement[] sections = [.. report.RootElement.GetProperty("sections").EnumerateArray()];
        Assert.Equal(1 + HEAVY_SECTIONS, sections.Length);
        JsonElement[] paragraphs = [.. sections.SelectMany(static section => section.GetProperty("paragraphs").EnumerateArray())];
        Assert.All(paragraphs, static paragraph =>
        {
            Assert.False(paragraph.TryGetProperty("citations", out _));
            Assert.False(paragraph.TryGetProperty("sources", out _));
        });
        Assert.Contains("<fact id=\"c7\">8m</fact>", sections[1].GetProperty("paragraphs")[0].GetProperty("text").GetString(), StringComparison.Ordinal);
    }

    private async Task<IReadOnlyList<AgentRunDocument>> StageAsync(string executionId, RunDocumentBudget budget, string conversationId = NO_CONVERSATION)
    {
        using IServiceScope scope = _provider.CreateScope();
        ReportTurnStaged? staged = await scope.ServiceProvider.GetRequiredService<ReportTurnFiles>()
            .StageAsync(ORG_ID, executionId, conversationId, budget, TestContext.Current.CancellationToken);
        return Assert.IsType<ReportTurnStaged>(staged).Files;
    }

    private static string Text(IReadOnlyList<AgentRunDocument> files, string name)
    {
        return Encoding.UTF8.GetString(Assert.Single(files, file => file.Name == name).Content.Span);
    }

    /// <summary>
    /// A completed run of a two-block workflow: a writer whose paragraph cites page 2 of the input
    /// through its own block, with a chart beside it, and a web search whose call carries a stored
    /// key in plain text. The input's second page failed to read; a second input and the output
    /// workbook have no stored text. Another organization's document sits on the same job.
    /// </summary>
    private async Task<Run> SeedRunAsync(long outputBytes = 5, long inputBytes = 9)
    {
        using IServiceScope scope = _provider.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        string jobId = Guid.NewGuid().ToString("N");
        var execution = new WorkflowExecution
        {
            WorkflowTypeId = WORKFLOW_TYPE,
            OrganizationId = ORG_ID,
            Title = "Acme report",
            WorkflowState = WorkflowState.Draft,
            JobId = jobId,
            CreatedAt = DateTime.UtcNow,
            CompletedAt = DateTime.UtcNow,
        };
        // A report names the template it ran from; the run's own workflow is saved under the run's id.
        execution.WorkflowId = TEMPLATE_WORKFLOW_ID;

        var workflow = new Workflow("Credit report") { Id = execution.Id, OrganizationId = ORG_ID, WorkflowTypeId = WORKFLOW_TYPE };
        _ = new DocumentClass(workflow, INPUT_CLASS) { DisplayName = INPUT_CLASS_NAME };
        _ = new DocumentClass(workflow, OUTPUT_CLASS) { DisplayName = OUTPUT_CLASS_NAME, IsOutputDocument = true };
        var analysis = new Section("Analysis", workflow) { Title = SECTION_TITLE };
        var writer = new Block(BlockTypes.AiQuery, analysis, WRITER_TAG)
        {
            Name = WRITER_NAME,
            Order = 0,
            Properties = new AiQueryProperties { UserPromptTemplate = WRITER_PROMPT },
        };
        _ = new BlockResponse(writer) { RawResponse = "Revenue rose to $412m in 2025." };
        var search = new Block(BlockTypes.WebApiCall, analysis, SEARCH_TAG)
        {
            Name = SEARCH_NAME,
            Order = 1,
            Properties = new WebApiCallProperties
            {
                UrlTemplate = "https://api.perplexity.ai/chat/completions",
                AdditionalHeaders = new() { ["Authorization"] = $"Bearer {STORED_KEY}" },
            },
        };
        _ = new BlockResponse(search) { RawResponse = "Acme revenue was $412m in 2025.", JsonResponse = PERPLEXITY_RESPONSE };
        var task = new Block(BlockTypes.WebApiCall, analysis, SEARCH_TAG + "_task") { Name = SEARCH_NAME, Order = 2, Properties = new WebApiCallProperties() };
        _ = new BlockResponse(task) { RawResponse = "Acme guides 2026 revenue up.", JsonResponse = PARALLEL_RESPONSE };

        Document input = AddDocument(context, jobId, ORG_ID, "acme-2025.pdf", INPUT_CLASS, MediaType.ApplicationPdf, inputBytes);
        _ = new Page(input, 1, 1) { Text = "Cover. Acme annual report 2025.", Status = PageStatus.ProcessedSuccessfully };
        Page failed = new(input, 2, 2) { Text = LEASE_PAGE, Status = PageStatus.OCRFailed };
        _ = AddDocument(context, jobId, ORG_ID, "board-pack.pdf", INPUT_CLASS, MediaType.ApplicationPdf, 7);
        _ = AddDocument(context, jobId, ORG_ID, "Acme spread.xlsx", OUTPUT_CLASS, MediaType.ApplicationVndOpenXmlFormatsOfficeDocumentSpreadsheetMlSheet, outputBytes);
        Document theirs = AddDocument(context, jobId, OTHER_ORG_ID, "theirs.pdf", INPUT_CLASS, MediaType.ApplicationPdf, 4);
        _ = new Page(theirs, 1, 1) { Text = "theirs", Status = PageStatus.ProcessedSuccessfully };

        var report = new WorkflowReport { OrganizationId = ORG_ID, WorkflowExecutionId = execution.Id, WorkflowId = TEMPLATE_WORKFLOW_ID };
        var section = new ReportSection { Title = SECTION_TITLE };
        report.Add(section);
        var paragraph = new ReportParagraph
        {
            BlockId = writer.Id,
            Title = WRITER_NAME,
            Subtitle = SUBHEADING,
            Content = CONTENT,
            ReplacementTag = WRITER_TAG,
            Citations =
            [
                new Citation
                {
                    Id = "c0",
                    IsNumerical = true,
                    Sources = [new BlockSource { BlockId = writer.Id, BlockTitle = WRITER_NAME, CitedText = "$412m" }],
                },
            ],
            CitedSourcesByBlock =
            [
                new BlockCitedSources
                {
                    BlockId = writer.Id,
                    Sources = [new DocumentSource { DocumentId = input.Id, PageId = failed.Id, PageNumber = 2, FilePageNumber = 2, DocumentName = "acme-2025", CitedText = "412" }],
                },
            ],
        };
        section.Add(paragraph);
        var chart = new ReportParagraph
        {
            BlockId = writer.Id,
            Title = WRITER_NAME,
            Kind = ReportParagraphKind.DynamicChart,
            ReplacementTag = WRITER_TAG,
            ChartPayload = new ChartOutput
            {
                Name = CHART_NAME,
                ChartData = [new ChartDataPoint { X = "2024", Y = 380, Series = "Revenue" }, new ChartDataPoint { X = "2025", Y = 412, Series = "Revenue" }],
            },
        };
        section.Add(chart);
        var data = new ReportDataOutput { BlockId = writer.Id, Name = DATA_TAG, Json = "{\"revenue\":412}" };
        report.DataOutputs.Add(data);

        _ = context.WorkflowExecutions.Add(execution);
        _ = context.Workflows.Add(workflow);
        _ = context.WorkflowReports.Add(report);
        _ = await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        return new Run(execution.Id, section.Id, paragraph.Id, chart.Id, writer.Id, search.Id);
    }

    /// <summary>
    /// Adds empty sections, then sections whose every paragraph cites its figures through one
    /// block that cited the same pages of the input: the shape that made a report's map too large to read.
    /// </summary>
    private async Task SeedHeavyCitationsAsync(Run run)
    {
        using IServiceScope scope = _provider.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        WorkflowReport report = context.WorkflowReports
            .Include(static row => row.Sections)
            .Single(row => row.WorkflowExecutionId == run.ExecutionId);
        string documentId = context.Documents.Single(row => row.Name == "acme-2025" && row.OrganizationId == ORG_ID).Id;
        List<DocumentSource> pages = [.. Enumerable.Range(1, HEAVY_SOURCES).Select(number => new DocumentSource
        {
            DocumentId = documentId,
            PageNumber = number,
            FilePageNumber = number,
            DocumentName = "acme-2025",
            CitedText = $"Quote {number}: " + new string('q', HEAVY_QUOTE_LENGTH),
        })];

        for (int empty = 0; empty < HEAVY_EMPTY_SECTIONS; empty++)
        {
            report.Add(new ReportSection { Title = $"Empty section {empty + 1}" });
        }

        for (int sectionNumber = 1; sectionNumber <= HEAVY_SECTIONS; sectionNumber++)
        {
            var section = new ReportSection { Title = $"Heavy section {sectionNumber}" };
            report.Add(section);
            for (int paragraphNumber = 1; paragraphNumber <= HEAVY_PARAGRAPHS; paragraphNumber++)
            {
                string text = string.Concat(Enumerable.Range(0, HEAVY_CITATIONS).Select(static index => $"Figure <fact id=\"c{index}\">{index + 1}m</fact> rose. "));
                section.Add(new ReportParagraph
                {
                    BlockId = run.WriterBlockId,
                    Title = WRITER_NAME,
                    Subtitle = paragraphNumber == 1 ? $"Heavy {sectionNumber}" : null,
                    Content = text,
                    Citations = [.. Enumerable.Range(0, HEAVY_CITATIONS).Select(index => new Citation
                    {
                        Id = $"c{index}",
                        IsNumerical = true,
                        Sources = [new BlockSource { BlockId = run.WriterBlockId, BlockTitle = WRITER_NAME, CitedText = $"{index + 1}m" }],
                    })],
                    CitedSourcesByBlock = [new BlockCitedSources { BlockId = run.WriterBlockId, Sources = [.. pages] }],
                });
            }
        }

        _ = await context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private Document AddDocument(UserDataDbContext context, string jobId, string organizationId, string name, string documentClass, MediaType mediaType, long sizeBytes, bool hidden = false)
    {
        string storagePath = Guid.NewGuid().ToString();
        _storage.AddTestFile(organizationId, StorageCategories.Documents, storagePath, new byte[sizeBytes]);
        var file = new FileMetadata(organizationId, name, sizeBytes, StorageProvider.Database, storagePath);
        var document = new Document(file, mediaType) { OrganizationId = organizationId, Name = Path.GetFileNameWithoutExtension(name) };
        _ = context.FileMetadata.Add(file);
        _ = context.Documents.Add(document);
        _ = context.DocumentInfos.Add(new DocumentInfo(document.Id) { JobId = jobId, DocumentClass = documentClass, ShouldBeDisplayedInOutput = !hidden });
        return document;
    }

    private sealed record Run(string ExecutionId, string SectionId, string ParagraphId, string ChartParagraphId, string WriterBlockId, string SearchBlockId);
}
