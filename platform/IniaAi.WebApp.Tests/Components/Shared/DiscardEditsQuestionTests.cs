using Bunit;
using IniaAi.WebApp.Components.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;

namespace IniaAi.WebApp.Tests.Components.Shared;

/// <summary>
/// A question whose one answer throws the user's edits away, such as the Component Library's discard
/// prompt and the schema editor's reload prompt. MudBlazor's message box puts keyboard focus on its
/// Yes button when it opens, so a single Enter or Space presses whichever answer sits there.
/// </summary>
public class DiscardEditsQuestionTests : BunitContext
{
    private const string TITLE = "Discard changes?";
    private const string MESSAGE = "Your unsaved edits will be lost.";
    private const string KEEP = "Keep editing";
    private const string DISCARD = "Discard";

    public DiscardEditsQuestionTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _ = Services.AddMudServices();
    }

    [Fact]
    public async Task TheQuestion_OpensWithFocusOnTheAnswerThatKeepsTheEdits()
    {
        IRenderedComponent<MudDialogProvider> dialogs = Render<MudDialogProvider>();
        Task<bool> answer = await AskAsync(dialogs);

        Assert.Equal(KEEP, dialogs.Find(".mud-message-box__yes-button").TextContent.Trim());

        dialogs.Find(".mud-message-box__yes-button").Click();
        Assert.False(await answer.WaitAsync(DefaultWaitTimeout, Xunit.TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task TheDiscardAnswer_Discards()
    {
        IRenderedComponent<MudDialogProvider> dialogs = Render<MudDialogProvider>();
        Task<bool> answer = await AskAsync(dialogs);

        dialogs.FindAll("button").First(button => button.TextContent.Trim() == DISCARD).Click();

        Assert.True(await answer.WaitAsync(DefaultWaitTimeout, Xunit.TestContext.Current.CancellationToken));
    }

    private async Task<Task<bool>> AskAsync(IRenderedComponent<MudDialogProvider> dialogs)
    {
        IDialogService dialogService = Services.GetRequiredService<IDialogService>();
        Task<bool> answer = Task.FromResult(false);
        // A statement body, so InvokeAsync returns once the question is shown rather than awaiting its answer.
        await dialogs.InvokeAsync(() => { answer = dialogService.ConfirmsDiscardAsync(TITLE, MESSAGE, KEEP, DISCARD); });
        dialogs.WaitForAssertion(() => Assert.Contains(MESSAGE, dialogs.Markup, StringComparison.Ordinal));
        return answer;
    }
}
