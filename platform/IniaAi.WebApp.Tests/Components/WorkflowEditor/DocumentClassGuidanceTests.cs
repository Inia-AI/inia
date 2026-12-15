using Bunit;
using IniaAi.Domain.Entities.Workflows;
using IniaAi.Domain.Entities.Workflows.Enums;
using IniaAi.Domain.Serialization;
using IniaAi.WebApp.Components.WorkflowEditor.Common;
using IniaAi.WebApp.Components.WorkflowEditor.Components;
using MudBlazor.Services;
using Block = IniaAi.Domain.Entities.Workflows.Blocks.Block;

namespace IniaAi.WebApp.Tests.Components.WorkflowEditor;

/// <summary>
/// A block with no document classes to offer says where its classes come from: a workflow defines
/// them on its own Document Classes tab, while a block in the Component Library belongs to no workflow.
/// </summary>
public class DocumentClassGuidanceTests : BunitContext
{
    private const string WORKFLOW_GUIDANCE = "Define document classes at the workflow level to use them here.";
    private const string LIBRARY_GUIDANCE = "Library components have no document classes of their own.";
    private const string REQUIRED_OUTPUT_CLASS = "Select an output document class for this block.";

    public DocumentClassGuidanceTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _ = Services.AddMudServices();
    }

    [Fact]
    public void ANewBlockInTheLibrary_SaysLibraryComponentsHaveNoClassesOfTheirOwn_AndNotToDefineThemOnAWorkflow()
    {
        Block block = SharedComponentDefinitionMount.BuildNewBlockHost("QA scratch").Blocks.Single();

        string text = RenderSelector(block).Markup;

        Assert.DoesNotContain(WORKFLOW_GUIDANCE, text, StringComparison.Ordinal);
        Assert.Contains(LIBRARY_GUIDANCE, text, StringComparison.Ordinal);
    }

    [Fact]
    public void ABlockOfAStoredLibraryComponent_SaysTheSame()
    {
        Block stored = new(BlockTypes.AiQuery, new Section("Source", new Workflow("source")), 0, "qa_block");
        string definitionJson = new SharedComponentContentNormalizer(new WorkflowCanonicalizer()).ToDefinitionJson(stored);
        Section mounted = SharedComponentDefinitionMount.BuildViewSection(
            WebApi.Contracts.Enums.SharedComponentKind.Block, "QA component", definitionJson);

        string text = RenderSelector(mounted.Blocks.Single()).Markup;

        Assert.DoesNotContain(WORKFLOW_GUIDANCE, text, StringComparison.Ordinal);
        Assert.Contains(LIBRARY_GUIDANCE, text, StringComparison.Ordinal);
    }

    [Fact]
    public void ARequiredOutputClassInTheLibrary_IsNotMarkedMissing_ForTheLibraryHasNoClassToPick()
    {
        Section host = SharedComponentDefinitionMount.BuildNewSectionHost("QA scratch");
        Block block = new(BlockTypes.Json2Xlsx, host, 0, "qa_workbook");

        string text = RenderSelector(block, required: true).Markup;

        Assert.DoesNotContain(REQUIRED_OUTPUT_CLASS, text, StringComparison.Ordinal);
        Assert.Contains(LIBRARY_GUIDANCE, text, StringComparison.Ordinal);
    }

    [Fact]
    public void ARequiredOutputClassInAWorkflow_IsStillMarkedMissing()
    {
        Block block = new(BlockTypes.Json2Xlsx, new Section("Summary", new Workflow("QA-type")), 0, "qa_workbook");

        string text = RenderSelector(block, required: true).Markup;

        Assert.Contains(REQUIRED_OUTPUT_CLASS, text, StringComparison.Ordinal);
    }

    [Fact]
    public void ABlockInAWorkflowWithNoClasses_StillSaysToDefineThemAtTheWorkflowLevel()
    {
        Block block = new(BlockTypes.AiQuery, new Section("Summary", new Workflow("QA-type")), 0, "qa_summary");

        string text = RenderSelector(block).Markup;

        Assert.Contains(WORKFLOW_GUIDANCE, text, StringComparison.Ordinal);
        Assert.DoesNotContain(LIBRARY_GUIDANCE, text, StringComparison.Ordinal);
    }

    private IRenderedComponent<DocumentClassSelector> RenderSelector(Block block, bool required = false)
    {
        return Render<DocumentClassSelector>(parameters => parameters
            .Add(p => p.Block, block)
            .Add(p => p.IsOutputClasses, required)
            .Add(p => p.Required, required));
    }
}
