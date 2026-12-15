using MudBlazor;

namespace IniaAi.WebApp.Components.Components;

/// <summary>How a <see cref="SafeFirstQuestion"/> with two actions was answered.</summary>
public enum SafeFirstAnswer
{
    None,
    Safe,
    Action,
}

/// <summary>
/// A question whose answer deletes, discards, replaces, restarts or spends something. MudBlazor's
/// message box puts keyboard focus on its Yes button when it opens, so the answer that changes nothing
/// goes there: a single Enter changes nothing, and the action takes a deliberate choice. Every message
/// box in the web app that offers a choice asks through here, and SafeFirstQuestionGuardTests fails on
/// one that does not.
/// </summary>
public static class SafeFirstQuestion
{
    public const string CANCEL = "Cancel";

    /// <returns>Whether the user chose <paramref name="actionText"/>; closing the question without a choice changes nothing.</returns>
    public static async Task<bool> ConfirmsAsync(
        this IDialogService dialogs,
        string title,
        string message,
        string actionText,
        string safeText = CANCEL,
        DialogOptions? options = null)
    {
        return await dialogs.AskAsync(title, message, safeText, actionText, cancelText: null, options) == SafeFirstAnswer.Action;
    }

    /// <summary>
    /// A question with an answer that changes nothing, an action, and a <paramref name="cancelText"/>
    /// that closes it the way Escape does.
    /// </summary>
    public static async Task<SafeFirstAnswer> AskAsync(
        this IDialogService dialogs,
        string title,
        string message,
        string safeText,
        string actionText,
        string? cancelText,
        DialogOptions? options = null)
    {
        bool? safe = await dialogs.ShowMessageBoxAsync(
            new MessageBoxOptions
            {
                Title = title,
                Message = message,
                YesText = safeText,
                NoText = actionText,
                CancelText = cancelText,
            },
            options);

        return safe switch
        {
            true => SafeFirstAnswer.Safe,
            false => SafeFirstAnswer.Action,
            null => SafeFirstAnswer.None,
        };
    }
}
