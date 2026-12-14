using AngleSharp.Dom;
using Bunit;
using IniaAi.Domain.Entities.Workflows;
using IniaAi.Domain.Serialization;
using IniaAi.Infrastructure.Persistence.Core.Contexts;
using IniaAi.WebApp.Components.WorkflowEditor.Pages;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace IniaAi.WebApp.Tests.Components.WorkflowEditor;

/// <summary>
/// A bundle exports the last saved version, so both bundle exports are off until the first save. Off,
/// each one stays a button that takes the pointer and the keyboard focus and says why it is off:
/// MudBlazor's disabled button lets the pointer through, and a click on the floating one reached the
/// workflow map's Execute all beneath it.
/// </summary>
public class BundleExportReasonTests : DesignerPageOpeningTest
{
    private const string WORKFLOW_TYPE_ID = "QA-bundle";
    private const string FLOATING_EXPORT = "button[aria-label='Export workflow bundle']";
    private const string TOOLBAR_EXPORT = "Export bundle";
    private const string SAVE_FIRST = "Save the workflow first";

    public BundleExportReasonTests(ITestOutputHelper output)
        : base(output)
    {
    }

    [Fact]
    public async Task ANeverSavedWorkflow_BothBundleExportsSayWhyTheyAreOff_AndStillTakeThePointerAndFocus()
    {
        IRenderedComponent<WorkflowDesignerPage> page = await OpenEditorAsync(saved: false);

        foreach (IElement export in Exports(page))
        {
            Assert.Equal("true", export.GetAttribute("aria-disabled"));
            Assert.False(export.HasAttribute("disabled"));
            string describedBy = export.GetAttribute("aria-describedby") ?? string.Empty;
            Assert.Contains(SAVE_FIRST, page.Find($"#{describedBy}").TextContent, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task PressingTheFloatingExportOfANeverSavedWorkflow_DoesNothing()
    {
        IRenderedComponent<MudDialogProvider> dialogs = Render<MudDialogProvider>();
        IRenderedComponent<WorkflowDesignerPage> page = await OpenEditorAsync(saved: false);
        int callsBefore = JSInterop.Invocations.Count;

        await page.InvokeAsync(() => page.Find(FLOATING_EXPORT).Click());

        Assert.Equal(callsBefore, JSInterop.Invocations.Count);
        Assert.Empty(Services.GetRequiredService<ISnackbar>().ShownSnackbars);
        Assert.Empty(dialogs.FindAll(".mud-dialog"));
        Assert.Equal("true", page.Find(FLOATING_EXPORT).GetAttribute("aria-disabled"));
    }

    [Fact]
    public async Task ASavedWorkflow_HasBothBundleExportsOn_AndNoSaveFirstReason()
    {
        IRenderedComponent<WorkflowDesignerPage> page = await OpenEditorAsync(saved: true);

        foreach (IElement export in Exports(page))
        {
            Assert.NotEqual("true", export.GetAttribute("aria-disabled"));
            Assert.False(export.HasAttribute("disabled"));
            Assert.Null(export.GetAttribute("aria-describedby"));
        }
        Assert.DoesNotContain(SAVE_FIRST, page.Markup, StringComparison.Ordinal);
    }

    private static List<IElement> Exports(IRenderedComponent<WorkflowDesignerPage> page)
    {
        return [page.Find(FLOATING_EXPORT), Button(page, TOOLBAR_EXPORT)];
    }

    private async Task<IRenderedComponent<WorkflowDesignerPage>> OpenEditorAsync(bool saved)
    {
        IRenderedComponent<WorkflowDesignerPage> page = await OpenAsync<WorkflowDesignerPage>(
            WORKFLOW_TYPE_ID,
            parameters => parameters.Add(p => p.WorkflowTypeId, WORKFLOW_TYPE_ID),
            saved ? SeedSavedVersionAsync : null);
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(SAVE_BUTTON)));
        if (saved)
        {
            page.WaitForAssertion(() => Assert.Contains("Last saved", page.Markup, StringComparison.Ordinal));
        }

        return page;
    }

    private async Task SeedSavedVersionAsync()
    {
        Workflow content = new(WORKFLOW_TYPE_ID) { WorkflowTypeId = WORKFLOW_TYPE_ID };
        using IServiceScope scope = Services.GetRequiredService<IServiceScopeFactory>().CreateScope();
        CoreDbContext core = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        WorkflowCanonicalizer canonicalizer = new();
        _ = core.Add(new WorkflowVersion
        {
            WorkflowTypeId = WORKFLOW_TYPE_ID,
            ContentHash = canonicalizer.ComputeContentHash(content),
            CreatedByUserId = "system",
            CreatedAt = DateTime.UtcNow.AddMinutes(-5),
            WorkflowJson = canonicalizer.ToCanonicalJson(content),
        });
        _ = await core.SaveChangesAsync(Xunit.TestContext.Current.CancellationToken);
    }
}
