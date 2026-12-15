using System.Globalization;

namespace IniaAi.WebApp.Components.WorkflowEditor.Common;

/// <summary>
/// The one rule for the age of a moment, such as "Saved 2 hours ago". The time since the moment is
/// rounded down to its largest whole unit: under a minute reads "just now", then minutes, hours, and
/// days up to a week; a moment a week or more ago reads as its date. The analyst app's ageOf and
/// formatAge in the frontend repository follow the same rule, so the two apps give one age for one
/// moment; past a week each app prints the date in its own way, this app in UTC with " UTC" after it
/// and the analyst app in the viewer's local time. <see cref="MomentOf"/> is the one style this app
/// prints a saved time in, such as "7 Dec 2026 18:45 UTC": the date an age falls back to, with its minute.
/// </summary>
public static class AgeWords
{
    private const int DAYS_READ_AS_AN_AGE = 7;
    private const string DATE_FORMAT = "d MMM yyyy";
    private const string MOMENT_FORMAT = $"{DATE_FORMAT} HH:mm";

    public static string Of(DateTime momentUtc, DateTime nowUtc)
    {
        TimeSpan elapsed = nowUtc - momentUtc;

        if (elapsed.TotalMinutes < 1)
        {
            return "just now";
        }

        if (elapsed.TotalHours < 1)
        {
            return Count((int)elapsed.TotalMinutes, "minute");
        }

        if (elapsed.TotalDays < 1)
        {
            return Count((int)elapsed.TotalHours, "hour");
        }

        if (!ReadsAsDate(momentUtc, nowUtc))
        {
            return Count((int)elapsed.TotalDays, "day");
        }

        return $"{momentUtc.ToString(DATE_FORMAT, CultureInfo.InvariantCulture)} UTC";
    }

    /// <summary>Whether the age of a moment reads as its date, because a week or more has passed since.</summary>
    public static bool ReadsAsDate(DateTime momentUtc, DateTime nowUtc)
    {
        return (nowUtc - momentUtc).TotalDays >= DAYS_READ_AS_AN_AGE;
    }

    public static string MomentOf(DateTime momentUtc)
    {
        return $"{momentUtc.ToString(MOMENT_FORMAT, CultureInfo.InvariantCulture)} UTC";
    }

    private static string Count(int count, string unit)
    {
        return count == 1 ? $"1 {unit} ago" : $"{count} {unit}s ago";
    }
}
