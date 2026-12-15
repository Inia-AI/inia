using AngleSharp.Dom;
using Bunit;
using IniaAi.WebApi.Contracts.Responses.SharedComponents;
using IniaAi.WebApp.Components.WorkflowEditor.Dialogs;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;

namespace IniaAi.WebApp.Tests.Components.WorkflowEditor;

/// <summary>
/// When Continue cannot go on, the New shared component dialog says why at the field that needs an
/// answer: the field reads as invalid, is described by the message, and takes the focus, so a screen
/// reader announces the message on its own.
/// </summary>
public class NewSharedComponentDialogTests : BunitContext
{
    private const string NAME = "Name";
    private const string CATEGORY = "Category";
    private const string CONTINUE = "Continue";

    private readonly IRenderedComponent<MudDialogProvider> _dialogs;
    private IDialogReference _dialog = default!;

    public NewSharedComponentDialogTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _ = Services.AddMudServices();
        _ = Render<MudPopoverProvider>();
        _dialogs = Render<MudDialogProvider>();
    }

    [Fact]
    public async Task ContinueWithNoName_MarksNameInvalid_DescribesItWithTheMessage_AndMovesFocusThere()
    {
        await OpenAsync();

        await _dialogs.PressAsync(() => Button(CONTINUE));

        _dialogs.WaitForAssertion(() => Assert.Equal("true", Field(NAME).GetAttribute("aria-invalid")));
        Assert.Equal("Enter a name.", Description(Field(NAME)));
        Assert.Equal("true", Field(NAME).GetAttribute("aria-required"));
        Assert.Equal(InputReferenceOf(Field(NAME)), FocusedElement());
        Assert.Empty(_dialogs.FindAll(".mud-alert"));
        Assert.Single(_dialogs.FindAll(".mud-dialog"));
    }

    [Fact]
    public async Task ContinueWithNoCategory_MarksCategoryInvalid_AndMovesFocusThere_AndTypingANameClearsTheNameMessage()
    {
        await OpenAsync();
        await _dialogs.PressAsync(() => Button(CONTINUE));
        _dialogs.WaitForAssertion(() => Assert.Equal("true", Field(NAME).GetAttribute("aria-invalid")));

        await _dialogs.InvokeAsync(() => Field(NAME).Input("QA component"));
        _dialogs.WaitForAssertion(() => Assert.Equal("false", Field(NAME).GetAttribute("aria-invalid")));

        await _dialogs.PressAsync(() => Button(CONTINUE));

        _dialogs.WaitForAssertion(() => Assert.Equal("true", Field(CATEGORY).GetAttribute("aria-invalid")));
        Assert.Equal("Pick a category.", Description(Field(CATEGORY)));
        Assert.Equal(InputReferenceOf(Field(CATEGORY)), FocusedElement());
        Assert.Single(_dialogs.FindAll(".mud-dialog"));
    }

    [Fact]
    public async Task ANameAndACategory_CloseTheDialogWithTheNewComponent()
    {
        await OpenAsync();
        await _dialogs.InvokeAsync(() => Field(NAME).Input("QA component"));
        await _dialogs.InvokeAsync(() => _dialogs.FindComponent<MudSelect<string>>().Instance.SelectOption("category-1"));

        await _dialogs.PressAsync(() => Button(CONTINUE));

        DialogResult? result = await _dialog.Result;
        NewSharedComponentSpec spec = Assert.IsType<NewSharedComponentSpec>(result!.Data);
        Assert.Equal("QA component", spec.Name);
        Assert.Equal("category-1", spec.CategoryId);
    }

    private async Task OpenAsync()
    {
        IDialogService service = Services.GetRequiredService<IDialogService>();
        var parameters = new DialogParameters<NewSharedComponentDialog>
        {
            { dialog => dialog.Categories, [new SharedComponentCategoryDto("category-1", "Utilities", null, 1, 0)] },
        };
        _dialog = await _dialogs.InvokeAsync(() => service.ShowAsync<NewSharedComponentDialog>("New shared component", parameters));
        _dialogs.WaitForAssertion(() => Assert.NotNull(Button(CONTINUE)));
    }

    private IElement Button(string text)
    {
        return _dialogs.FindAll("button").Single(button => button.TextContent.Trim() == text);
    }

    private IElement Field(string label)
    {
        return _dialogs.FindAll(".mud-input-control")
            .Single(control => control.QuerySelector("label")?.TextContent.Trim().TrimEnd('*') == label)
            .QuerySelector("input")!;
    }

    private string Description(IElement field)
    {
        string describedBy = field.GetAttribute("aria-describedby") ?? string.Empty;
        Assert.NotEmpty(describedBy);

        return _dialogs.Find($"[id='{describedBy}']").TextContent.Trim();
    }

    private string InputReferenceOf(IElement field)
    {
        return _dialogs.FindComponents<MudInput<string>>()
            .Single(input => input.FindAll("input").Any(element => element.Id == field.Id))
            .Instance.ElementReference.Id;
    }

    private string? FocusedElement()
    {
        JSRuntimeInvocation focus = JSInterop.Invocations.Last(invocation => invocation.Identifier.EndsWith(".focus", StringComparison.Ordinal));

        return Assert.IsType<ElementReference>(focus.Arguments[0]).Id;
    }
}
