using Bunit;
using IniaAi.Testing;
using IniaAi.WebApp.Components.WorkflowEditor.Components;
using IniaAi.WebApp.Services;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;

namespace IniaAi.WebApp.Tests.Components.WorkflowEditor;

/// <summary>
/// An age that stays on screen keeps current without a reload, and two ages of one moment read the
/// same, however far apart they rendered.
/// </summary>
public class VersionStampAgeTests : BunitContext
{
    private static readonly DateTimeOffset _start = new(2026, 11, 27, 19, 47, 54, TimeSpan.Zero);

    private readonly ManualClock _clock = new(_start);

    public VersionStampAgeTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _ = Services.AddMudServices();
        _ = Services.AddSingleton<TimeProvider>(_clock);
        _ = Services.AddScoped<AgeClock>();
    }

    [Fact]
    public void AnAgeOnScreen_MovesOnAsTimePasses_WithoutARender()
    {
        IRenderedComponent<VersionStamp> stamp = RenderStamp(_start.UtcDateTime.AddMinutes(-20).AddSeconds(-30));
        Assert.Equal("Last saved 20 minutes ago by QA Editor 1", stamp.Find(".mud-typography").TextContent);

        _clock.Advance(TimeSpan.FromSeconds(40));

        stamp.WaitForAssertion(() =>
            Assert.Equal("Last saved 21 minutes ago by QA Editor 1", stamp.Find(".mud-typography").TextContent));
    }

    [Fact]
    public void TwoAgesOfOneMoment_ReadTheSame_WhenOneRendersAfterAMinutePassedForTheOther()
    {
        DateTime saved = _start.UtcDateTime.AddMinutes(-20).AddSeconds(-55);
        IRenderedComponent<VersionStamp> toolbar = RenderStamp(saved);

        _clock.Advance(TimeSpan.FromSeconds(7));
        IRenderedComponent<VersionStamp> history = RenderStamp(saved);

        Assert.Equal(toolbar.Find(".mud-typography").TextContent, history.Find(".mud-typography").TextContent);

        _clock.Advance(TimeSpan.FromSeconds(3));

        toolbar.WaitForAssertion(() => Assert.Contains("21 minutes ago", toolbar.Find(".mud-typography").TextContent));
        history.WaitForAssertion(() => Assert.Contains("21 minutes ago", history.Find(".mud-typography").TextContent));
    }

    [Fact]
    public void AnAgeAlone_CarriesTheMomentItCounts_AsItsTitleAndMachineReadableTime()
    {
        IRenderedComponent<VersionStamp> stamp = RenderStamp(new DateTime(2026, 11, 27, 19, 27, 0, DateTimeKind.Utc));

        AngleSharp.Dom.IElement time = stamp.Find("time");
        Assert.Equal("20 minutes ago", time.TextContent);
        Assert.Equal("27 Nov 2026 19:27 UTC", time.GetAttribute("title"));
        Assert.Equal("2026-11-27T19:27:00Z", time.GetAttribute("datetime"));
        Assert.Equal("Last saved 20 minutes ago by QA Editor 1", stamp.Find(".mud-typography").TextContent);
    }

    private IRenderedComponent<VersionStamp> RenderStamp(DateTime savedUtc)
    {
        return Render<VersionStamp>(parameters => parameters
            .Add(p => p.When, savedUtc)
            .Add(p => p.Verb, "Last saved")
            .Add(p => p.Author, "QA Editor 1"));
    }
}
