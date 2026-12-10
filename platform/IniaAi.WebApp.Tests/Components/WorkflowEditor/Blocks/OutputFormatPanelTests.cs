using AngleSharp.Dom;
using Bunit;
using IniaAi.Domain.Entities.Workflows;
using IniaAi.Domain.Entities.Workflows.Blocks.Properties;
using IniaAi.Domain.Entities.Workflows.Enums;
using IniaAi.WebApp.Components.WorkflowEditor.Components.Blocks;
using MudBlazor.Services;
using Block = IniaAi.Domain.Entities.Workflows.Blocks.Block;

namespace IniaAi.WebApp.Tests.Components.WorkflowEditor.Blocks;

/// <summary>
/// The app's expansion panel script makes a panel header a button named by the text inside it. A
/// grouping role around that text hides it from the name, and the header is announced as an
/// unnamed button.
/// </summary>
public class OutputFormatPanelTests : BunitContext
{
    private const string TITLE = "Output format validation";

    public OutputFormatPanelTests()
    {
        // MudBlazor makes JavaScript calls of its own that no test here is about.
        JSInterop.Mode = JSRuntimeMode.Loose;
        _ = Services.AddMudServices();
    }

    [Fact]
    public void TheHeader_IsNamedByItsTitle_WithNoGroupAroundIt()
    {
        IElement header = RenderPanel(OutputFormatType.None).Find(".mud-expand-panel-header");

        Assert.Empty(header.QuerySelectorAll("[role=group]"));
        Assert.Equal(TITLE, Words(header));
    }

    [Fact]
    public void AChosenFormat_LeavesTheTitleAtTheStartOfTheName()
    {
        IElement header = RenderPanel(OutputFormatType.Json).Find(".mud-expand-panel-header");

        Assert.Empty(header.QuerySelectorAll("[role=group]"));
        Assert.StartsWith(TITLE, Words(header), StringComparison.Ordinal);
    }

    private IRenderedComponent<OutputFormatPanel> RenderPanel(OutputFormatType format)
    {
        Block block = new(BlockTypes.AiQuery, new Section("Reads documents", new Workflow("test")));
        ((AiQueryProperties)block.Properties).OutputFormatType = format;

        return Render<OutputFormatPanel>(parameters => parameters
            .Add(p => p.Block, block)
            .Add(p => p.BlockChanged, () => { }));
    }

    private static string Words(IElement element)
    {
        return string.Join(' ', element.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}
