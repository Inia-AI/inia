using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using IniaAi.Application.ReportAgent;

namespace IniaAi.Application.UnitTests.ReportAgent;

/// <summary>
/// What Inia is told about its tools: each definition pinned by its hash, its schema closed and
/// bounded, and the instructions naming no tool the server does not list.
/// </summary>
public sealed partial class ReportAgentToolsTests
{
    private const int MAX_DESCRIPTION_LENGTH = 4096;

    /// <summary>
    /// The hash of <c>propose_paragraph_edit</c>'s description, schema and annotations. A change to
    /// any of them changes what Inia is told: review the new text, then update this value.
    /// </summary>
    private const string PROPOSE_PARAGRAPH_EDIT_SHA256 = "4882cb587e7f76fead93ede806faccdc08aafefcd1ca32258d675b390d7d318f";

    [Fact]
    public void ProposeParagraphEdit_MatchesItsSnapshot_AndItsLimits()
    {
        Assert.Equal(PROPOSE_PARAGRAPH_EDIT_SHA256, Snapshot(ReportAgentTools.ProposeParagraphEdit));
        Assert.Equal(
            (64, 50_000, 500, 20, 100, 300, 100_000),
            (ReportAgentTools.PARAGRAPH_ID_MAX_LENGTH, ReportAgentTools.NEW_TEXT_MAX_LENGTH, ReportAgentTools.EXPLANATION_MAX_LENGTH,
                ReportAgentTools.MAX_SOURCES, ReportAgentTools.FIGURE_MAX_LENGTH, ReportAgentTools.DOCUMENT_MAX_LENGTH, ReportAgentTools.MAX_PAGE));
    }

    [Fact]
    public void TheToolNameCheck_FindsANameWithOrWithoutBackticks()
    {
        Assert.Equal(
            ["propose_paragraph_edit", "fx_rate"],
            ToolNameRegex().Matches("Call propose_paragraph_edit, then `fx_rate`, never report.json or report-agent.").Select(static match => match.Groups[1].Value));
    }

    [Fact]
    public void EveryTool_HasADescriptionUnder4096Characters_AClosedBoundedSchema_AndItsAnnotations()
    {
        foreach (ReportAgentTool tool in ReportAgentTools.All)
        {
            Assert.InRange(tool.Description.Length, 1, MAX_DESCRIPTION_LENGTH - 1);
            AssertClosedAndBounded(tool.InputSchema, tool.Name);
            Assert.False(tool.Annotations.OpenWorld);
            Assert.False(tool.Annotations.Destructive);
        }

        JsonObject properties = ReportAgentTools.ProposeParagraphEdit.InputSchema["properties"]!.AsObject();
        Assert.NotNull(properties["paragraphId"]!["pattern"]);
        Assert.Equal("^[0-9a-f]{64}$", properties["baseSha256"]!["pattern"]!.GetValue<string>());
        Assert.Equal(ReportAgentTools.NEW_TEXT_MAX_LENGTH, properties["newText"]!["maxLength"]!.GetValue<int>());
        Assert.Equal(ReportAgentTools.EXPLANATION_MAX_LENGTH, properties["explanation"]!["maxLength"]!.GetValue<int>());
        Assert.Equal(ReportAgentTools.MAX_SOURCES, properties["sources"]!["maxItems"]!.GetValue<int>());
        Assert.DoesNotContain("reason", properties.Select(static property => property.Key));
    }

    [Fact]
    public void TheInstructions_NameNoToolTheServerDoesNotList()
    {
        HashSet<string> listed = [.. ReportAgentTools.All.Select(static tool => tool.Name)];
        string[] resources =
        [
            ReportAgentConversationConsumer.SYSTEM_PROMPT_RESOURCE,
            ReportAgentConversationConsumer.PROPOSALS_RESOURCE,
            ReportAgentConversationConsumer.EXPLAIN_ONLY_RESOURCE,
            ReportFigureGate.MESSAGE_RESOURCE,
        ];

        foreach (string resource in resources)
        {
            foreach (Match named in ToolNameRegex().Matches(ReportAgentConversationConsumer.ReadResource(resource)))
            {
                Assert.True(listed.Contains(named.Groups[1].Value), $"{resource} names `{named.Groups[1].Value}`, which the MCP server does not list.");
            }
        }

        Assert.Contains(ReportAgentTools.PROPOSE_PARAGRAPH_EDIT, ReportAgentConversationConsumer.ReadResource(ReportAgentConversationConsumer.PROPOSALS_RESOURCE), StringComparison.Ordinal);
    }

    [Fact]
    public void ATurnIsToldToPropose_OnlyWhenItIsOfferedTheTool()
    {
        string proposing = ReportAgentConversationConsumer.SystemPromptFor([ReportAgentTools.PROPOSE_PARAGRAPH_EDIT]);
        string explaining = ReportAgentConversationConsumer.SystemPromptFor([]);

        Assert.Contains(ReportAgentTools.PROPOSE_PARAGRAPH_EDIT, proposing, StringComparison.Ordinal);
        Assert.Contains("changes.md", proposing, StringComparison.Ordinal);
        Assert.Contains("From you", proposing, StringComparison.Ordinal);
        Assert.Contains("USD", proposing, StringComparison.Ordinal);
        Assert.DoesNotContain(ReportAgentTools.PROPOSE_PARAGRAPH_EDIT, explaining, StringComparison.Ordinal);
        Assert.Contains("You cannot change the report", explaining, StringComparison.Ordinal);
        Assert.Empty(ReportAgentTools.Offered(null));
        Assert.Equal([ReportAgentTools.PROPOSE_PARAGRAPH_EDIT], ReportAgentTools.Offered("http://api:80/mcp/report-agent"));
    }

    private static string Snapshot(ReportAgentTool tool)
    {
        string text = string.Join(
            '\n',
            tool.Name,
            tool.Title,
            tool.Description,
            tool.InputSchema.ToJsonString(),
            tool.Annotations.ToString()).ReplaceLineEndings("\n");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>Every object refuses extra properties, every string has a length cap, every array an item cap.</summary>
    private static void AssertClosedAndBounded(JsonNode node, string path)
    {
        if (node is not JsonObject schema)
        {
            return;
        }

        switch (schema["type"]?.GetValue<string>())
        {
            case "object":
                Assert.False(schema["additionalProperties"]!.GetValue<bool>(), $"{path} allows extra properties");
                foreach ((string name, JsonNode? property) in schema["properties"]!.AsObject())
                {
                    AssertClosedAndBounded(property!, $"{path}.{name}");
                }

                break;
            case "string":
                Assert.True(schema["maxLength"] is not null || schema["enum"] is not null, $"{path} has no length cap");
                break;
            case "array":
                Assert.NotNull(schema["maxItems"]);
                AssertClosedAndBounded(schema["items"]!, $"{path}[]");
                break;
            default:
                break;
        }
    }

    /// <summary>
    /// A word of lower-case letters joined by underscores, the shape of a tool's name, in backticks or
    /// not. A word that opens a tag, such as the platform's block after a message, is not a tool.
    /// </summary>
    [GeneratedRegex(@"(?<![A-Za-z0-9_.<-])([a-z]+(?:_[a-z]+)+)(?![A-Za-z0-9_])")]
    private static partial Regex ToolNameRegex();
}
