using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// The tools the platform's MCP server lists for a report turn, each with the description, input
/// schema and annotations it is listed with. A snapshot test pins every definition by its hash, so
/// a change to what Inia is told about a tool is a reviewed change.
/// </summary>
public static partial class ReportAgentTools
{
    public const string PROPOSE_PARAGRAPH_EDIT = "propose_paragraph_edit";

    /// <summary>
    /// Tools the server does not list yet, named so their limits and audit fields are in place
    /// (<see cref="ReportAgentToolLimits"/>). A call to one is a call to an unknown tool.
    /// </summary>
    public const string PROPOSE_WORKBOOK_EDIT = "propose_workbook_edit";

    public const string FX_RATE = "fx_rate";
    public const string MARKET_DATA = "market_data";

    public const int PARAGRAPH_ID_MAX_LENGTH = 64;
    public const int NEW_TEXT_MAX_LENGTH = 50_000;
    public const int EXPLANATION_MAX_LENGTH = 500;
    public const int MAX_SOURCES = 20;
    public const int FIGURE_MAX_LENGTH = 100;
    public const int DOCUMENT_MAX_LENGTH = 300;
    public const int MAX_PAGE = 100_000;

    /// <summary>A source's <c>from</c> when the figure is on a page of one of the run's documents.</summary>
    public const string FROM_DOCUMENT = "document";

    /// <summary>A source's <c>from</c> when the analyst gave the figure in the conversation.</summary>
    public const string FROM_ANALYST = "analyst";

    private const string PROPOSE_PARAGRAPH_EDIT_DESCRIPTION = """
        Proposes new text for one paragraph of the report. Nothing changes until the analyst accepts: every call in this request joins one set, which the analyst accepts or discards whole.

        - paragraphId: the paragraph's id in report.json. Only a paragraph of kind Paragraph can be changed.
        - baseSha256: the paragraph's sha256 in report.json, the text your change starts from.
        - newText: the whole new text of the paragraph. Use only <p>, <strong>, <em>, <ul>, <ol>, <li>, <br>, <span>, the table tags and the paragraph's own <fact id="..."> markers. Keep every dir="rtl", dir="ltr", dir="auto" and lang attribute the paragraph has, so right-to-left text keeps its direction. No links, web addresses, images, styles or other attributes.
        - explanation: one or two sentences for the analyst on what you changed and why.
        - sources: for each figure the change adds, where it comes from: a page of a run document, or the analyst's own figure from this conversation.

        A later call for the same paragraph replaces your earlier proposal for it. The same call twice records it once.

        On success the result starts with OK. Otherwise it is one line, CODE: problem. Next step. Fix what it names and call again.
        """;

    public static ReportAgentTool ProposeParagraphEdit { get; } = new(
        PROPOSE_PARAGRAPH_EDIT,
        "Propose a paragraph change",
        PROPOSE_PARAGRAPH_EDIT_DESCRIPTION,
        ProposeParagraphEditSchema(),
        new ReportAgentToolAnnotations(ReadOnly: false, Destructive: false, Idempotent: true, OpenWorld: false));

    private const string TYPE = "type";
    private const string STRING = "string";
    private const string DESCRIPTION = "description";
    private const string MIN_LENGTH = "minLength";
    private const string MAX_LENGTH = "maxLength";
    private const string PATTERN = "pattern";
    private const string OBJECT = "object";
    private const string ADDITIONAL_PROPERTIES = "additionalProperties";
    private const string REQUIRED = "required";
    private const string PROPERTIES = "properties";
    private const string SOURCES = "sources";

    /// <summary>The paragraph id's pattern, which <see cref="IsParagraphId"/> checks.</summary>
    public const string PARAGRAPH_ID_PATTERN = "^[A-Za-z0-9_-]+$";

    /// <summary>The base's pattern, which <see cref="IsSha256"/> checks.</summary>
    public const string SHA256_PATTERN = "^[0-9a-f]{64}$";

    private const int SHA256_LENGTH = 64;

    /// <summary>Every tool a report turn may be offered.</summary>
    public static IReadOnlyList<ReportAgentTool> All { get; } = [ProposeParagraphEdit];

    /// <summary>
    /// The tools a report turn is offered: <see cref="PROPOSE_PARAGRAPH_EDIT"/> when the deployment
    /// names the platform's MCP server (<paramref name="mcpServerUrl"/>), none otherwise. A turn
    /// offered none explains and suggests, and is not told it can propose.
    /// </summary>
    public static IReadOnlyList<string> Offered(string? mcpServerUrl)
    {
        return mcpServerUrl is null ? [] : [PROPOSE_PARAGRAPH_EDIT];
    }

    /// <summary>The input schema of <c>propose_paragraph_edit</c>, closed, with the limits above.</summary>
    private static JsonObject ProposeParagraphEditSchema()
    {
        return new JsonObject
        {
            [TYPE] = OBJECT,
            [ADDITIONAL_PROPERTIES] = false,
            [REQUIRED] = new JsonArray("paragraphId", "baseSha256", "newText", "explanation"),
            [PROPERTIES] = new JsonObject
            {
                ["paragraphId"] = Text(1, PARAGRAPH_ID_MAX_LENGTH, "The paragraph's id in report.json.", PARAGRAPH_ID_PATTERN),
                ["baseSha256"] = Text(SHA256_LENGTH, SHA256_LENGTH, "The paragraph's sha256 in report.json.", SHA256_PATTERN),
                ["newText"] = Text(1, NEW_TEXT_MAX_LENGTH, "The whole new text of the paragraph."),
                ["explanation"] = Text(1, EXPLANATION_MAX_LENGTH, "What you changed and why, for the analyst."),
                [SOURCES] = new JsonObject
                {
                    [TYPE] = "array",
                    ["maxItems"] = MAX_SOURCES,
                    [DESCRIPTION] = "Where each figure the change adds comes from.",
                    ["items"] = new JsonObject
                    {
                        [TYPE] = OBJECT,
                        [ADDITIONAL_PROPERTIES] = false,
                        [REQUIRED] = new JsonArray("figure", "from"),
                        [PROPERTIES] = new JsonObject
                        {
                            ["figure"] = Text(1, FIGURE_MAX_LENGTH, "The figure exactly as newText writes it."),
                            ["from"] = new JsonObject
                            {
                                [TYPE] = STRING,
                                ["enum"] = new JsonArray(FROM_DOCUMENT, FROM_ANALYST),
                                [DESCRIPTION] = "document: a page of a run document. analyst: the analyst gave it in this conversation.",
                            },
                            ["document"] = Text(1, DOCUMENT_MAX_LENGTH, "With from document: the document's name as the documents list gives it."),
                            ["page"] = new JsonObject
                            {
                                [TYPE] = "integer",
                                ["minimum"] = 1,
                                ["maximum"] = MAX_PAGE,
                                [DESCRIPTION] = "With from document: the page of the file.",
                            },
                        },
                    },
                },
            },
        };
    }

    /// <summary>True when <paramref name="value"/> is a paragraph id as the input schema bounds it.</summary>
    public static bool IsParagraphId(string? value)
    {
        return value is { Length: > 0 and <= PARAGRAPH_ID_MAX_LENGTH } && ParagraphIdRegex().IsMatch(value);
    }

    /// <summary>True when <paramref name="value"/> is 64 lowercase hex characters.</summary>
    public static bool IsSha256(string? value)
    {
        return value is not null && Sha256Regex().IsMatch(value);
    }

    private static JsonObject Text(int minLength, int maxLength, string description, string? pattern = null)
    {
        var text = new JsonObject { [TYPE] = STRING, [MIN_LENGTH] = minLength, [MAX_LENGTH] = maxLength };
        if (pattern is not null)
        {
            text[PATTERN] = pattern;
        }

        text[DESCRIPTION] = description;
        return text;
    }

    [GeneratedRegex(PARAGRAPH_ID_PATTERN)]
    private static partial Regex ParagraphIdRegex();

    [GeneratedRegex(SHA256_PATTERN)]
    private static partial Regex Sha256Regex();
}

/// <summary>One tool as the MCP server lists it.</summary>
public sealed record ReportAgentTool(string Name, string Title, string Description, JsonObject InputSchema, ReportAgentToolAnnotations Annotations);

/// <summary>The MCP annotations of a tool: what a client may assume about a call.</summary>
public sealed record ReportAgentToolAnnotations(bool ReadOnly, bool Destructive, bool Idempotent, bool OpenWorld);
