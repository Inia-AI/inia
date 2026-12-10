using MudBlazor;

namespace IniaAi.WebApp.Components.Components;

/// <summary>
/// A question whose one answer throws the user's edits away. MudBlazor's message box puts keyboard
/// focus on its Yes button when it opens, so the answer that keeps the edits goes there: a single
/// Enter keeps them, and discarding takes a deliberate choice.
/// </summary>
public static class DiscardEditsQuestion
{
    /// <returns>Whether the user chose <paramref name="discardText"/>; closing the question without a choice keeps the edits.</returns>
    public static async Task<bool> ConfirmsDiscardAsync(
        this IDialogService dialogs,
        string title,
        string message,
        string keepText,
        string discardText)
    {
        bool? keep = await dialogs.ShowMessageBoxAsync(title, message, yesText: keepText, noText: discardText);
        return keep is false;
    }
}
