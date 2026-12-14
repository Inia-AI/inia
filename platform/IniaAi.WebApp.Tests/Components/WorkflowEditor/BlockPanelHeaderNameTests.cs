using AngleSharp.Dom;
using Bunit;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Domain.Entities.Workflows;
using IniaAi.Domain.Entities.Workflows.Enums;
using IniaAi.WebApp.Components.WorkflowEditor.Components;
using IniaAi.WebApp.Services.Signatures;
using Microsoft.Extensions.DependencyInjection;
using Block = IniaAi.Domain.Entities.Workflows.Blocks.Block;

namespace IniaAi.WebApp.Tests.Components.WorkflowEditor;

/// <summary>
/// Every block card holds the same panels, so a screen-reader user moving between blocks hears each
/// panel header with the name of its block, as the block's Remove and More block actions buttons
/// already say it, and each header points at the region it opens.
/// </summary>
public class BlockPanelHeaderNameTests : DesignerPageOpeningTest
{
    private const string BLOCK_NAME = "QA summary of the figures";

    public BlockPanelHeaderNameTests(ITestOutputHelper output)
        : base(output)
    {
        _ = Services.AddScoped<ISignatureOverrideReader, SignatureOverrideReader>();
    }

    [Theory]
    [InlineData("Text inputs")]
    [InlineData("Output format validation")]
    [InlineData("Advanced settings")]
    public async Task AnAiQueryBlocksPanelHeader_NamesTheBlock_AndPointsAtTheRegionItOpens(string panel)
    {
        IRenderedComponent<BlockInteraction> card = await RenderCardAsync();

        IElement header = Header(card, panel);

        Assert.Equal($"{panel}: {BLOCK_NAME}", header.GetAttribute("aria-label"));
        Assert.NotNull(card.Find($"#{header.GetAttribute("aria-controls")}"));
    }

    [Theory]
    [InlineData(BlockTypes.CalculateNumber, "Available functions")]
    [InlineData(BlockTypes.DynamicChart, "Chart styling")]
    [InlineData(BlockTypes.IntelligentSearch, "Crawling & filters")]
    [InlineData(BlockTypes.StringManipulation, "Available operations")]
    public async Task ABlockTypesOwnPanelHeader_NamesTheBlock_AndPointsAtTheRegionItOpens(BlockTypes type, string panel)
    {
        IRenderedComponent<BlockInteraction> card = await RenderCardAsync(type);

        IElement header = Header(card, panel);

        Assert.Equal($"{panel}: {BLOCK_NAME}", header.GetAttribute("aria-label"));
        Assert.NotNull(card.Find($"#{header.GetAttribute("aria-controls")}"));
    }

    [Theory]
    [InlineData(BlockTypes.CalculateNumber, "Available functions")]
    [InlineData(BlockTypes.StringManipulation, "Available operations")]
    public async Task EachHelpSectionInsideAHelpPanel_NamesTheBlockToo(BlockTypes type, string panel)
    {
        IRenderedComponent<BlockInteraction> card = await RenderCardAsync(type);

        await card.InvokeAsync(() => Header(card, panel).Click());

        List<IElement> sections = [.. card.Find($"#{Header(card, panel).GetAttribute("aria-controls")}").QuerySelectorAll("button[aria-expanded]")];
        Assert.NotEmpty(sections);
        Assert.All(sections, section => Assert.EndsWith($": {BLOCK_NAME}", section.GetAttribute("aria-label"), StringComparison.Ordinal));
    }

    [Fact]
    public async Task OpeningAdvancedSettings_SaysSo_AndFillsTheRegionTheHeaderPointsAt()
    {
        IRenderedComponent<BlockInteraction> card = await RenderCardAsync();

        await card.InvokeAsync(() => Header(card, "Advanced settings").Click());

        IElement header = Header(card, "Advanced settings");
        Assert.Equal("true", header.GetAttribute("aria-expanded"));
        Assert.Contains("On failure", card.Find($"#{header.GetAttribute("aria-controls")}").TextContent, StringComparison.Ordinal);
    }

    private async Task<IRenderedComponent<BlockInteraction>> RenderCardAsync(BlockTypes type = BlockTypes.AiQuery)
    {
        _ = await SignInAsync("editor@example.test", Roles.USER, Roles.WORKFLOW_EDITOR);
        Section section = new("Figures", new Workflow("QA chain")) { Title = "Figures" };
        Block block = new(type, section) { Name = BLOCK_NAME };

        return RenderInApp<BlockInteraction>(parameters => parameters
            .Add(p => p.Block, block)
            .Add(p => p.BlockChanged, () => { }));
    }

    private static IElement Header(IRenderedComponent<BlockInteraction> card, string panel)
    {
        return card.FindAll("button[aria-expanded]")
            .Single(button => button.QuerySelector(".editor-card-title")?.TextContent.Trim() == panel);
    }
}
