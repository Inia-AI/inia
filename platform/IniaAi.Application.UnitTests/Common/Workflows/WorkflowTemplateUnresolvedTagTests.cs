using IniaAi.Application.Common.Workflows;
using Newtonsoft.Json.Linq;

namespace IniaAi.Application.UnitTests.Common.Workflows;

/// <summary>
/// The unresolved-tag warnings on real templates, scaled down: CS Corporates' parameterized
/// page-number section and the blocks that read its variants, and Corp Type A's web call that
/// reads its own text inputs beside a stop gate nothing produces.
/// </summary>
public class WorkflowTemplateUnresolvedTagTests
{
    private const string PARAMETERIZED_FIXTURE = "ParameterizedPageNumbers.workflow.json";
    private const string TEXT_INPUTS_AND_GATE_FIXTURE = "TextInputsAndGate.workflow.json";
    private const string UNRESOLVED_REASON = "which does not match any block, variable, document class, or reserved input.";
    private const string STATEMENT_PAGES_PATH = "Sections[3].Blocks[0]";
    private const string SECTIONS = "Sections";
    private const string SHARED_ID = "same-id";

    private readonly WorkflowTemplateStructuralValidator _validator = new();

    [Fact]
    public void VariantTags_SiblingTags_AndParameters_OfAParameterizedSection_DoNotWarn()
    {
        WorkflowStructuralValidationResult result = _validator.Validate(LoadFixture(PARAMETERIZED_FIXTURE).ToString());

        Assert.True(result.IsValid);
        Assert.Empty(UnresolvedTagWarnings(result));
    }

    [Theory]
    [InlineData("IS_Pages_QR")]
    [InlineData("IS_Pages")]
    [InlineData("IS_Page_AR")]
    public void ATagNoVariantProduces_StillWarns(string tag)
    {
        JObject workflow = LoadFixture(PARAMETERIZED_FIXTURE);
        StatementPagesRag(workflow)["ExactIndexesInput"] = $"{{{tag}.answer}},{{BS_Pages_AR.answer}}";

        WorkflowStructuralValidationResult result = _validator.Validate(workflow.ToString());

        WorkflowStructuralValidationWarning warning = Assert.Single(UnresolvedTagWarnings(result));
        Assert.Equal(STATEMENT_PAGES_PATH, warning.Path);
        Assert.Equal($"Block 'FS_Text_AR' references '{{{tag}}}', {UNRESOLVED_REASON}", warning.Message);
    }

    [Fact]
    public void AParameterNoVariantDefines_StillWarns()
    {
        JObject workflow = LoadFixture(PARAMETERIZED_FIXTURE);
        BlocksOf(workflow, 2)[2]!["Properties"]!["TextTemplate"] += "\n{PERIOD}";

        WorkflowStructuralValidationResult result = _validator.Validate(workflow.ToString());

        WorkflowStructuralValidationWarning warning = Assert.Single(UnresolvedTagWarnings(result));
        Assert.Equal("Sections[2].Blocks[2]", warning.Path);
        Assert.Equal($"Block 'IS_Pages' references '{{PERIOD}}', {UNRESOLVED_REASON}", warning.Message);
    }

    [Fact]
    public void ABlocksOwnTextInputs_DoNotWarn_ATagNothingProduces_Does_AndAGateWarnsOnceOnItsSection()
    {
        WorkflowStructuralValidationResult result = _validator.Validate(LoadFixture(TEXT_INPUTS_AND_GATE_FIXTURE).ToString());

        Assert.Equal(
            [
                new WorkflowStructuralValidationWarning(
                    "Sections[1].Blocks[2]",
                    $"Block 'Web_Profile_isearch' references '{{nameParent}}', {UNRESOLVED_REASON}"),
                new WorkflowStructuralValidationWarning(
                    "Sections[2]",
                    $"Section 'Extract - Annual Report' stop gate references '{{verify_annual_report}}', {UNRESOLVED_REASON}"),
            ],
            UnresolvedTagWarnings(result));
    }

    [Fact]
    public void TwoBlocksSentWithOneId_SkipTheReferenceCheck_WithAWarningThatSaysSo()
    {
        JObject workflow = LoadFixture(PARAMETERIZED_FIXTURE);
        foreach (JObject block in BlocksOf(workflow, 2).Cast<JObject>())
        {
            block["Id"] = SHARED_ID;
        }

        WorkflowStructuralValidationResult result = _validator.Validate(workflow.ToString());

        Assert.True(result.IsValid);
        Assert.Contains(
            new WorkflowStructuralValidationWarning(
                SECTIONS,
                $"Blocks share the id '{SHARED_ID}', so references were not checked. Leave block ids out of the workflow to have new ones assigned."),
            result.Warnings);
    }

    private static JObject LoadFixture(string fileName)
    {
        return JObject.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Common", "Workflows", "Fixtures", fileName)));
    }

    private static JArray BlocksOf(JObject workflow, int sectionIndex)
    {
        return (JArray)workflow[SECTIONS]![sectionIndex]!["Blocks"]!;
    }

    private static JObject StatementPagesRag(JObject workflow)
    {
        return (JObject)BlocksOf(workflow, 3)[0]!["RagSettings"]![0]!;
    }

    private static List<WorkflowStructuralValidationWarning> UnresolvedTagWarnings(WorkflowStructuralValidationResult result)
    {
        return [.. result.Warnings.Where(warning => warning.Message.EndsWith(UNRESOLVED_REASON, StringComparison.Ordinal))];
    }
}
