using AngleSharp.Dom;
using Bunit;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Domain.Entities.Workflows;
using IniaAi.Infrastructure.Persistence.Core.Contexts;
using IniaAi.WebApp.Components.WorkflowEditor.Common;
using IniaAi.WebApp.Components.WorkflowEditor.Pages;
using Microsoft.Extensions.DependencyInjection;

namespace IniaAi.WebApp.Tests.Components.WorkflowEditor;

/// <summary>
/// The Workflow Editors gallery filters its cards by category with a row of chips. The chips sit in a
/// group named for what they filter, and each says whether it is the chosen one, so a screen-reader
/// user who hears fewer cards also hears which filter is on.
/// </summary>
public class WorkflowEditorsCategoryFilterTests : SignedInRenderTest
{
    private const string ALL = "All Categories";
    private const string MONITORING = "Monitoring Workflows";
    private const string TESTS = "Test Workflows";

    public WorkflowEditorsCategoryFilterTests()
    {
        _ = Services.AddSingleton(new DesignerPages([]));
    }

    [Fact]
    public async Task TheCategoryChips_AreANamedGroup_AndTheChosenChipIsPressed()
    {
        IRenderedComponent<WorkflowDesigners> page = await OpenAsync();

        IElement group = page.Find("[role=group][aria-label='Filter workflow types by category']");
        Assert.Equal([ALL, MONITORING, TESTS], group.QuerySelectorAll(".mud-chip").Select(chip => chip.TextContent.Trim()));
        Assert.Equal(["true", "false", "false"], Pressed(page));

        await page.PressAsync(() => Chip(page, MONITORING));

        page.WaitForAssertion(() => Assert.Equal(["false", "true", "false"], Pressed(page)));
        Assert.Contains("Fund Monitoring", page.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("QA Checks", page.Markup, StringComparison.Ordinal);
    }

    private async Task<IRenderedComponent<WorkflowDesigners>> OpenAsync()
    {
        _ = await SignInAsync("editor@inia.ai", Roles.USER, Roles.WORKFLOW_EDITOR);
        using (IServiceScope scope = Services.GetRequiredService<IServiceScopeFactory>().CreateScope())
        {
            CoreDbContext core = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
            _ = core.Add(new WorkflowTypeCategory { Id = "monitoring", Name = MONITORING, DisplayOrder = 1 });
            _ = core.Add(new WorkflowTypeCategory { Id = "tests", Name = TESTS, DisplayOrder = 2 });
            _ = core.Add(new WorkflowType { Id = "fund-monitoring", Name = "Fund Monitoring", CategoryId = "monitoring" });
            _ = core.Add(new WorkflowType { Id = "qa-checks", Name = "QA Checks", CategoryId = "tests" });
            _ = await core.SaveChangesAsync();
        }

        IRenderedComponent<WorkflowDesigners> page = RenderInApp<WorkflowDesigners>();
        page.WaitForAssertion(() => Assert.Contains("QA Checks", page.Markup, StringComparison.Ordinal));

        return page;
    }

    private static IElement Chip(IRenderedComponent<WorkflowDesigners> page, string name)
    {
        return page.FindAll(".mud-chip").Single(chip => chip.TextContent.Trim() == name);
    }

    private static string[] Pressed(IRenderedComponent<WorkflowDesigners> page)
    {
        return [.. new[] { ALL, MONITORING, TESTS }.Select(name => Chip(page, name).GetAttribute("aria-pressed") ?? string.Empty)];
    }
}
