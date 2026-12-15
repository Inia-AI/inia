using AngleSharp.Dom;
using Bunit;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Domain.Entities.Workflows;
using IniaAi.Domain.Serialization;
using IniaAi.Infrastructure.Persistence.Core.Contexts;
using IniaAi.WebApi.Contracts.Enums;
using IniaAi.WebApi.Contracts.Responses.SharedComponents;
using IniaAi.WebApp.Components.WorkflowEditor.Components;
using Microsoft.Extensions.DependencyInjection;

namespace IniaAi.WebApp.Tests.Components.WorkflowEditor;

/// <summary>
/// A version's Compare with current button opens a comparison and closes it again, so it says which
/// it will do and whether its comparison is open, the way Show changes turns into Hide changes.
/// </summary>
public class CompareWithCurrentStateTests : SignedInRenderTest
{
    private const string COMPARE = "Compare with current";
    private const string HIDE_COMPARISON = "Hide comparison";
    private const string SHOW_CHANGES = "Show changes";
    private const string HIDE_CHANGES = "Hide changes";
    private const string WORKFLOW_TYPE_ID = "QA-compare";

    [Fact]
    public async Task OnAComponentPage_CompareSaysWhetherItsComparisonIsOpen_AndShowChangesSaysWhenTheComparisonReplacedIt()
    {
        _ = await SignInAsync("editor@inia.ai", Roles.USER, Roles.WORKFLOW_EDITOR);
        IRenderedComponent<SharedComponentHistory> history = RenderComponentHistory();

        AssertClosed(history, CompareButton(history), COMPARE);

        await history.PressAsync(() => CompareButton(history));

        history.WaitForAssertion(() => AssertOpen(history, CompareButton(history), HIDE_COMPARISON, "Compared with the current head"));
        AssertClosed(history, ChangesButton(history), SHOW_CHANGES);

        await history.PressAsync(() => ChangesButton(history));

        history.WaitForAssertion(() => AssertOpen(history, ChangesButton(history), HIDE_CHANGES, "What this version changed"));
        AssertClosed(history, CompareButton(history), COMPARE);

        await history.PressAsync(() => CompareButton(history));
        history.WaitForAssertion(() => AssertOpen(history, CompareButton(history), HIDE_COMPARISON, "Compared with the current head"));
        await history.PressAsync(() => CompareButton(history));

        history.WaitForAssertion(() => AssertClosed(history, CompareButton(history), COMPARE));
        AssertClosed(history, ChangesButton(history), SHOW_CHANGES);
        Assert.DoesNotContain("Compared with the current head", history.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InTheSavedVersionsDrawer_CompareSaysWhetherItsComparisonIsOpen_AndASecondPressClosesIt()
    {
        _ = await SignInAsync("editor@inia.ai", Roles.USER, Roles.WORKFLOW_EDITOR);
        await SeedTwoSavedVersionsAsync();
        IRenderedComponent<WorkflowHistoryDrawer> drawer = RenderInApp<WorkflowHistoryDrawer>(parameters => parameters
            .Add(p => p.OrganizationId, ORGANIZATION_ID)
            .Add(p => p.WorkflowTypeId, WORKFLOW_TYPE_ID));
        drawer.WaitForAssertion(() => Assert.Single(Buttons(drawer, COMPARE)));

        AssertClosed(drawer, Buttons(drawer, COMPARE).Single(), COMPARE);

        await drawer.PressAsync(() => Buttons(drawer, COMPARE).Single());

        drawer.WaitForAssertion(() => AssertOpen(drawer, Buttons(drawer, HIDE_COMPARISON).Single(), HIDE_COMPARISON, "What changed"));

        await drawer.PressAsync(() => Buttons(drawer, HIDE_COMPARISON).Single());

        drawer.WaitForAssertion(() => AssertClosed(drawer, Buttons(drawer, COMPARE).Single(), COMPARE));
        Assert.DoesNotContain("What changed", drawer.Markup, StringComparison.Ordinal);
    }

    private IRenderedComponent<SharedComponentHistory> RenderComponentHistory()
    {
        var component = new SharedComponentSummaryDto(
            "component-1", SharedComponentKind.Block, "QA block", null, null, null,
            SharedComponentState.Active, "version-2", "hash-2", DateTime.UtcNow, 0, []);
        List<SharedComponentVersionDto> versions =
        [
            new("version-2", "hash-2", "version-1", DateTime.UtcNow, "user-1", "QA Editor", false, "Second version"),
            new("version-1", "hash-1", null, DateTime.UtcNow.AddHours(-1), "user-1", "QA Editor", false, "First version"),
        ];

        return RenderInApp<SharedComponentHistory>(parameters => parameters
            .Add(p => p.OrganizationId, ORGANIZATION_ID)
            .Add(p => p.UserId, "user-1")
            .Add(p => p.Component, component)
            .Add(p => p.Versions, versions));
    }

    private async Task SeedTwoSavedVersionsAsync()
    {
        using IServiceScope scope = Services.GetRequiredService<IServiceScopeFactory>().CreateScope();
        CoreDbContext core = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        WorkflowCanonicalizer canonicalizer = new();
        WorkflowVersion first = SavedVersion(canonicalizer, "QA first title", DateTime.UtcNow.AddHours(-1), parentVersionId: null);
        _ = core.Add(first);
        _ = core.Add(SavedVersion(canonicalizer, "QA second title", DateTime.UtcNow.AddMinutes(-5), first.Id));
        _ = await core.SaveChangesAsync(Xunit.TestContext.Current.CancellationToken);
    }

    private static WorkflowVersion SavedVersion(WorkflowCanonicalizer canonicalizer, string sectionTitle, DateTime savedAt, string? parentVersionId)
    {
        Workflow content = new(WORKFLOW_TYPE_ID) { WorkflowTypeId = WORKFLOW_TYPE_ID };
        _ = new Section(sectionTitle, content) { Title = sectionTitle };

        return new WorkflowVersion
        {
            WorkflowTypeId = WORKFLOW_TYPE_ID,
            ContentHash = canonicalizer.ComputeContentHash(content),
            CreatedByUserId = "system",
            CreatedAt = savedAt,
            ParentVersionId = parentVersionId,
            WorkflowJson = canonicalizer.ToCanonicalJson(content),
        };
    }

    private static IElement OlderRow(IRenderedComponent<SharedComponentHistory> history)
    {
        return history.FindAll("[role=listitem]")[1];
    }

    private static IElement CompareButton(IRenderedComponent<SharedComponentHistory> history)
    {
        return OlderRow(history).QuerySelectorAll("button").Single(button => button.TextContent.Trim() is COMPARE or HIDE_COMPARISON);
    }

    private static IElement ChangesButton(IRenderedComponent<SharedComponentHistory> history)
    {
        return OlderRow(history).QuerySelectorAll("button").Single(button => button.TextContent.Trim().EndsWith("changes", StringComparison.Ordinal));
    }

    private static IEnumerable<IElement> Buttons(IRenderedComponent<WorkflowHistoryDrawer> drawer, string text)
    {
        return drawer.FindAll("button").Where(button => button.TextContent.Trim() == text);
    }

    private static void AssertOpen<TComponent>(IRenderedComponent<TComponent> rendered, IElement button, string label, string panelHeading)
        where TComponent : Microsoft.AspNetCore.Components.IComponent
    {
        Assert.Equal(label, button.TextContent.Trim());
        Assert.Equal("true", button.GetAttribute("aria-expanded"));
        Assert.Contains(panelHeading, Controlled(rendered, button).TextContent, StringComparison.Ordinal);
    }

    private static void AssertClosed<TComponent>(IRenderedComponent<TComponent> rendered, IElement button, string label)
        where TComponent : Microsoft.AspNetCore.Components.IComponent
    {
        Assert.Equal(label, button.TextContent.Trim());
        Assert.Equal("false", button.GetAttribute("aria-expanded"));
        _ = Controlled(rendered, button);
    }

    private static IElement Controlled<TComponent>(IRenderedComponent<TComponent> rendered, IElement button)
        where TComponent : Microsoft.AspNetCore.Components.IComponent
    {
        string id = button.GetAttribute("aria-controls") ?? string.Empty;
        Assert.NotEmpty(id);

        return rendered.Find($"[id='{id}']");
    }
}
