namespace IniaAi.WebApp.Tests.Components;

/// <summary>The one way the admin app prints when something was saved, such as "7 Dec 2026 18:45 UTC".</summary>
public static class SavedTimeStyle
{
    public const string PATTERN = @"^\d{1,2} [A-Z][a-z]{2} \d{4} \d{2}:\d{2} UTC( · .+)?$";
}
