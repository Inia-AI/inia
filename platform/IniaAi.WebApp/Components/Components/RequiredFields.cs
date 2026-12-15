using MudBlazor;

namespace IniaAi.WebApp.Components.Components;

/// <summary>
/// Checks a form's required fields, text fields and selects, together when it is submitted. Each empty or invalid one
/// shows its own message, reads as invalid and points at that message, and focus moves to the first of
/// them, where a screen reader announces the field, its invalid state and the message.
/// </summary>
public static class RequiredFields
{
    public const string ENTER_AN_ID = "Enter an ID.";
    public const string ENTER_A_NAME = "Enter a name.";

    /// <returns>Whether every field passes its checks. A field that is not on screen counts as passing.</returns>
    public static async Task<bool> AreValidAsync(params MudBaseInput<string>?[] fields)
    {
        MudBaseInput<string>? firstInvalid = null;
        foreach (MudBaseInput<string> field in fields.OfType<MudBaseInput<string>>())
        {
            await field.ValidateAsync();
            if (field.HasErrors)
            {
                firstInvalid ??= field;
            }
        }

        if (firstInvalid is not null)
        {
            await firstInvalid.FocusAsync();
        }

        return firstInvalid is null;
    }
}
