using AngleSharp.Dom;
using Bunit;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Domain.Entities.Workflows;
using IniaAi.Domain.Serialization;
using IniaAi.Infrastructure.Persistence.Core.Contexts;
using IniaAi.Testing;
using IniaAi.WebApp.Components.WorkflowEditor.Pages;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

namespace IniaAi.WebApp.Tests.Components.WorkflowEditor;

/// <summary>
/// The workflow editor as assistive technology meets it: the page names the workflow it edits, each
/// toggle says whether its panel is open, the guidance names only places the author can open, and
/// every age on the page reads the same for one save while the page stays open.
/// </summary>
public class DesignerPageAccessibilityTests : DesignerPageOpeningTest
{
    private const string WORKFLOW_TYPE_ID = "QA-fixture";
    private const string WORKFLOW_NAME = "QA fixture workflow";
    private const string VERSION_HISTORY = "Version history";
    private const string LIBRARY_SYNC = "Library sync";
    private const string ARIA_EXPANDED = "aria-expanded";
    private const string ARIA_CONTROLS = "aria-controls";
    private const string EXECUTED_WORKFLOWS = "Executed Workflows";

    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 11, 27, 19, 47, 54, TimeSpan.Zero));

    public DesignerPageAccessibilityTests(ITestOutputHelper output)
        : base(output)
    {
        _ = Services.AddSingleton<TimeProvider>(_clock);
    }

    [Fact]
    public async Task ThePage_NamesTheWorkflow_InItsTitleAndInItsOneTopLevelHeading()
    {
        IRenderedComponent<HeadOutlet> head = Render<HeadOutlet>();

        IRenderedComponent<WorkflowDesignerPage> page = await OpenEditorAsync();

        IElement heading = Assert.Single(page.FindAll("h1"));
        Assert.Equal(WORKFLOW_NAME, heading.TextContent.Trim());
        head.WaitForAssertion(() => Assert.Equal($"{WORKFLOW_NAME} - Workflow Editor - Inia AI", head.Find("title").TextContent));
    }

    [Fact]
    public async Task APageThatCannotLoadItsWorkflow_IsTitledByThePageNameAlone()
    {
        const string missing = "NoSuchType-xx01";
        IRenderedComponent<HeadOutlet> head = Render<HeadOutlet>();

        IRenderedComponent<WorkflowDesignerPage> page = await OpenAsync<WorkflowDesignerPage>(
            WORKFLOW_TYPE_ID,
            parameters => parameters.Add(p => p.WorkflowTypeId, missing));

        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(".mud-alert")));
        head.WaitForAssertion(() => Assert.Equal("Workflow Editor - Inia AI", head.Find("title").TextContent));
    }

    [Fact]
    public async Task TheTitleAndHeading_FollowTheWorkflowNameField()
    {
        const string renamed = "QA fixture renamed";
        IRenderedComponent<HeadOutlet> head = Render<HeadOutlet>();
        IRenderedComponent<WorkflowDesignerPage> page = await OpenEditorAsync();

        page.Find("input[aria-label='Workflow name']").Change(renamed);

        page.WaitForAssertion(() => Assert.Equal(renamed, page.Find("h1").TextContent.Trim()));
        head.WaitForAssertion(() => Assert.Contains(renamed, head.Find("title").TextContent, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(VERSION_HISTORY)]
    [InlineData(LIBRARY_SYNC)]
    public async Task AToolbarToggle_SaysWhetherItsPanelIsOpen_AndPointsAtThePanel(string toggle)
    {
        IRenderedComponent<WorkflowDesignerPage> page = await OpenEditorAsync();
        Assert.Equal("false", Button(page, toggle).GetAttribute(ARIA_EXPANDED));

        await page.PressAsync(() => Button(page, toggle));

        page.WaitForAssertion(() => Assert.Equal("true", Button(page, toggle).GetAttribute(ARIA_EXPANDED)));
        string panelId = Button(page, toggle).GetAttribute(ARIA_CONTROLS)!;
        Assert.NotNull(page.Find($"#{panelId}"));

        await page.PressAsync(() => Button(page, toggle));

        page.WaitForAssertion(() => Assert.Equal("false", Button(page, toggle).GetAttribute(ARIA_EXPANDED)));
    }

    [Fact]
    public async Task ASavedVersionsDayGroup_SaysTrueWhileOpen_AndFalseOncePressed()
    {
        IRenderedComponent<WorkflowDesignerPage> page = await OpenEditorAsync(savedAgo: TimeSpan.FromMinutes(20));
        await page.PressAsync(() => Button(page, VERSION_HISTORY));
        page.WaitForAssertion(() => Assert.NotNull(DayGroup(page)));
        Assert.Equal("true", DayGroup(page).GetAttribute(ARIA_EXPANDED));
        Assert.NotNull(page.Find($"#{DayGroup(page).GetAttribute(ARIA_CONTROLS)}"));

        await page.PressAsync(() => DayGroup(page));

        page.WaitForAssertion(() => Assert.Equal("false", DayGroup(page).GetAttribute(ARIA_EXPANDED)));
    }

    [Fact]
    public async Task TheLastSavedCaption_MovesOnWithTheClock_AndMatchesVersionHistoryForTheSameSave()
    {
        IRenderedComponent<WorkflowDesignerPage> page = await OpenEditorAsync(savedAgo: TimeSpan.FromMinutes(20).Add(TimeSpan.FromSeconds(30)));
        page.WaitForAssertion(() => Assert.StartsWith("Last saved 20 minutes ago", LastSavedCaption(page), StringComparison.Ordinal));

        _clock.Advance(TimeSpan.FromSeconds(40));
        page.WaitForAssertion(() => Assert.StartsWith("Last saved 21 minutes ago", LastSavedCaption(page), StringComparison.Ordinal));
        await page.PressAsync(() => Button(page, VERSION_HISTORY));

        page.WaitForAssertion(() => Assert.Contains(
            page.FindAll(".mud-typography-caption"),
            caption => caption.TextContent.StartsWith("Saved 21 minutes ago", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task AnOpenedEarlierVersion_SaysWhenItWasSaved_InTheOneSavedTimeStyle()
    {
        IRenderedComponent<WorkflowDesignerPage> page = await OpenAsync<WorkflowDesignerPage>(
            WORKFLOW_TYPE_ID,
            parameters => parameters.Add(p => p.WorkflowTypeId, WORKFLOW_TYPE_ID),
            async () =>
            {
                await SeedSavedVersionAsync(_clock.GetUtcNow().UtcDateTime - new DateTime(2026, 11, 20, 18, 45, 12, DateTimeKind.Utc));
                await SeedSavedVersionAsync(TimeSpan.FromMinutes(20));
            });
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(SAVE_BUTTON)));
        await page.PressAsync(() => Button(page, VERSION_HISTORY));
        page.WaitForAssertion(() => Assert.NotNull(Button(page, "Open this version")));

        await page.PressAsync(() => Button(page, "Open this version"));

        page.WaitForAssertion(() => Assert.Matches(
            @"Viewing saved version \w+ from 20 Nov 2026 18:45 UTC\.",
            page.Find("[aria-label='Viewing an older saved version']").TextContent));
    }

    [Fact]
    public async Task AnEditorWithoutTheOperatorRole_IsNotPointedAtExecutedWorkflows()
    {
        IRenderedComponent<WorkflowDesignerPage> editorsPage = await OpenEditorAsync();
        string editorsHint = DescriptionPlaceholder(editorsPage);

        Assert.DoesNotContain(EXECUTED_WORKFLOWS, editorsHint, StringComparison.Ordinal);
        Assert.Contains("each run", editorsHint, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnOperator_LearnsTheDescriptionShowsOnTheExecutedWorkflowsPage()
    {
        IRenderedComponent<WorkflowDesignerPage> page = await OpenEditorAsync(role: Roles.SUPER_ADMIN);

        Assert.Contains($"{EXECUTED_WORKFLOWS} page", DescriptionPlaceholder(page), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheSectionInsertControls_NameTheirPlace_SoTheGapsAboveAndBelowASectionDiffer()
    {
        IRenderedComponent<WorkflowDesignerPage> page = await OpenEditorAsync();
        Assert.NotNull(page.Find("button[aria-label='Add Section at the start']"));

        await page.PressAsync(() => page.Find("button[aria-label='Add Section at the start']"));

        page.WaitForAssertion(() => Assert.NotNull(page.Find("button[aria-label='Add Section before section 0']")));
        Assert.NotNull(page.Find("button[aria-label='Add Section after section 0']"));
    }

    [Fact]
    public async Task EachSeparatorsRemoveButton_NamesItsSeparator()
    {
        IRenderedComponent<WorkflowDesignerPage> page = await OpenEditorAsync();

        await page.PressAsync(() => page.Find("button[aria-label='Add Separator at the start']"));
        page.WaitForAssertion(() => Assert.NotNull(page.Find("button[aria-label='Add Separator after separator 0']")));
        await page.PressAsync(() => page.Find("button[aria-label='Add Separator after separator 0']"));

        page.WaitForAssertion(() => Assert.NotNull(page.Find("button[aria-label='Remove: separator 1']")));
        Assert.NotNull(page.Find("button[aria-label='Remove: separator 0']"));
    }

    private async Task<IRenderedComponent<WorkflowDesignerPage>> OpenEditorAsync(TimeSpan? savedAgo = null, string role = Roles.WORKFLOW_EDITOR)
    {
        IRenderedComponent<WorkflowDesignerPage> page = await OpenAsync<WorkflowDesignerPage>(
            WORKFLOW_TYPE_ID,
            parameters => parameters.Add(p => p.WorkflowTypeId, WORKFLOW_TYPE_ID),
            savedAgo is { } ago ? () => SeedSavedVersionAsync(ago) : () => RenameTypeAsync(),
            role);
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(SAVE_BUTTON)));

        return page;
    }

    private async Task RenameTypeAsync()
    {
        using IServiceScope scope = Services.GetRequiredService<IServiceScopeFactory>().CreateScope();
        CoreDbContext core = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        WorkflowType type = await core.WorkflowTypes.FindAsync([WORKFLOW_TYPE_ID], Xunit.TestContext.Current.CancellationToken)
            ?? throw new InvalidOperationException("The workflow type was not seeded.");
        type.Name = WORKFLOW_NAME;
        _ = await core.SaveChangesAsync(Xunit.TestContext.Current.CancellationToken);
    }

    private async Task SeedSavedVersionAsync(TimeSpan ago)
    {
        await RenameTypeAsync();
        Workflow content = new(WORKFLOW_NAME) { WorkflowTypeId = WORKFLOW_TYPE_ID, Description = $"Saved {ago} ago" };
        using IServiceScope scope = Services.GetRequiredService<IServiceScopeFactory>().CreateScope();
        CoreDbContext core = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        WorkflowCanonicalizer canonicalizer = new();
        _ = core.Add(new WorkflowVersion
        {
            WorkflowTypeId = WORKFLOW_TYPE_ID,
            ContentHash = canonicalizer.ComputeContentHash(content),
            CreatedByUserId = "system",
            CreatedAt = _clock.GetUtcNow().UtcDateTime - ago,
            WorkflowJson = canonicalizer.ToCanonicalJson(content),
        });
        _ = await core.SaveChangesAsync(Xunit.TestContext.Current.CancellationToken);
    }

    private static string LastSavedCaption(IRenderedComponent<WorkflowDesignerPage> page)
    {
        return page.FindAll(".mud-typography-caption")
            .Select(caption => caption.TextContent.Trim())
            .FirstOrDefault(text => text.StartsWith("Last saved", StringComparison.Ordinal)) ?? string.Empty;
    }

    private static IElement DayGroup(IRenderedComponent<WorkflowDesignerPage> page)
    {
        return page.FindAll("button[aria-expanded]").Single(button => button.TextContent.Contains("1 save", StringComparison.Ordinal));
    }

    private static string DescriptionPlaceholder(IRenderedComponent<WorkflowDesignerPage> page)
    {
        return page.Find("input[aria-label='Workflow description']").GetAttribute("placeholder") ?? string.Empty;
    }
}
