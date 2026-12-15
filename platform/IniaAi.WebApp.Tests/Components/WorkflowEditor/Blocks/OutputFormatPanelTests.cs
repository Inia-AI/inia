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
/// A workflow holds several AI Query blocks, each with an Output format validation panel, so the
/// panel's header names the block it belongs to, as the block's Remove button does, and points at
/// the region it opens.
/// </summary>
public class OutputFormatPanelTests : BunitContext
{
    private const string TITLE = "Output format validation";
    private const string BLOCK_NAME = "QA summary of the figures";

    public OutputFormatPanelTests()
    {
        // MudBlazor makes JavaScript calls of its own that no test here is about.
        JSInterop.Mode = JSRuntimeMode.Loose;
        _ = Services.AddMudServices();
    }

    [Fact]
    public void TheHeader_NamesItsBlock_AndPointsAtTheRegionItOpens()
    {
        IRenderedComponent<OutputFormatPanel> panel = RenderPanel(OutputFormatType.None, BLOCK_NAME);
        IElement header = panel.Find("button[aria-expanded]");

        Assert.Equal($"{TITLE}: {BLOCK_NAME}", header.GetAttribute("aria-label"));
        Assert.Equal("false", header.GetAttribute("aria-expanded"));
        Assert.NotNull(panel.Find($"#{header.GetAttribute("aria-controls")}"));
        Assert.StartsWith(TITLE, header.TextContent.Trim(), StringComparison.Ordinal);
    }

    [Fact]
    public void AChosenFormat_ShownInTheHeader_IsInItsNameToo()
    {
        IRenderedComponent<OutputFormatPanel> panel = RenderPanel(OutputFormatType.Json, BLOCK_NAME);
        IElement header = panel.Find("button[aria-expanded]");

        Assert.Contains("Json", header.TextContent, StringComparison.Ordinal);
        Assert.Equal($"{TITLE}, Json: {BLOCK_NAME}", header.GetAttribute("aria-label"));
    }

    [Fact]
    public async Task AnOpenedPanel_SaysSo_AndShowsItsFormatChoiceInTheRegionItPointsAt()
    {
        IRenderedComponent<OutputFormatPanel> panel = RenderPanel(OutputFormatType.None, BLOCK_NAME);

        await panel.PressAsync(() => panel.Find("button[aria-expanded]"));

        IElement header = panel.Find("button[aria-expanded]");
        Assert.Equal("true", header.GetAttribute("aria-expanded"));
        Assert.Contains("Format", panel.Find($"#{header.GetAttribute("aria-controls")}").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnnamedBlock_IsNamedByItsPlace()
    {
        IElement header = RenderPanel(OutputFormatType.None, string.Empty).Find("button[aria-expanded]");

        Assert.Equal($"{TITLE}: block 0", header.GetAttribute("aria-label"));
    }

    private IRenderedComponent<OutputFormatPanel> RenderPanel(OutputFormatType format, string blockName)
    {
        Block block = new(BlockTypes.AiQuery, new Section("Reads documents", new Workflow("test"))) { Name = blockName };
        ((AiQueryProperties)block.Properties).OutputFormatType = format;

        return Render<OutputFormatPanel>(parameters => parameters
            .Add(p => p.Block, block)
            .Add(p => p.BlockChanged, () => { }));
    }
}
