using IniaAi.WebApp.Components.WorkflowEditor.Common;

namespace IniaAi.WebApp.Tests.Components.WorkflowEditor.Common;

/// <summary>
/// The analyst app's age helper (formatAge in the frontend repository) runs the same cases, so the
/// two apps give one age for one moment.
/// </summary>
public class AgeWordsTests
{
    private static readonly DateTime _now = new(2026, 11, 2, 20, 26, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(-30, "just now")]
    [InlineData(0, "just now")]
    [InlineData(59, "just now")]
    [InlineData(60, "1 minute ago")]
    [InlineData(119, "1 minute ago")]
    [InlineData(59 * 60 + 59, "59 minutes ago")]
    [InlineData(60 * 60, "1 hour ago")]
    [InlineData(95 * 60, "1 hour ago")]
    [InlineData(119 * 60, "1 hour ago")]
    [InlineData(120 * 60, "2 hours ago")]
    [InlineData(24 * 3600 - 60, "23 hours ago")]
    [InlineData(24 * 3600, "1 day ago")]
    [InlineData(36 * 3600, "1 day ago")]
    [InlineData(48 * 3600 - 60, "1 day ago")]
    [InlineData(48 * 3600, "2 days ago")]
    [InlineData(7 * 24 * 3600 - 60, "6 days ago")]
    public void AnAge_IsTheTimeSince_RoundedDownToItsLargestWholeUnit(int secondsAgo, string expected)
    {
        Assert.Equal(expected, AgeWords.Of(_now.AddSeconds(-secondsAgo), _now));
    }

    [Fact]
    public void AMomentAWeekOrMoreAgo_ReadsAsItsDate()
    {
        Assert.Equal("26 Oct 2026 UTC", AgeWords.Of(_now.AddDays(-7), _now));
    }

    [Fact]
    public void ASavedMoment_ReadsAsItsDateAndMinuteInUtc_InTheStyleAnAgeFallsBackTo()
    {
        Assert.Equal("7 Dec 2026 18:45 UTC", AgeWords.MomentOf(new DateTime(2026, 12, 7, 18, 45, 59, DateTimeKind.Utc)));
        Assert.Equal("26 Oct 2026 20:26 UTC", AgeWords.MomentOf(_now.AddDays(-7)));
    }
}
