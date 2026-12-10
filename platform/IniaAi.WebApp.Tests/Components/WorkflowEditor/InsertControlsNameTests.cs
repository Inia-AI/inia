using AngleSharp.Dom;
using Bunit;
using IniaAi.WebApp.Components.WorkflowEditor.Components;
using MudBlazor.Services;

namespace IniaAi.WebApp.Tests.Components.WorkflowEditor;

/// <summary>
/// The editor repeats its insert controls at every gap between sections and between blocks, so a
/// screen reader or voice control user tells them apart by the place each one inserts.
/// </summary>
public class InsertControlsNameTests : BunitContext
{
    private const string ADD_SECTION = "Add Section";

    public InsertControlsNameTests()
    {
        // MudBlazor makes JavaScript calls of its own that no test here is about.
        JSInterop.Mode = JSRuntimeMode.Loose;
        _ = Services.AddMudServices();
    }

    [Fact]
    public void EveryInsertButton_NamesWhereItInserts_AfterItsVisibleLabel_AndTheRowAddsNoNameOfItsOwn()
    {
        IRenderedComponent<InsertControls> gap = RenderGap("after QA FIXTURE PAGE");

        Assert.Null(gap.Find("[role=group]").GetAttribute("aria-label"));
        Assert.Equal(
            ["Add Section after QA FIXTURE PAGE", "Add Separator after QA FIXTURE PAGE", "From Library… after QA FIXTURE PAGE"],
            InsertButtonNames(gap));
        Assert.All(gap.FindAll("button"), button =>
            Assert.StartsWith(button.TextContent.Trim(), button.GetAttribute("aria-label"), StringComparison.Ordinal));
    }

    [Fact]
    public void TwoGaps_ShareNoName()
    {
        List<string> before = InsertButtonNames(RenderGap("before QA FIXTURE PAGE"));
        List<string> after = InsertButtonNames(RenderGap("after QA FIXTURE PAGE"));

        Assert.Equal(3, before.Count);
        Assert.Empty(before.Intersect(after));
    }

    private IRenderedComponent<InsertControls> RenderGap(string position)
    {
        return Render<InsertControls>(parameters => parameters
            .Add(p => p.Label, ADD_SECTION)
            .Add(p => p.Position, position)
            .Add(p => p.OnInsert, () => { })
            .Add(p => p.OnInsertSeparator, () => { })
            .Add(p => p.OnInsertFromLibrary, () => { }));
    }

    private static List<string> InsertButtonNames(IRenderedComponent<InsertControls> gap)
    {
        return [.. gap.FindAll("button").Select(button => button.GetAttribute("aria-label") ?? string.Empty)];
    }
}
