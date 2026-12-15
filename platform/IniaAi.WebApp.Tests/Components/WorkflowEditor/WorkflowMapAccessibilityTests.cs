using AngleSharp.Dom;
using Bunit;
using IniaAi.Domain.Entities.Workflows;
using IniaAi.WebApp.Components.WorkflowEditor.Components;
using IniaAi.WebApp.Models;
using MudBlazor;
using MudBlazor.Services;
using Block = IniaAi.Domain.Entities.Workflows.Blocks.Block;

namespace IniaAi.WebApp.Tests.Components.WorkflowEditor;

/// <summary>
/// A screen reader lists the workflow map's buttons by name and hears only what a live region says,
/// so each section's palette button names its section, a section with no title still has a name,
/// and a search that matches nothing is announced.
/// </summary>
public class WorkflowMapAccessibilityTests : BunitContext
{
    private const string PALETTE = "Select section title color";
    private const string FIGURES = "QA FIGURES FROM THE PAGE";
    private const string SUMMARY = "QA SUMMARY OF THE FIGURES";
    private const string UNTITLED = "Untitled section";
    private const string NO_MATCH_QUERY = "zzznomatch";

    private readonly Workflow _workflow = new("root");

    public WorkflowMapAccessibilityTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _ = Services.AddMudServices();
        _ = new Section(FIGURES, _workflow) { Title = FIGURES };
        _ = new Section(SUMMARY, _workflow) { Title = SUMMARY };
    }

    [Fact]
    public void EachPaletteButton_NamesTheSectionItRecolours_AndTheTooltipStillReadsAsTheInstruction()
    {
        IRenderedComponent<WorkflowMap> map = RenderMap();

        Assert.Equal(
            [$"{PALETTE}: 0. {FIGURES}", $"{PALETTE}: 1. {SUMMARY}"],
            PaletteButtonNames(map));
        List<IRenderedComponent<MudTooltip>> paletteTooltips =
        [
            .. map.FindComponents<MudTooltip>().Where(tooltip => tooltip.Instance.Text?.Contains("color", StringComparison.OrdinalIgnoreCase) == true),
        ];
        Assert.Equal(2, paletteTooltips.Count);
        Assert.All(paletteTooltips, tooltip => Assert.Equal(PALETTE, tooltip.Instance.Text));
    }

    [Fact]
    public void TwoSectionsWithOneTitle_StillGivePaletteButtonsThatShareNoName()
    {
        _ = new Section(SUMMARY, _workflow) { Title = SUMMARY };

        List<string> names = PaletteButtonNames(RenderMap());

        Assert.Equal(3, names.Count);
        Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ASectionWithNoTitle_ReadsUntitledSection_InItsRowAndInItsPaletteButton(string title)
    {
        _ = new Section(string.Empty, _workflow) { Title = title };

        IRenderedComponent<WorkflowMap> map = RenderMap();

        Assert.Equal([$"0. {FIGURES}", $"1. {SUMMARY}", $"2. {UNTITLED}"], RowTitles(map));
        Assert.Equal($"{PALETTE}: 2. {UNTITLED}", PaletteButtonNames(map)[^1]);
    }

    [Fact]
    public async Task SearchingForTheNameAnUntitledSectionShows_FindsThatSection()
    {
        _ = new Section(string.Empty, _workflow);
        IRenderedComponent<WorkflowMap> map = RenderMap();

        await map.InvokeAsync(() => map.Find("input").Input(UNTITLED));

        map.WaitForAssertion(() => Assert.Equal([$"2. {UNTITLED}"], RowTitles(map)));
    }

    [Fact]
    public async Task ASearchThatMatchesNothing_IsSaidInALiveRegionThatWasThereBeforeTheSearch_AndClearingItEmptiesTheRegion()
    {
        IRenderedComponent<WorkflowMap> map = RenderMap();
        IElement region = LiveRegion(map);
        Assert.Equal(string.Empty, region.TextContent.Trim());

        await map.InvokeAsync(() => map.Find("input").Input(NO_MATCH_QUERY));

        map.WaitForAssertion(() => Assert.Equal(
            $"No sections or blocks match “{NO_MATCH_QUERY}”.",
            LiveRegion(map).TextContent.Trim()));

        await map.InvokeAsync(() => map.Find("input").Input(string.Empty));

        map.WaitForAssertion(() => Assert.Equal(string.Empty, LiveRegion(map).TextContent.Trim()));
        Assert.Equal(2, PaletteButtonNames(map).Count);
    }

    private IRenderedComponent<WorkflowMap> RenderMap()
    {
        return Render<WorkflowMap>(parameters => parameters
            .AddCascadingValue("EditorContext", new WorkflowEditorContext("Corp", _workflow, null!))
            .Add(p => p.WorkflowChangedCallBack, () => { })
            .Add(p => p.ScrollToWorkflowCallback, (string _) => { })
            .Add(p => p.ScrollToBlockCallback, ((Block, string) _) => { })
            .Add(p => p.ExecuteAllSectionsCallback, () => { }));
    }

    private static List<string> PaletteButtonNames(IRenderedComponent<WorkflowMap> map)
    {
        return
        [
            .. map.FindAll("button[aria-label]")
                .Select(button => button.GetAttribute("aria-label")!)
                .Where(name => name.StartsWith(PALETTE, StringComparison.Ordinal))
        ];
    }

    private static List<string> RowTitles(IRenderedComponent<WorkflowMap> map)
    {
        return [.. map.FindAll(".map-section-title").Select(row => row.TextContent.Trim())];
    }

    private static IElement LiveRegion(IRenderedComponent<WorkflowMap> map)
    {
        return map.Find("[role=status]");
    }
}
