using Bunit;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Testing;
using IniaAi.WebApi.Contracts.Enums;
using IniaAi.WebApi.Contracts.Responses.SharedComponents;
using IniaAi.WebApp.Components.WorkflowEditor.Components;
using Microsoft.Extensions.DependencyInjection;

namespace IniaAi.WebApp.Tests.Components.WorkflowEditor;

/// <summary>
/// A version history is a list of versions with buttons beside each one, not a list a user picks
/// from, so a screen reader hears each version apart from its actions.
/// </summary>
public class VersionHistoryListTests : SignedInRenderTest
{
    private const string VERSION_HISTORY = "Version history";

    private static readonly DateTimeOffset _now = new(2026, 12, 14, 11, 45, 30, TimeSpan.Zero);

    public VersionHistoryListTests()
    {
        _ = Services.AddSingleton<TimeProvider>(new ManualClock(_now));
    }

    [Fact]
    public async Task TheComponentVersionHistory_IsANamedListOfItems_NotAListboxOfOptions()
    {
        _ = await SignInAsync("editor@inia.ai", Roles.USER, Roles.WORKFLOW_EDITOR);
        var component = new SharedComponentSummaryDto(
            "component-1", SharedComponentKind.Block, "QA block", null, null, null,
            SharedComponentState.Active, "version-2", "hash-2", DateTime.UtcNow, 0, []);
        List<SharedComponentVersionDto> versions =
        [
            new("version-2", "hash-2", "version-1", DateTime.UtcNow, "user-1", "QA Editor", false, "Second version"),
            new("version-1", "hash-1", null, DateTime.UtcNow.AddHours(-1), "user-1", "QA Editor", false, "First version"),
        ];

        IRenderedComponent<SharedComponentHistory> history = RenderInApp<SharedComponentHistory>(parameters => parameters
            .Add(p => p.OrganizationId, ORGANIZATION_ID)
            .Add(p => p.UserId, "user-1")
            .Add(p => p.Component, component)
            .Add(p => p.Versions, versions));

        Assert.Equal(VERSION_HISTORY, history.Find("[role=list]").GetAttribute("aria-label"));
        Assert.Empty(history.FindAll("[role=listbox], [role=option]"));
        Assert.Equal(2, history.FindAll("[role=listitem]").Count);
        Assert.Contains(history.FindAll("button"), button => button.TextContent.Trim() == "Show changes");
    }

    [Fact]
    public async Task AVersionSavedWithinAWeek_ShowsTheTimeOfTheSaveBesideItsAge()
    {
        IRenderedComponent<SharedComponentHistory> history = await RenderOneVersionSavedAsync(_now.UtcDateTime.AddHours(-1).AddMinutes(-3));

        AngleSharp.Dom.IElement row = history.Find("[role=listitem]");
        AngleSharp.Dom.IElement time = row.QuerySelector("time")!;
        Assert.Equal("14 Dec 2026 10:42 UTC", time.TextContent.Trim());
        Assert.Matches(Components.SavedTimeStyle.PATTERN, time.TextContent.Trim());
        Assert.Equal("2026-12-14T10:42:30Z", time.GetAttribute("datetime"));
        Assert.Contains("Saved 1 hour ago by QA Editor 4", row.TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AVersionSavedAWeekOrMoreAgo_ReadsAsTheTimeOfTheSave_WithoutRepeatingItsDate()
    {
        IRenderedComponent<SharedComponentHistory> history = await RenderOneVersionSavedAsync(new DateTime(2026, 12, 6, 18, 45, 12, DateTimeKind.Utc));

        AngleSharp.Dom.IElement row = history.Find("[role=listitem]");
        Assert.Equal("6 Dec 2026 18:45 UTC", row.QuerySelector("time")!.TextContent);
        Assert.Contains("Saved 6 Dec 2026 18:45 UTC by QA Editor 4", row.TextContent, StringComparison.Ordinal);
        Assert.Equal("2026-12-06T18:45:12Z", row.QuerySelector("time")!.GetAttribute("datetime"));
        Assert.DoesNotContain("6 Dec 2026 UTC", row.TextContent, StringComparison.Ordinal);
        Assert.Single(row.QuerySelectorAll("time"));
    }

    private async Task<IRenderedComponent<SharedComponentHistory>> RenderOneVersionSavedAsync(DateTime saved)
    {
        _ = await SignInAsync("editor@inia.ai", Roles.USER, Roles.WORKFLOW_EDITOR);
        var component = new SharedComponentSummaryDto(
            "component-1", SharedComponentKind.Block, "QA block", null, null, null,
            SharedComponentState.Active, "version-1", "hash-1", saved, 0, []);
        List<SharedComponentVersionDto> versions =
        [
            new("version-1", "hash-1", null, saved, "user-1", "QA Editor 4", false, "First version"),
        ];

        return RenderInApp<SharedComponentHistory>(parameters => parameters
            .Add(p => p.OrganizationId, ORGANIZATION_ID)
            .Add(p => p.UserId, "user-1")
            .Add(p => p.Component, component)
            .Add(p => p.Versions, versions));
    }
}
