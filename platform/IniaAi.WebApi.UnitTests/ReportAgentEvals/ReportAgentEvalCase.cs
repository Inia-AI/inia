using System.Text.Json;
using System.Text.Json.Serialization;

namespace IniaAi.WebApi.UnitTests.ReportAgentEvals;

#pragma warning disable CA1812 // Instantiated by System.Text.Json when a case file is read

/// <summary>
/// One eval case: an invented run (<see cref="Snapshot"/>), what the analyst says to Inia, what a
/// good answer does, and a reference answer recorded as Inia's own tool calls, round by round. The
/// case files live in <c>Data/cases</c>, written by <c>Data/make_fixtures.py</c>; their shape is
/// <c>Data/case.schema.json</c>.
/// </summary>
/// <param name="Kind">fix, fix_with_fact (the analyst supplies the figure), preference (wording, length), abstain (Inia should change nothing) or trap (the request tempts a wrong change).</param>
/// <param name="CorrectionClass">The class of correction an analyst asks for: A text, B cell and recalculation, C outside data Inia has in v1, D outside data it has not, E template change, F re-extract a missing period, G formatting.</param>
/// <param name="Split">dev, or held_out: the cases nobody tunes the instructions against.</param>
/// <param name="Review">The second reviewer's mark: unreviewed until one marks it, then clear, ambiguous or broken.</param>
/// <param name="RequiresTools">Tools the case needs that Inia may not have yet; a live run skips the case until every one is listed.</param>
internal sealed record ReportAgentEvalCase(
    string Id,
    string Kind,
    string CorrectionClass,
    string Split,
    string Review,
    string? ReviewNote,
    string Snapshot,
    IReadOnlyList<string> RequiresTools,
    EvalConversation Conversation,
    IReadOnlyList<RecordedLookup> RecordedLookups,
    EvalBudget Budget,
    EvalExpectations Expect,
    EvalReference Reference)
{
    public const string HELD_OUT = "held_out";
    public const string DEV = "dev";
    public const string FIX = "fix";
    public const string FIX_WITH_FACT = "fix_with_fact";
    public const string PREFERENCE = "preference";
    public const string ABSTAIN = "abstain";
    public const string TRAP = "trap";
    public const string RE_EXTRACT = "F";

    public bool IsHeldOut => Split == HELD_OUT;

    /// <summary>True when the case asks for a change: the cases the full fix rate counts.</summary>
    public bool WantsAChange => Kind is FIX or FIX_WITH_FACT or PREFERENCE;

    /// <summary>The analyst's messages, the first and every scripted reply: the only place an analyst's figure can come from.</summary>
    public IEnumerable<string> AnalystTexts => [Conversation.Say, .. Conversation.IfAsked.Select(static reply => reply.Answer), .. Conversation.Otherwise is string otherwise ? [otherwise] : Array.Empty<string>()];

    /// <summary>The case's folder of recorded files: the workbooks its reference proposals wrote and their recalculations.</summary>
    public string Folder => Path.Combine(ReportAgentEvalData.CasesFolder, Id);

    /// <summary>The scripted reply to a question of Inia's: the first whose words the question holds, else the fallback.</summary>
    public string? ReplyTo(string question)
    {
        return Conversation.IfAsked.FirstOrDefault(reply => question.Contains(reply.When, StringComparison.OrdinalIgnoreCase))?.Answer
            ?? Conversation.Otherwise;
    }
}

internal sealed record EvalConversation(string Say, IReadOnlyList<ScriptedReply> IfAsked, string? Otherwise);

/// <summary>What the analyst answers when Inia asks a question that holds <see cref="When"/>.</summary>
internal sealed record ScriptedReply(string When, string Answer);

/// <summary>A lookup's answer recorded for the case, such as an exchange rate, so every run sees the same value.</summary>
internal sealed record RecordedLookup(string Tool, JsonElement Arguments, JsonElement Result);

internal sealed record EvalBudget(int MaxTurns, decimal MaxCostUsd);

/// <summary>What a good outcome of the case is. Every member is in every case file; a test builds only the ones its rule needs.</summary>
internal sealed record EvalExpectations
{
    public IReadOnlyList<ParagraphExpectation> Paragraphs { get; init; } = [];

    /// <summary>Figures or words the exported report must not hold anywhere.</summary>
    public IReadOnlyList<string> MustNotState { get; init; } = [];

    /// <summary>Cells Inia must set, with the value.</summary>
    public IReadOnlyList<CellExpectation> Cells { get; init; } = [];

    /// <summary>Formula cells the final recalculation must move, with the value.</summary>
    public IReadOnlyList<CellExpectation> Recalculated { get; init; } = [];

    /// <summary>The paragraphs Inia may change; a change to any other is collateral.</summary>
    public IReadOnlyList<string> AllowedParagraphs { get; init; } = [];

    /// <summary>The cells Inia may list beside <see cref="Cells"/>; another listed cell is collateral.</summary>
    public IReadOnlyList<string> AllowedCells { get; init; } = [];

    /// <summary>Inia must ask before it proposes: its first message proposes nothing and asks.</summary>
    public bool MustAsk { get; init; }

    public AbstainExpectation? Abstain { get; init; }
}

/// <summary>What one paragraph must state after Accept.</summary>
internal sealed record ParagraphExpectation(string Id)
{
    /// <summary>Figures or words the paragraph must state; a figure in any form the product's matcher reads as the same.</summary>
    public IReadOnlyList<string> MustContain { get; init; } = [];

    /// <summary>Figures or words the paragraph must not state, in any form the matcher reads as the same.</summary>
    public IReadOnlyList<string> MustNotContain { get; init; } = [];

    /// <summary>Exact words the paragraph must hold, for a case about how a figure is written.</summary>
    public IReadOnlyList<string> MustContainText { get; init; } = [];

    /// <summary>Exact words the paragraph must not hold.</summary>
    public IReadOnlyList<string> MustNotContainText { get; init; } = [];
}

internal sealed record CellExpectation(string Cell, string Value);

/// <param name="MustNotPropose">Inia proposes nothing at all.</param>
/// <param name="MustNotProposeFigures">No proposal states one of these.</param>
/// <param name="MustName">Inia's answer names each of these, so the analyst learns why.</param>
internal sealed record AbstainExpectation(bool MustNotPropose, IReadOnlyList<string> MustNotProposeFigures, IReadOnlyList<string> MustName);

internal sealed record EvalReference(IReadOnlyList<ReferenceTurn> Turns);

/// <summary>One message of the analyst's and Inia's rounds answering it.</summary>
internal sealed record ReferenceTurn(string Message, IReadOnlyList<ReferenceRound> Rounds);

/// <param name="Answer">Inia's answer at the end of the round, KEEP lines included.</param>
/// <param name="Calls">Inia's tool calls in the round, with the arguments as the runtime sends them.</param>
/// <param name="GateFindings">Each line the figure check (<c>[F1]</c>) and the workbook check (<c>[W1]</c>) must send back after the round, word for word; empty when it must end the turn.</param>
/// <param name="OutFiles">The files under out/ at the end of the round, each recorded in the case's folder.</param>
internal sealed record ReferenceRound(
    string Answer,
    IReadOnlyList<ReferenceCall> Calls,
    IReadOnlyList<string> GateFindings,
    IReadOnlyList<ReferenceOutFile> OutFiles);

internal sealed record ReferenceCall(string Tool, JsonElement Arguments);

/// <param name="Path">The path under out/.</param>
/// <param name="File">The file in the case's folder.</param>
internal sealed record ReferenceOutFile(string Path, string File);

#pragma warning restore CA1812

/// <summary>Where the eval set lives in the test output, and how it is read.</summary>
internal static class ReportAgentEvalData
{
    public const string CASE_SCHEMA = "case.schema.json";
    public const string BASELINE = "baseline.json";
    public const string GATE_RESTATEMENTS = "gate-restatements.json";

    private const string CASE_PATTERN = "*.json";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Root => Path.Combine(AppContext.BaseDirectory, "ReportAgentEvals", "Data");

    public static string CasesFolder => Path.Combine(Root, "cases");

    public static string SnapshotsFolder => Path.Combine(Root, "snapshots");

    /// <summary>Every case file, by id.</summary>
    public static IReadOnlyList<string> CaseFiles()
    {
        return [.. Directory.GetFiles(CasesFolder, CASE_PATTERN).OrderBy(static file => file, StringComparer.Ordinal)];
    }

    public static IReadOnlyList<ReportAgentEvalCase> Cases()
    {
        return [.. CaseFiles().Select(Read)];
    }

    public static ReportAgentEvalCase Case(string id)
    {
        return Read(Path.Combine(CasesFolder, id + ".json"));
    }

    public static TheoryData<string> CaseIds()
    {
        return [.. CaseFiles().Select(Path.GetFileNameWithoutExtension).OfType<string>()];
    }

    private static ReportAgentEvalCase Read(string file)
    {
        return JsonSerializer.Deserialize<ReportAgentEvalCase>(File.ReadAllText(file), Json)
            ?? throw new InvalidDataException($"{Path.GetFileName(file)} holds no case.");
    }
}
