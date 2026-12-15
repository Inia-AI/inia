using Bunit;
using MudBlazor;

namespace IniaAi.WebApp.Tests.Components.Shared;

/// <summary>
/// Drives a question asked through SafeFirstQuestion the two ways a person ends it without choosing
/// the action: one Enter, which presses the answer holding focus as the question opens, and Escape or
/// a click on the backdrop, which closes it without an answer.
/// </summary>
internal static class SafeFirstPrompt
{
    public const string FOCUSED_ANSWER = ".mud-message-box__yes-button";
    private const string MESSAGE_BOX = ".mud-message-box";

    public static async Task PressEnterAsync(IRenderedComponent<MudDialogProvider> dialogs, string safeText)
    {
        dialogs.WaitForAssertion(() => Assert.Equal(safeText, dialogs.Find(FOCUSED_ANSWER).TextContent.Trim()));
        await dialogs.PressAsync(() => dialogs.Find(FOCUSED_ANSWER));
        dialogs.WaitForAssertion(() => Assert.Empty(dialogs.FindAll(MESSAGE_BOX)));
    }

    public static async Task CloseWithoutAChoiceAsync(IRenderedComponent<MudDialogProvider> dialogs)
    {
        dialogs.WaitForAssertion(() => Assert.NotEmpty(dialogs.FindAll(MESSAGE_BOX)));
        IMudDialogInstance question = dialogs.FindComponents<MudDialogContainer>()
            .Single(container => container.FindAll(MESSAGE_BOX).Count > 0)
            .Instance;
        await dialogs.InvokeAsync(question.Cancel);
        dialogs.WaitForAssertion(() => Assert.Empty(dialogs.FindAll(MESSAGE_BOX)));
    }
}
