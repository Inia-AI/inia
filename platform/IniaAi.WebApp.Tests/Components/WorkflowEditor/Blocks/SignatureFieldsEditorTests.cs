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
/// The app's expansion panel script makes a panel header a button named by the text inside it. A
/// grouping role around that text hides it from the name, and the header is announced as an
/// unnamed button.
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
    public async Task TheHeader_IsNamedByItsTitle_WithNoGroupAroundIt()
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

        IElement header = editor.Find(".mud-expand-panel-header");
        Assert.Empty(header.QuerySelectorAll("[role=group]"));
        Assert.NotNull(header.QuerySelector(".signature-fields-header"));
        Assert.StartsWith(TITLE, header.TextContent.Trim(), StringComparison.Ordinal);
    }
}
