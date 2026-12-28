using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.FileFormats.Excel.CellCheck;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// The new content of a workbook item of a set, stored as JSON: the workbook Inia proposes, named by
/// the path of its file under out/ (<see cref="OutPath"/>, without the folder), the cells Inia
/// changed and the paragraphs that quote them; and, once a round of the turn has ended, what the
/// platform found when it checked that file (<see cref="Check"/>).
/// </summary>
/// <param name="WorkbookName">The workbook's file name, as the documents list gives it.</param>
public sealed record ReportWorkbookProposal(
    string WorkbookName,
    string OutPath,
    IReadOnlyList<string> Cells,
    IReadOnlyList<string> ParagraphIds)
{
    private const int NAMED_CELLS_LENGTH = 200;
    private const string LIST_SEPARATOR = ", ";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// The cells of <see cref="Cells"/> that an earlier message of the draft changed, which a call
    /// may leave out only by withdrawing them. Empty while one message made the whole change.
    /// </summary>
    public IReadOnlyList<string> EarlierCells { get; init; } = [];

    /// <summary>The check at the end of the latest round that read the file; null until one has.</summary>
    public ReportWorkbookCheck? Check { get; init; }

    /// <summary>
    /// The item as it was when a later call replaced it, with its checked file, kept until a new
    /// file passes its check. It is put back only when the message that replaced it, or a later round
    /// of that message, is stopped, fails or is declined (<see cref="ReportDraftRestore"/>); null when nothing checked was replaced.
    /// </summary>
    public ReportEarlierWorkbook? Earlier { get; init; }

    /// <summary>What the draft withdrew from its change of the workbook; null when it withdrew nothing.</summary>
    public ReportWithdrawnChange? Withdrawn { get; init; }

    /// <summary>The changed cells the platform last read from a file this proposal replaced, so draft.md can give their values while no new file has passed.</summary>
    public IReadOnlyList<ChangedCell> LastRead { get; init; } = [];

    /// <summary>
    /// The cells the change makes: those the check found changed once the file passed, since a
    /// listed cell may hold its original value; the listed cells until then.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<string> ChangedCells => Check is { Passed: true } passed ? [.. passed.Cells.Select(static cell => cell.Cell)] : Cells;

    /// <summary>The changed cells the latest file the platform read holds, then those it last read in an earlier file; none of them is checked unless <see cref="Check"/> passed.</summary>
    public IReadOnlyList<ChangedCell> LastReadCells()
    {
        IReadOnlyList<ChangedCell> latest = Check?.Cells ?? [];
        HashSet<string> read = CellKeys(latest.Select(static cell => cell.Cell));
        return [.. latest, .. LastRead.Where(cell => !read.Contains(CellKey(cell.Cell)))];
    }

    /// <summary>The lines this workbook puts at the top of its set for Accept to confirm: the check's, then the withdrawal's.</summary>
    public IReadOnlyList<string> Headline()
    {
        return [.. Check?.Headline ?? [], .. new[] { Withdrawn?.Headline }.OfType<string>()];
    }

    /// <summary>The pending files the proposal names: its own checked file, and the one it keeps until that file passes.</summary>
    public IEnumerable<string> PendingDocumentIds()
    {
        return new[] { Check?.File?.DocumentId, Earlier?.Proposal.Check?.File?.DocumentId }.OfType<string>().Distinct(StringComparer.Ordinal);
    }

    /// <summary>One key for a cell however it is written, so <c>'Inputs'!$b$7</c> and <c>Inputs!B7</c> are the same cell.</summary>
    public static string CellKey(string cell)
    {
        return WorkbookFacts.RuntimeName(cell) ?? cell;
    }

    /// <summary>The keys of <paramref name="cells"/>, compared as Excel compares sheet names, without case.</summary>
    public static HashSet<string> CellKeys(IEnumerable<string> cells)
    {
        return cells.Select(CellKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The cells as a message to Inia names them: the first, more while they stay short, then a count of the rest.</summary>
    public static string Named(IReadOnlyList<string> cells)
    {
        string named = cells[0];
        int count = 1;
        while (count < cells.Count && named.Length + LIST_SEPARATOR.Length + cells[count].Length <= NAMED_CELLS_LENGTH)
        {
            named += LIST_SEPARATOR + cells[count];
            count++;
        }

        return count == cells.Count ? named : string.Format(CultureInfo.InvariantCulture, "{0} and {1} more", named, cells.Count - count);
    }

    public string ToJson()
    {
        return JsonSerializer.Serialize(this, _json);
    }

    /// <summary>The proposal a workbook item holds; null when its content is not one.</summary>
    public static ReportWorkbookProposal? FromJson(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<ReportWorkbookProposal>(json, _json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>A workbook item as it was before the message <paramref name="ReplacedByTurnId"/> replaced it, with the figure sentence of its set then.</summary>
public sealed record ReportEarlierWorkbook(
    ReportWorkbookProposal Proposal,
    string Explanation,
    string ArgumentsSha256,
    string TurnId,
    string? FigureNotice,
    string ReplacedByTurnId);

/// <summary>What a draft withdrew from its change of a workbook, so a paragraph of the draft that still quotes it is found (<see cref="ReportWithdrawnQuotes"/>).</summary>
/// <param name="Cells">The withdrawn cells.</param>
/// <param name="Values">The new values the change gave before the withdrawal, of its cells and of the results it moved.</param>
/// <param name="Quoting">The paragraphs the change named as quoting it, whose draft text was written before the withdrawal.</param>
/// <param name="TurnId">The message that last withdrew a cell, the only one Inia gets another round in for a paragraph that still quotes the change.</param>
public sealed record ReportWithdrawnChange(
    IReadOnlyList<string> Cells,
    IReadOnlyList<ReportWithdrawnValue> Values,
    IReadOnlyList<ReportQuotingParagraph> Quoting,
    string TurnId)
{
    /// <summary>The line for the analyst while a paragraph of the draft may still quote what was withdrawn; null when none does.</summary>
    public string? Headline { get; init; }
}

/// <param name="IsShown">True when <paramref name="Value"/> is written as the cell shows it, such as 18.4%; false for the number the cell stores.</param>
public sealed record ReportWithdrawnValue(string Cell, string Value, bool IsShown);

/// <param name="TextSha256">The SHA-256 of the paragraph's text in the draft at the withdrawal.</param>
public sealed record ReportQuotingParagraph(string ParagraphId, string TextSha256);

/// <summary>What the platform found when a round ended and it checked the file a workbook item names.</summary>
/// <param name="Round">The round, counting from one, whose end read the file.</param>
/// <param name="Passed">True when the file passed every check, so it is stored as <see cref="File"/>.</param>
/// <param name="Findings">What Inia was told about the file, one line each; empty when nothing was found.</param>
/// <param name="Recalculated">
/// True when the final recalculation recalculated the file, so the moved results are the
/// recalculation's. While it is false, the moved results are the stored results of Inia's file,
/// and nobody may read them as "nothing else moved".
/// </param>
public sealed record ReportWorkbookCheck(int Round, bool Passed, IReadOnlyList<string> Findings, bool Recalculated)
{
    /// <summary>The most moved results an item keeps; the rest are only counted.</summary>
    public const int MAX_MOVED_RESULTS = 200;

    /// <summary>The most shown values an item keeps, all the final recalculation lists, so the figure check reads a result past the first moved ones too.</summary>
    public const int MAX_SHOWN = IAgentWorkbookRecalculator.MAX_LISTED;

    /// <summary>The checked file, stored for the analyst; null unless <see cref="Passed"/>.</summary>
    public ReportPendingWorkbook? File { get; init; }

    /// <summary>Each listed cell with its value and formula before and after.</summary>
    public IReadOnlyList<ChangedCell> Cells { get; init; } = [];

    /// <summary>Each formula cell, not listed, whose stored result changed, up to <see cref="MAX_MOVED_RESULTS"/>.</summary>
    public IReadOnlyList<MovedResult> MovedResults { get; init; } = [];

    /// <summary>How many formula results moved in all, kept and not kept in <see cref="MovedResults"/>.</summary>
    public int MovedResultCount { get; init; }

    /// <summary>Each number the edit changed and each result it moved, up to <see cref="MAX_SHOWN"/>, as the cell shows it before and after: from the recalculation, or from Inia's file for a typed cell and while <see cref="Recalculated"/> is false.</summary>
    public IReadOnlyList<ReportShownValue> Shown { get; init; } = [];

    /// <summary>The cells of <see cref="Shown"/> that show a date: a report repeats its dates everywhere, so none is searched for.</summary>
    public HashSet<string> DateCells()
    {
        return [.. Shown.Where(static value => value.IsDate).Select(static value => value.Cell)];
    }

    /// <summary>Each cell the recalculation cannot calculate, which keeps the result it stores and is marked for the analyst.</summary>
    public IReadOnlyList<ReportKeptCell> KeptCells { get; init; } = [];

    /// <summary>One sentence for the analyst when the file stores figures the recalculation could not confirm; null when there are none.</summary>
    public string? UnconfirmedNotice { get; init; }

    /// <summary>The lines this file puts at the top of the set for Accept to confirm: a moved outcome cell, an outcome cell that could not be confirmed, a moved cell nothing changed feeds, or a recalculation that did not run.</summary>
    public IReadOnlyList<string> Headline { get; init; } = [];

    /// <summary>Why the final recalculation did not run, in the runtime's words; null when it ran or the file failed before it.</summary>
    public string? UnavailableReason { get; init; }

    /// <summary>
    /// The label of the row of each cell the check lists, keyed by cell, as the original workbook gives it, or Inia's file
    /// where the original gives none (<see cref="WorkbookFacts.RowLabels"/>). A cell with no label has no entry.
    /// </summary>
    public IReadOnlyDictionary<string, string> RowLabels { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The heading of the column of each cell the check lists, keyed by cell, as Inia's file gives it (<see cref="WorkbookFacts.ColumnHeadings"/>). A cell with no clear heading has no entry.</summary>
    public IReadOnlyDictionary<string, string> ColumnHeadings { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// Each listed cell and, while the file is not recalculated, each moved result kept, with the values the files store as
    /// the cell shows them. The check for old figures in the report reads <see cref="Shown"/>, which holds figures only; this
    /// one also holds a text, and a cell that was empty before, for the analyst to read.
    /// </summary>
    public IReadOnlyList<ReportShownValue> StoredShown { get; init; } = [];

    /// <summary>What each listed cell shows before and after, keyed by cell: as the recalculation gives it, or as the files store it.</summary>
    public Dictionary<string, ReportShownValue> ShownByCell()
    {
        return Shown.Concat(StoredShown)
            .GroupBy(static value => value.Cell, StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group => group.First(), StringComparer.Ordinal);
    }

    /// <summary>
    /// The moved results an analyst reads first: the outcome cells, then the credit measures the workbook's labels name
    /// (<see cref="WorkbookFacts.CreditMeasureCells"/>). They are read past the limit of <see cref="MovedResults"/>, so some
    /// are in both and some only here.
    /// </summary>
    public IReadOnlyList<ReportKeyResult> KeyResults { get; init; } = [];

    /// <summary>The filled cells that stand before each cell Inia filled, in its row, so a new column is shown beside the ones it follows.</summary>
    public IReadOnlyList<WorkbookShownCell> Beside { get; init; } = [];
}

/// <summary>A moved result an analyst reads first, with the values it stores and shows before and after.</summary>
/// <param name="Outcome">The label the template gave the cell as an outcome; null for a credit measure.</param>
public sealed record ReportKeyResult(string Cell, string? OldValue, string? NewValue, string? OldShown, string? NewShown, string? Outcome);

/// <summary>A cell as it shows its value before and after, such as 18.4% and 19.0%; a value is null when the cell is empty.</summary>
public sealed record ReportShownValue(string Cell, string? OldValue, string? NewValue)
{
    /// <summary>True when the cell shows a date or a time, whose stored number is a count of days and no figure.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsDate { get; init; }
}

/// <summary>
/// An input cell a workbook version changed, as its revision stores it. The shown values, the row label and the column
/// heading are null on a revision stored before the platform kept them.
/// </summary>
public sealed record ReportVersionCell(string Cell, string? OldValue, string? OldFormula, string? NewValue, string? NewFormula)
{
    public string? OldShown { get; init; }

    public string? NewShown { get; init; }

    public string? Row { get; init; }

    public string? Column { get; init; }

    public ReportVersionCell Inverted()
    {
        return this with
        {
            OldValue = NewValue,
            OldFormula = NewFormula,
            OldShown = NewShown,
            NewValue = OldValue,
            NewFormula = OldFormula,
            NewShown = OldShown,
        };
    }
}

/// <summary>A cell the recalculation cannot calculate: the value it stores and keeps, as it shows it, and what the engine made of it.</summary>
public sealed record ReportKeptCell(string Cell, string Value, string Calculated);

/// <summary>A checked workbook stored in the organization's file store, not part of the run until it is accepted.</summary>
/// <param name="DocumentId">The document the organization's file route downloads.</param>
/// <param name="Sha256">The SHA-256, in lowercase hex, of the file Inia made and the platform checked.</param>
/// <param name="Bytes">The size of the stored file, which differs from Inia's only by recalculating on open.</param>
/// <param name="MediaType">The type the bytes show, a workbook or a macro-enabled workbook.</param>
public sealed record ReportPendingWorkbook(string DocumentId, string Sha256, long Bytes, string MediaType);
