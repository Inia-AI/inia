using Bunit;
using IniaAi.WebApp.Components.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;

namespace IniaAi.WebApp.Tests.Components.Shared;

/// <summary>
/// A question whose answer deletes, replaces, restarts or spends something. MudBlazor's message box
/// puts keyboard focus on its Yes button when it opens, so the answer that changes nothing sits there:
/// one Enter changes nothing, and closing the question without a choice changes nothing either.
/// </summary>
public class SafeFirstQuestionTests : BunitContext
{
    private const string TITLE = "Delete Fund basics?";
    private const string MESSAGE = "No new case can pick this schema afterwards.";
    private const string ACTION = "Delete";
    private const string SAFE = "Cancel";
    private const string SAVE_THEN_EXPORT = "Save, then export";
    private const string EXPORT_LAST_SAVED = "Export last saved";
    private const string FOCUSED_ANSWER = ".mud-message-box__yes-button";
    private const string CLOSE_WITHOUT_A_CHOICE = ".mud-button-close";

    private static readonly DialogOptions _closable = new() { CloseButton = true };

    public SafeFirstQuestionTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _ = Services.AddMudServices();
    }

    [Fact]
    public async Task TheQuestion_OpensWithFocusOnTheSafeAnswer_WhichChangesNothing()
    {
        IRenderedComponent<MudDialogProvider> dialogs = Render<MudDialogProvider>();
        Task<bool> answer = await ConfirmAsync(dialogs);

        Assert.Equal(SAFE, dialogs.Find(FOCUSED_ANSWER).TextContent.Trim());

        await dialogs.PressAsync(() => dialogs.Find(FOCUSED_ANSWER));
        Assert.False(await answer.WaitAsync(DefaultWaitTimeout, Xunit.TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task TheActionAnswer_IsChosenByItsOwnButton()
    {
        IRenderedComponent<MudDialogProvider> dialogs = Render<MudDialogProvider>();
        Task<bool> answer = await ConfirmAsync(dialogs);

        await dialogs.PressAsync(() => dialogs.FindAll("button").Single(button => button.TextContent.Trim() == ACTION));

        Assert.True(await answer.WaitAsync(DefaultWaitTimeout, Xunit.TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ClosingTheQuestionWithoutAChoice_ChangesNothing()
    {
        IRenderedComponent<MudDialogProvider> dialogs = Render<MudDialogProvider>();
        Task<bool> answer = await ConfirmAsync(dialogs);

        await dialogs.PressAsync(() => dialogs.Find(CLOSE_WITHOUT_A_CHOICE));

        Assert.False(await answer.WaitAsync(DefaultWaitTimeout, Xunit.TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AQuestionWithTwoActions_FocusesTheOneThatChangesNothing_AndTellsAllThreeAnswersApart()
    {
        IRenderedComponent<MudDialogProvider> dialogs = Render<MudDialogProvider>();

        Task<SafeFirstAnswer> safe = await AskAsync(dialogs);
        Assert.Equal(EXPORT_LAST_SAVED, dialogs.Find(FOCUSED_ANSWER).TextContent.Trim());
        await dialogs.PressAsync(() => dialogs.Find(FOCUSED_ANSWER));
        Assert.Equal(SafeFirstAnswer.Safe, await safe.WaitAsync(DefaultWaitTimeout, Xunit.TestContext.Current.CancellationToken));

        Task<SafeFirstAnswer> action = await AskAsync(dialogs);
        await dialogs.PressAsync(() => dialogs.FindAll("button").Single(button => button.TextContent.Trim() == SAVE_THEN_EXPORT));
        Assert.Equal(SafeFirstAnswer.Action, await action.WaitAsync(DefaultWaitTimeout, Xunit.TestContext.Current.CancellationToken));

        Task<SafeFirstAnswer> cancelled = await AskAsync(dialogs);
        await dialogs.PressAsync(() => dialogs.FindAll("button").Single(button => button.TextContent.Trim() == SAFE));
        Assert.Equal(SafeFirstAnswer.None, await cancelled.WaitAsync(DefaultWaitTimeout, Xunit.TestContext.Current.CancellationToken));
    }

    private async Task<Task<bool>> ConfirmAsync(IRenderedComponent<MudDialogProvider> dialogs)
    {
        IDialogService dialogService = Services.GetRequiredService<IDialogService>();
        Task<bool> answer = Task.FromResult(true);
        // A statement body, so InvokeAsync returns once the question is shown rather than awaiting its answer.
        await dialogs.InvokeAsync(() => { answer = dialogService.ConfirmsAsync(TITLE, MESSAGE, ACTION, options: _closable); });
        dialogs.WaitForAssertion(() => Assert.Contains(MESSAGE, dialogs.Markup, StringComparison.Ordinal));
        return answer;
    }

    private async Task<Task<SafeFirstAnswer>> AskAsync(IRenderedComponent<MudDialogProvider> dialogs)
    {
        IDialogService dialogService = Services.GetRequiredService<IDialogService>();
        Task<SafeFirstAnswer> answer = Task.FromResult(SafeFirstAnswer.Action);
        await dialogs.InvokeAsync(() => { answer = dialogService.AskAsync(TITLE, MESSAGE, EXPORT_LAST_SAVED, SAVE_THEN_EXPORT, SAFE); });
        dialogs.WaitForAssertion(() => Assert.Single(dialogs.FindAll(FOCUSED_ANSWER)));
        return answer;
    }
}
