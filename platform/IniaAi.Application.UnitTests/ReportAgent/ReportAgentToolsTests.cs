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
    private const string PROPOSE_PARAGRAPH_EDIT_SHA256 = "a0b46485ff47499c4193c0b133d3fd31f8b1856359aefdf6dcaae58abbbecc33";

    /// <summary>The hash of <c>propose_workbook_edit</c>'s definition, as for <see cref="PROPOSE_PARAGRAPH_EDIT_SHA256"/>.</summary>
    private const string PROPOSE_WORKBOOK_EDIT_SHA256 = "2b93f0b499bd5b98b198e5ca5cef422ff04152604e2fe17d29bce4ade7a87a88";

    /// <summary>The hash of <c>fx_rate</c>'s definition, as for <see cref="PROPOSE_PARAGRAPH_EDIT_SHA256"/>.</summary>
    private const string FX_RATE_SHA256 = "904b64b6e90e27be96b622f25348605de36633f9afd3d5c7dd03ba0480549643";

    /// <summary>The hash of <c>market_data</c>'s definition, as for <see cref="PROPOSE_PARAGRAPH_EDIT_SHA256"/>.</summary>
    private const string MARKET_DATA_SHA256 = "76b804eecbe4bddd2af4c9e504eb09c4a21070538cd50e2f8c2a4f5cea3fb948";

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
    public void ProposeWorkbookEdit_MatchesItsSnapshot_AndItsLimits()
    {
        Assert.Equal(PROPOSE_WORKBOOK_EDIT_SHA256, Snapshot(ReportAgentTools.ProposeWorkbookEdit));
        Assert.Equal(
            (64, 255, 300, 200, 40, 20L * 1024 * 1024),
            (ReportAgentTools.WORKBOOK_ID_MAX_LENGTH, ReportAgentTools.OUT_PATH_MAX_LENGTH, ReportAgentTools.CELL_MAX_LENGTH,
                ReportAgentTools.MAX_CELLS, ReportAgentTools.MAX_QUOTING_PARAGRAPHS, ReportAgentTools.WORKBOOK_MAX_BYTES));

        JsonObject properties = ReportAgentTools.ProposeWorkbookEdit.InputSchema["properties"]!.AsObject();
        Assert.Equal(
            ["workbookId", "baseSha256", "outPath", "cells", "explanation"],
            ReportAgentTools.ProposeWorkbookEdit.InputSchema["required"]!.AsArray().Select(static name => name!.GetValue<string>()));
        Assert.DoesNotContain(properties, static property => property.Key.Contains("file", StringComparison.OrdinalIgnoreCase) || property.Key.Contains("content", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void FxRate_MatchesItsSnapshot_AndTakesOnlyCodesAndADate()
    {
        Assert.Equal(FX_RATE_SHA256, Snapshot(ReportAgentTools.FxRate));
        Assert.Equal(
            ["from", "to", "date"],
            ReportAgentTools.FxRate.InputSchema["required"]!.AsArray().Select(static name => name!.GetValue<string>()));
        JsonObject properties = ReportAgentTools.FxRate.InputSchema["properties"]!.AsObject();
        Assert.Equal(["from", "to", "date"], properties.Select(static property => property.Key));
        Assert.Equal("^[A-Z]{3}$", properties["from"]!["pattern"]!.GetValue<string>());
        Assert.Equal("^[0-9]{4}-[0-9]{2}-[0-9]{2}$", properties["date"]!["pattern"]!.GetValue<string>());
    }

    [Fact]
    public void MarketData_MatchesItsSnapshot_AndTakesATickerAndAFixedKind()
    {
        Assert.Equal(MARKET_DATA_SHA256, Snapshot(ReportAgentTools.MarketData));
        JsonObject properties = ReportAgentTools.MarketData.InputSchema["properties"]!.AsObject();
        Assert.Equal(["ticker", "kind", "period", "periods"], properties.Select(static property => property.Key));
        Assert.Equal(
            ["profile", "price_change", "income_statement", "balance_sheet", "cash_flow"],
            properties["kind"]!["enum"]!.AsArray().Select(static kind => kind!.GetValue<string>()));
        Assert.Equal(ReportAgentTools.MarketDataKinds.Keys.Order(), properties["kind"]!["enum"]!.AsArray().Select(static kind => kind!.GetValue<string>()).Order());
        Assert.Equal((12, 5), (properties["ticker"]!["maxLength"]!.GetValue<int>(), properties["periods"]!["maximum"]!.GetValue<int>()));
        Assert.DoesNotContain(properties, static property => property.Key.Contains("query", StringComparison.OrdinalIgnoreCase) || property.Key.Contains("search", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("AAPL", true)]
    [InlineData("VOD.L", true)]
    [InlineData("BRK-B", true)]
    [InlineData("0700.HK", true)]
    [InlineData("NOT A TICKER", false)]
    [InlineData("aapl", false)]
    [InlineData("-AAPL", false)]
    [InlineData("ABCDEFGHIJKLM", false)]
    [InlineData("AAPL?apikey=x", false)]
    public void ATicker_IsCapitalsDigitsDotsAndHyphens(string value, bool isTicker)
    {
        Assert.Equal(isTicker, ReportAgentTools.IsTicker(value));
    }

    [Theory]
    [InlineData("out/spread.xlsx", "spread.xlsx")]
    [InlineData("out/work/spread.xlsm", "work/spread.xlsm")]
    [InlineData("spread.xlsx", null)]
    [InlineData("out/", null)]
    [InlineData("out/../spread.xlsx", null)]
    [InlineData("out/./spread.xlsx", null)]
    [InlineData("out//spread.xlsx", null)]
    [InlineData("out\\spread.xlsx", null)]
    [InlineData("out/work\\spread.xlsx", null)]
    public void AnOutPath_NamesAFileUnderOut_OrNothing(string value, string? path)
    {
        Assert.Equal(path, ReportAgentTools.OutPathOf(value));
    }

    [Theory]
    [InlineData("Inputs!B7", true)]
    [InlineData("'Balance sheet'!$C$12", true)]
    [InlineData("B7", false)]
    [InlineData("Inputs!B", false)]
    [InlineData("Inputs!B2:B4", false)]
    public void ACell_NamesItsSheet(string value, bool isCell)
    {
        Assert.Equal(isCell, ReportAgentTools.IsCell(value));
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
            Assert.False(tool.Annotations.Destructive);
            Assert.True(tool.Annotations.Idempotent);
        }

        Assert.Equal(
            [(false, false), (false, false), (true, true), (true, true)],
            ReportAgentTools.All.Select(static tool => (tool.Annotations.ReadOnly, tool.Annotations.OpenWorld)));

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
            ReportAgentConversationConsumer.WORKBOOKS_RESOURCE,
            ReportAgentConversationConsumer.LOOKUPS_RESOURCE,
            ReportFigureGate.MESSAGE_RESOURCE,
            ReportWorkbookGate.MESSAGE_RESOURCE,
        ];

        foreach (string resource in resources)
        {
            foreach (Match named in ToolNameRegex().Matches(ReportAgentConversationConsumer.ReadResource(resource)))
            {
                Assert.True(listed.Contains(named.Groups[1].Value), $"{resource} names `{named.Groups[1].Value}`, which the MCP server does not list.");
            }
        }

        Assert.Contains(ReportAgentTools.PROPOSE_PARAGRAPH_EDIT, ReportAgentConversationConsumer.ReadResource(ReportAgentConversationConsumer.PROPOSALS_RESOURCE), StringComparison.Ordinal);
        Assert.Contains(ReportAgentTools.PROPOSE_WORKBOOK_EDIT, ReportAgentConversationConsumer.ReadResource(ReportAgentConversationConsumer.WORKBOOKS_RESOURCE), StringComparison.Ordinal);
        string lookups = ReportAgentConversationConsumer.ReadResource(ReportAgentConversationConsumer.LOOKUPS_RESOURCE);
        Assert.Contains(ReportAgentTools.FX_RATE, lookups, StringComparison.Ordinal);
        Assert.Contains(ReportAgentTools.MARKET_DATA, lookups, StringComparison.Ordinal);
    }

    [Fact]
    public void ATurnOfferedTheLookups_IsToldThatALookedUpFactKeepsItsSource_AndAnExplainOnlyTurnIsNot()
    {
        string offered = ReportAgentConversationConsumer.SystemPromptFor(ReportAgentTools.Offered("http://api:80/mcp/report-agent"));
        string explaining = ReportAgentConversationConsumer.SystemPromptFor([]);

        Assert.Contains("A fact from a lookup keeps its source", offered, StringComparison.Ordinal);
        Assert.Contains("(exchange rate service, GBP to USD on 2024-12-31)", offered, StringComparison.Ordinal);
        Assert.Contains("There is no search", offered, StringComparison.Ordinal);
        Assert.DoesNotContain(ReportAgentTools.FX_RATE, explaining, StringComparison.Ordinal);
        Assert.DoesNotContain(ReportAgentTools.MARKET_DATA, explaining, StringComparison.Ordinal);
    }

    [Fact]
    public void ATurnOfferedTheWorkbookTool_IsToldToEditOnlyWithXlsxEdit_AndToProposeTheWriteBackCopy()
    {
        string proposing = ReportAgentConversationConsumer.SystemPromptFor(ReportAgentTools.Offered("http://api:80/mcp/report-agent"));
        string paragraphsOnly = ReportAgentConversationConsumer.SystemPromptFor([ReportAgentTools.PROPOSE_PARAGRAPH_EDIT]);

        Assert.Contains(ReportAgentTools.PROPOSE_WORKBOOK_EDIT, proposing, StringComparison.Ordinal);
        Assert.Contains("only with xlsx-edit", proposing, StringComparison.Ordinal);
        Assert.Contains("Never save a workbook with openpyxl or soffice", proposing, StringComparison.Ordinal);
        Assert.Contains("Always propose the --write-back copy", proposing, StringComparison.Ordinal);
        Assert.Contains("docs/manifest.json", proposing, StringComparison.Ordinal);
        Assert.Contains("staged page text", proposing, StringComparison.Ordinal);
        Assert.DoesNotContain(ReportAgentTools.PROPOSE_WORKBOOK_EDIT, paragraphsOnly, StringComparison.Ordinal);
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
        Assert.Equal(
            [ReportAgentTools.PROPOSE_PARAGRAPH_EDIT, ReportAgentTools.PROPOSE_WORKBOOK_EDIT, ReportAgentTools.FX_RATE, ReportAgentTools.MARKET_DATA],
            ReportAgentTools.Offered("http://api:80/mcp/report-agent"));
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
