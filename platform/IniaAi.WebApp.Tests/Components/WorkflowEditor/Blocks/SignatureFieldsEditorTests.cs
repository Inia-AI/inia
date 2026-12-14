using AngleSharp.Dom;
using Bunit;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Domain.Entities.Workflows;
using IniaAi.Domain.Entities.Workflows.Blocks.Properties;
using IniaAi.Domain.Entities.Workflows.Enums;
using IniaAi.WebApp.Components.WorkflowEditor.Components.Blocks;
using IniaAi.WebApp.Services.Signatures;
using Microsoft.Extensions.DependencyInjection;
using Block = IniaAi.Domain.Entities.Workflows.Blocks.Block;

namespace IniaAi.WebApp.Tests.Components.WorkflowEditor.Blocks;

/// <summary>
/// The Signature fields header of a block names the block it belongs to and points at the region
/// it opens, so a screen-reader user moving between blocks can tell their panels apart.
/// </summary>
public class SignatureFieldsEditorTests : SignedInRenderTest
{
    private const string FIELD = "client_signature";
    private const string TITLE = "Signature fields";

    public SignatureFieldsEditorTests()
    {
        _ = Services.AddScoped<ISignatureOverrideReader, SignatureOverrideReader>();
    }

    [Fact]
    public async Task TheHeader_NamesItsBlock_AndPointsAtTheRegionItOpens()
    {
        _ = await SignInAsync("editor@inia.ai", Roles.USER, Roles.WORKFLOW_EDITOR);
        Workflow workflow = new("root");
        workflow.SignatureFields.Add(new WorkflowSignatureField { Name = FIELD, DisplayName = "Client signature", Workflow = workflow });
        Block block = new(BlockTypes.AiQuery, new Section("Letters", workflow) { Title = "Letters" })
        {
            Name = "Letter",
            Properties = new AiQueryProperties { UserPromptTemplate = $"Sign with {{{FIELD}}}." },
        };

        IRenderedComponent<SignatureFieldsEditor> editor = RenderInApp<SignatureFieldsEditor>(parameters => parameters
            .Add(p => p.Block, block)
            .Add(p => p.BlockChanged, () => { }));

        IElement header = editor.Find("button[aria-expanded]");
        Assert.Equal($"{TITLE}, 1: Letter", header.GetAttribute("aria-label"));
        Assert.NotNull(header.QuerySelector(".signature-fields-header"));
        Assert.StartsWith(TITLE, header.TextContent.Trim(), StringComparison.Ordinal);
        Assert.NotNull(editor.Find($"#{header.GetAttribute("aria-controls")}"));
    }
}
