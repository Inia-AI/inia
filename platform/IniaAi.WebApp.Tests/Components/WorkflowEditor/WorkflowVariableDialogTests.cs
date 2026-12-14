using AngleSharp.Dom;
using Bunit;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Domain.Entities.Workflows;
using IniaAi.WebApp.Components.WorkflowEditor.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace IniaAi.WebApp.Tests.Components.WorkflowEditor;

/// <summary>
/// The Add Workflow Variable dialog refuses a replacement tag no template can reference, and the
/// confirmation after it closes says whether a variable was created or an existing one updated.
/// </summary>
public class WorkflowVariableDialogTests : SignedInRenderTest
{
    private const string EXISTING_TAG = "workflowVariable_1";
    private const string NEXT_TAG = "workflowVariable_2";
    private const string UNREFERENCEABLE_TAG = "qa peer {year} end";
    private const string REPLACEMENT_TAG = "Replacement Tag";
    private const string REFUSAL = "Templates cannot reference this tag.";

    private readonly Workflow _workflow = new("root");

    public WorkflowVariableDialogTests()
    {
        _ = new WorkflowVariable(_workflow, EXISTING_TAG);
    }

    [Fact]
    public async Task ATagTemplatesCannotReference_IsRefusedUnderTheField_AndNoVariableIsAdded()
    {
        (_, IRenderedComponent<MudDialogProvider> dialogs) = await OpenAddDialogAsync();

        await dialogs.InvokeAsync(() => TagField(dialogs).Change(UNREFERENCEABLE_TAG));
        await dialogs.InvokeAsync(() => TagField(dialogs).Blur());
        await dialogs.InvokeAsync(() => Button(dialogs, "Create").Click());

        dialogs.WaitForAssertion(() => Assert.StartsWith(REFUSAL, TagFieldMessage(dialogs), StringComparison.Ordinal));
        Assert.Equal("true", TagField(dialogs).GetAttribute("aria-invalid"));
        Assert.Single(_workflow.Variables);
        Assert.Empty(Confirmations());
    }

    [Fact]
    public async Task RenamingAVariableToATagTemplatesCannotReference_IsRefused_AndTheVariableKeepsItsTag()
    {
        (IRenderedComponent<WorkflowVariablesManager> manager, IRenderedComponent<MudDialogProvider> dialogs) = await RenderManagerAsync();
        await manager.InvokeAsync(() => manager.Find("button[aria-expanded]").Click());
        await manager.InvokeAsync(() => manager.Find($"button[aria-label='Edit variable: {EXISTING_TAG}']").Click());
        dialogs.WaitForAssertion(() => Assert.NotNull(Button(dialogs, "Save")));

        await dialogs.InvokeAsync(() => TagField(dialogs).Change("a {b}"));
        await dialogs.InvokeAsync(() => TagField(dialogs).Blur());
        await dialogs.InvokeAsync(() => Button(dialogs, "Save").Click());

        dialogs.WaitForAssertion(() => Assert.StartsWith(REFUSAL, TagFieldMessage(dialogs), StringComparison.Ordinal));
        Assert.Equal(EXISTING_TAG, Assert.Single(_workflow.Variables).ReplacementTag);
        Assert.Empty(Confirmations());
    }

    [Fact]
    public async Task ATagWithASpaceThatTemplatesCanReference_IsCreated()
    {
        const string spacedTag = "fund name";
        (IRenderedComponent<WorkflowVariablesManager> manager, IRenderedComponent<MudDialogProvider> dialogs) = await OpenAddDialogAsync();

        await dialogs.InvokeAsync(() => TagField(dialogs).Change(spacedTag));
        await dialogs.InvokeAsync(() => TagField(dialogs).Blur());
        await dialogs.InvokeAsync(() => Button(dialogs, "Create").Click());

        manager.WaitForAssertion(() => Assert.Contains(_workflow.Variables, variable => variable.ReplacementTag == spacedTag));
    }

    [Fact]
    public async Task ATagOfLettersDigitsAndUnderscores_IsCreated_AndTheConfirmationSaysCreated()
    {
        (IRenderedComponent<WorkflowVariablesManager> manager, IRenderedComponent<MudDialogProvider> dialogs) = await OpenAddDialogAsync();
        Assert.Equal(NEXT_TAG, TagField(dialogs).GetAttribute("value"));

        await dialogs.InvokeAsync(() => Button(dialogs, "Create").Click());

        manager.WaitForAssertion(() => Assert.Equal(2, _workflow.Variables.Count));
        Assert.Contains(_workflow.Variables, variable => variable.ReplacementTag == NEXT_TAG);
        string confirmation = Assert.Single(Confirmations());
        Assert.Equal($"Variable '{NEXT_TAG}' created", confirmation);
    }

    [Fact]
    public async Task SavingAnExistingVariable_ConfirmsItWasUpdated()
    {
        (IRenderedComponent<WorkflowVariablesManager> manager, IRenderedComponent<MudDialogProvider> dialogs) = await RenderManagerAsync();
        await manager.InvokeAsync(() => manager.Find("button[aria-expanded]").Click());
        await manager.InvokeAsync(() => manager.Find("button[aria-label^='Edit variable: ']").Click());
        dialogs.WaitForAssertion(() => Assert.NotNull(Button(dialogs, "Save")));

        await dialogs.InvokeAsync(() => Button(dialogs, "Save").Click());

        manager.WaitForAssertion(() => Assert.Equal($"Variable '{EXISTING_TAG}' updated", Assert.Single(Confirmations())));
        Assert.Single(_workflow.Variables);
    }

    [Fact]
    public async Task AnExistingTagThatIsLeftAsItIs_DoesNotStopTheVariableBeingSaved()
    {
        const string legacyTag = "legacy tag";
        _workflow.Variables.Clear();
        _ = new WorkflowVariable(_workflow, legacyTag);
        (IRenderedComponent<WorkflowVariablesManager> manager, IRenderedComponent<MudDialogProvider> dialogs) = await RenderManagerAsync();
        await manager.InvokeAsync(() => manager.Find("button[aria-expanded]").Click());
        await manager.InvokeAsync(() => manager.Find("button[aria-label^='Edit variable: ']").Click());
        dialogs.WaitForAssertion(() => Assert.NotNull(Button(dialogs, "Save")));

        await dialogs.InvokeAsync(() => Button(dialogs, "Save").Click());

        manager.WaitForAssertion(() => Assert.Equal($"Variable '{legacyTag}' updated", Assert.Single(Confirmations())));
    }

    private async Task<(IRenderedComponent<WorkflowVariablesManager> Manager, IRenderedComponent<MudDialogProvider> Dialogs)> OpenAddDialogAsync()
    {
        (IRenderedComponent<WorkflowVariablesManager> manager, IRenderedComponent<MudDialogProvider> dialogs) = await RenderManagerAsync();
        await manager.InvokeAsync(() => Button(manager, "Add Custom Variable").Click());
        dialogs.WaitForAssertion(() => Assert.NotNull(Button(dialogs, "Create")));

        return (manager, dialogs);
    }

    private async Task<(IRenderedComponent<WorkflowVariablesManager> Manager, IRenderedComponent<MudDialogProvider> Dialogs)> RenderManagerAsync()
    {
        _ = await SignInAsync("editor@inia.ai", Roles.USER, Roles.WORKFLOW_EDITOR);
        IRenderedComponent<MudDialogProvider> dialogs = Render<MudDialogProvider>();
        IRenderedComponent<WorkflowVariablesManager> manager = RenderInApp<WorkflowVariablesManager>(p => p.Add(c => c.Workflow, _workflow));

        return (manager, dialogs);
    }

    private IEnumerable<string> Confirmations()
    {
        return Services.GetRequiredService<ISnackbar>().ShownSnackbars
            .Where(snackbar => snackbar.Severity == Severity.Success)
            .Select(snackbar => snackbar.Message ?? string.Empty);
    }

    private static IElement TagFieldControl(IRenderedComponent<MudDialogProvider> dialogs)
    {
        return dialogs.FindAll(".mud-input-control")
            .Single(control => control.QuerySelector("label")?.TextContent.Trim().TrimEnd('*') == REPLACEMENT_TAG);
    }

    private static IElement TagField(IRenderedComponent<MudDialogProvider> dialogs)
    {
        return TagFieldControl(dialogs).QuerySelector("input")!;
    }

    private static string TagFieldMessage(IRenderedComponent<MudDialogProvider> dialogs)
    {
        return string.Join(' ', TagFieldControl(dialogs).QuerySelectorAll(".mud-input-helper-text.mud-input-error").Select(error => error.TextContent.Trim()));
    }
}
