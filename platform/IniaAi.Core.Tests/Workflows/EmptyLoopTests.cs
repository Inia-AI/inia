using IniaAi.Configuration;
using IniaAi.Core.Tests.Workflows.Scheduling.Helpers;
using IniaAi.Core.Workflows;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Entities.Workflows;
using IniaAi.Domain.Entities.Workflows.Blocks.Properties;
using IniaAi.Domain.Entities.Workflows.Enums;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Block = IniaAi.Domain.Entities.Workflows.Blocks.Block;
using static IniaAi.Core.Tests.Workflows.Scheduling.Helpers.VerifiedGroupRuns;

namespace IniaAi.Core.Tests.Workflows;

/// <summary>
/// A loop whose list resolves to no items, or that has no list title, runs none of its blocks:
/// its first and last blocks and its body are skipped with the reason in the execution log, and a
/// later block that reads the body gets the no-data text.
/// </summary>
public class EmptyLoopTests : IClassFixture<WorkflowsFixture<EmptyLoopTests>>
{
    private const string LIST_TITLE = "Funds";
    private const string LOOP_START = "Loop over funds";
    private const string BODY = "Fund note";
    private const string LOOP_END = "End of loop";
    private const string AFTER = "Summary";

    private readonly IServiceProvider _sp;

    public EmptyLoopTests(WorkflowsFixture<EmptyLoopTests> fixture, ITestOutputHelper testOutputHelper)
    {
        _sp = fixture.BuildTestServiceProvider(testOutputHelper);
    }

    private static Workflow BuildLoop(string id, string? listTitle, string? loopedListTemplate)
    {
        Workflow root = new() { Id = $"{id}-root", Title = id };
        Section section = new("Per fund", root) { Id = $"{id}-section", Title = "Per fund", Order = 0 };
        _ = new Block(BlockTypes.LoopStart, section, replacementTag: "loop_start")
        {
            Id = $"{id}-loop-start",
            Name = LOOP_START,
            Properties = new LoopStartProperties { ListTitle = listTitle, LoopedListTemplate = loopedListTemplate },
        };
        _ = new Block(BlockTypes.Merge, section, replacementTag: "fund_note")
        {
            Id = $"{id}-body",
            Name = BODY,
            Properties = new MergeProperties { TextTemplate = $"Note on {{{LIST_TITLE}}}" },
        };
        _ = new Block(BlockTypes.LoopEnd, section, replacementTag: "loop_end") { Id = $"{id}-loop-end", Name = LOOP_END };
        _ = new Block(BlockTypes.Merge, section, replacementTag: "summary")
        {
            Id = $"{id}-after",
            Name = AFTER,
            Properties = new MergeProperties { TextTemplate = "Notes: {fund_note}" },
        };

        return root;
    }

    private async Task<string> RunAsync(Workflow workflow)
    {
        WorkflowHandler handler = TestWorkflowHandlers.BuildWithScheduler(_sp, maxBlockParallelism: 1);

        await TestWorkflowRuns.RunWithOutputAsync(_sp, handler, workflow, TestContext.Current.CancellationToken);

        return handler.WorkflowExecutionId!;
    }

    private List<WorkflowExecutionLog> AllLogs(string executionId)
    {
        IDbContextFactory<UserDataDbContext> factory = _sp.GetRequiredService<IDbContextFactory<UserDataDbContext>>();
        using UserDataDbContext read = factory.CreateDbContext();

        return [.. read.Set<WorkflowExecutionLog>().AsNoTracking().Where(log => log.WorkflowExecutionId == executionId)];
    }

    private void AssertTheLoopRanNoBlock(string executionId, string reason)
    {
        foreach (string loopBlock in new[] { LOOP_START, BODY, LOOP_END })
        {
            WorkflowExecutionLog log = Assert.Single(ReadLogs(_sp, executionId, loopBlock));
            Assert.Equal(BlockExecutionStatus.Skipped, log.Status);
            Assert.Equal(reason, log.Error);
        }

        Assert.DoesNotContain(AllLogs(executionId), log => log.Status == BlockExecutionStatus.Failed);

        string noData = _sp.GetRequiredService<IOptions<PlatformSettings>>().Value.IniaAi.NoDataForPlaceHolderText;
        WorkflowExecutionLog after = Assert.Single(ReadLogs(_sp, executionId, AFTER));
        Assert.Equal(BlockExecutionStatus.Completed, after.Status);
        Assert.Equal($"Notes: {noData}", after.Output);
    }

    [Fact]
    public async Task AListThatResolvesToNoLines_RunsNoBlockOfTheLoop()
    {
        Workflow workflow = BuildLoop("empty-loop-lines", LIST_TITLE, "\n\r\n");

        string executionId = await RunAsync(workflow);

        AssertTheLoopRanNoBlock(executionId, WorkflowHandler.EMPTY_LOOP_SKIP_REASON);
    }

    [Fact]
    public async Task AnEmptyListTemplate_RunsNoBlockOfTheLoop()
    {
        Workflow workflow = BuildLoop("empty-loop-template", LIST_TITLE, loopedListTemplate: null);

        string executionId = await RunAsync(workflow);

        AssertTheLoopRanNoBlock(executionId, WorkflowHandler.EMPTY_LOOP_SKIP_REASON);
    }

    [Fact]
    public async Task ALoopWithoutAListTitle_RunsNoBlockOfTheLoop()
    {
        Workflow workflow = BuildLoop("untitled-loop", listTitle: null, "Fund A\nFund B");

        string executionId = await RunAsync(workflow);

        AssertTheLoopRanNoBlock(executionId, WorkflowHandler.UNTITLED_LOOP_SKIP_REASON);
    }

    [Fact]
    public async Task ALoopWithABlankListTitle_RunsNoBlockOfTheLoop()
    {
        Workflow workflow = BuildLoop("blank-title-loop", listTitle: "  ", "Fund A\nFund B");

        string executionId = await RunAsync(workflow);

        AssertTheLoopRanNoBlock(executionId, WorkflowHandler.UNTITLED_LOOP_SKIP_REASON);
    }

    [Fact]
    public async Task ALoopWithTwoItemsAndNoBody_PersistsAndRunsItsItemBlocks()
    {
        Workflow root = new() { Id = "bodiless-loop-root", Title = "bodiless-loop" };
        Section section = new("Per fund", root) { Id = "bodiless-loop-section", Title = "Per fund", Order = 0 };
        _ = new Block(BlockTypes.LoopStart, section, replacementTag: "loop_start")
        {
            Id = "bodiless-loop-start",
            Name = LOOP_START,
            Properties = new LoopStartProperties { ListTitle = LIST_TITLE, LoopedListTemplate = "Fund A\nFund B" },
        };
        _ = new Block(BlockTypes.LoopEnd, section, replacementTag: "loop_end") { Id = "bodiless-loop-end", Name = LOOP_END };

        string executionId = await RunAsync(root);

        List<WorkflowExecutionLog> logs = AllLogs(executionId);
        Assert.Equal(["Fund A", "Fund B"], logs.Select(log => log.Output).Order());
        Assert.All(logs, log => Assert.Equal(BlockExecutionStatus.Completed, log.Status));
    }

    [Fact]
    public async Task ALoopWithItems_RunsItsBodyOncePerItem()
    {
        Workflow workflow = BuildLoop("two-item-loop", LIST_TITLE, "Fund A\nFund B");

        string executionId = await RunAsync(workflow);

        List<WorkflowExecutionLog> logs = AllLogs(executionId);
        Assert.Equal(
            ["Note on Fund A", "Note on Fund B"],
            logs.Where(log => log.BlockName?.EndsWith(BODY, StringComparison.Ordinal) == true).Select(log => log.Output).Order());
        Assert.DoesNotContain(logs, log => log.Status is BlockExecutionStatus.Failed or BlockExecutionStatus.Skipped);
        WorkflowExecutionLog after = Assert.Single(ReadLogs(_sp, executionId, AFTER));
        Assert.Equal("Notes: Note on Fund A\nNote on Fund B", after.Output);
    }
}
