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
    private const string DISPLAY_NAME = "Display Name";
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
        await dialogs.PressAsync(() => Button(dialogs, "Create"));

        dialogs.WaitForAssertion(() => Assert.StartsWith(REFUSAL, TagFieldMessage(dialogs), StringComparison.Ordinal));
        Assert.Equal("true", TagField(dialogs).GetAttribute("aria-invalid"));
        Assert.Single(_workflow.Variables);
        Assert.Empty(Confirmations());
    }

    [Fact]
    public async Task CreateWithBothRequiredFieldsEmpty_NamesEachField_AndMarksItInvalid()
    {
        (_, IRenderedComponent<MudDialogProvider> dialogs) = await OpenAddDialogAsync();
        await dialogs.InvokeAsync(() => Field(dialogs, REPLACEMENT_TAG).Change(string.Empty));
        await dialogs.InvokeAsync(() => Field(dialogs, DISPLAY_NAME).Change(string.Empty));

        await dialogs.PressAsync(() => Button(dialogs, "Create"));

        dialogs.WaitForAssertion(() =>
        {
            Assert.Equal("true", Field(dialogs, REPLACEMENT_TAG).GetAttribute("aria-invalid"));
            Assert.Equal("Enter a replacement tag.", FieldMessage(dialogs, REPLACEMENT_TAG));
            Assert.Equal("true", Field(dialogs, DISPLAY_NAME).GetAttribute("aria-invalid"));
            Assert.Equal("Enter a display name.", FieldMessage(dialogs, DISPLAY_NAME));
        });
        Assert.Single(_workflow.Variables);
        Assert.Empty(Confirmations());
    }

    [Fact]
    public async Task ATagTemplatesCannotReference_AndAnEmptyDisplayName_AreBothNamedInOnePass()
    {
        (_, IRenderedComponent<MudDialogProvider> dialogs) = await OpenAddDialogAsync();
        await dialogs.InvokeAsync(() => Field(dialogs, REPLACEMENT_TAG).Change(UNREFERENCEABLE_TAG));
        await dialogs.InvokeAsync(() => Field(dialogs, DISPLAY_NAME).Change(string.Empty));

        await dialogs.PressAsync(() => Button(dialogs, "Create"));

        dialogs.WaitForAssertion(() =>
        {
            Assert.StartsWith(REFUSAL, FieldMessage(dialogs, REPLACEMENT_TAG), StringComparison.Ordinal);
            Assert.Equal("Enter a display name.", FieldMessage(dialogs, DISPLAY_NAME));
        });
        Assert.Single(_workflow.Variables);
    }

    [Fact]
    public async Task RenamingAVariableToATagTemplatesCannotReference_IsRefused_AndTheVariableKeepsItsTag()
    {
        (IRenderedComponent<WorkflowVariablesManager> manager, IRenderedComponent<MudDialogProvider> dialogs) = await RenderManagerAsync();
        await manager.PressAsync(() => manager.Find("button[aria-expanded]"));
        await manager.PressAsync(() => manager.Find($"button[aria-label='Edit variable: {EXISTING_TAG}']"));
        dialogs.WaitForAssertion(() => Assert.NotNull(Button(dialogs, "Save")));

        await dialogs.InvokeAsync(() => TagField(dialogs).Change("a {b}"));
        await dialogs.InvokeAsync(() => TagField(dialogs).Blur());
        await dialogs.PressAsync(() => Button(dialogs, "Save"));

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
        await dialogs.PressAsync(() => Button(dialogs, "Create"));

        manager.WaitForAssertion(() => Assert.Contains(_workflow.Variables, variable => variable.ReplacementTag == spacedTag));
    }

    [Fact]
    public async Task ATagOfLettersDigitsAndUnderscores_IsCreated_AndTheConfirmationSaysCreated()
    {
        (IRenderedComponent<WorkflowVariablesManager> manager, IRenderedComponent<MudDialogProvider> dialogs) = await OpenAddDialogAsync();
        Assert.Equal(NEXT_TAG, TagField(dialogs).GetAttribute("value"));

        await dialogs.PressAsync(() => Button(dialogs, "Create"));

        manager.WaitForAssertion(() => Assert.Equal(2, _workflow.Variables.Count));
        Assert.Contains(_workflow.Variables, variable => variable.ReplacementTag == NEXT_TAG);
        string confirmation = Assert.Single(Confirmations());
        Assert.Equal($"Variable '{NEXT_TAG}' created", confirmation);
    }

    [Fact]
    public async Task SavingAnExistingVariable_ConfirmsItWasUpdated()
    {
        (IRenderedComponent<WorkflowVariablesManager> manager, IRenderedComponent<MudDialogProvider> dialogs) = await RenderManagerAsync();
        await manager.PressAsync(() => manager.Find("button[aria-expanded]"));
        await manager.PressAsync(() => manager.Find("button[aria-label^='Edit variable: ']"));
        dialogs.WaitForAssertion(() => Assert.NotNull(Button(dialogs, "Save")));

        await dialogs.PressAsync(() => Button(dialogs, "Save"));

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
        await manager.PressAsync(() => manager.Find("button[aria-expanded]"));
        await manager.PressAsync(() => manager.Find("button[aria-label^='Edit variable: ']"));
        dialogs.WaitForAssertion(() => Assert.NotNull(Button(dialogs, "Save")));

        await dialogs.PressAsync(() => Button(dialogs, "Save"));

        manager.WaitForAssertion(() => Assert.Equal($"Variable '{legacyTag}' updated", Assert.Single(Confirmations())));
    }

    private async Task<(IRenderedComponent<WorkflowVariablesManager> Manager, IRenderedComponent<MudDialogProvider> Dialogs)> OpenAddDialogAsync()
    {
        (IRenderedComponent<WorkflowVariablesManager> manager, IRenderedComponent<MudDialogProvider> dialogs) = await RenderManagerAsync();
        await manager.PressAsync(() => Button(manager, "Add Custom Variable"));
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

    private static IElement FieldControl(IRenderedComponent<MudDialogProvider> dialogs, string label)
    {
        return dialogs.FindAll(".mud-input-control")
            .Single(control => control.QuerySelector("label")?.TextContent.Trim().TrimEnd('*') == label);
    }

    private static IElement Field(IRenderedComponent<MudDialogProvider> dialogs, string label)
    {
        return FieldControl(dialogs, label).QuerySelector("input")!;
    }

    private static string FieldMessage(IRenderedComponent<MudDialogProvider> dialogs, string label)
    {
        return string.Join(' ', FieldControl(dialogs, label).QuerySelectorAll(".mud-input-helper-text.mud-input-error").Select(error => error.TextContent.Trim()));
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
