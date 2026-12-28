namespace IniaAi.Common.Interfaces.Services.AgentRuntime;

/// <summary>
/// The runtime's final recalculation of a workbook edit, <c>POST /v1/recalc</c>: the original and
/// the edited workbook travel with their digests, the runtime recalculates both in a fresh sandbox
/// with no network and no model, and the lists come back in the reply. Every failure, including a
/// runtime without the route, a timeout and a cancel by the runtime, answers
/// <see cref="WorkbookRecalculation.Unavailable"/>, never an empty list. Only a stop of the caller,
/// through the token, throws. Each list of the reply stops at <see cref="MAX_LISTED"/> entries;
/// the cells named in <c>watch</c> are reported whatever the limit.
/// </summary>
public interface IAgentWorkbookRecalculator
{
    /// <summary>The most entries the runtime lists in each list of its reply.</summary>
    public const int MAX_LISTED = 1000;

    /// <summary>The most cells a call may ask the runtime to report always.</summary>
    public const int MAX_WATCHED = 100;

    /// <param name="watch">Cells the reply must report moved or not, past the list limit, each <c>Sheet name!A1</c>; at most <see cref="MAX_WATCHED"/>.</param>
    Task<WorkbookRecalculation> RecalculateAsync(ReadOnlyMemory<byte> original, ReadOnlyMemory<byte> edited, bool macroEnabled, IReadOnlyList<string> watch, CancellationToken cancellationToken);
}

/// <summary>Why a recalculation is unavailable, in the runtime's words where the runtime gave one.</summary>
public static class WorkbookRecalculationReasons
{
    public const string TIMEOUT = "timeout";
    public const string ENGINE_FAILED = "engine_failed";
    public const string REPORT_UNREADABLE = "report_unreadable";
    public const string NOT_SERVED = "not_served";
    public const string REFUSED = "refused";
    public const string UNREACHABLE = "unreachable";
    public const string INVALID_REPLY = "invalid_reply";
    public const string RUNTIME_OFF = "runtime_off";
}

/// <summary>What the final recalculation found, or why it found nothing.</summary>
public sealed record WorkbookRecalculation
{
    /// <summary>True when the runtime recalculated both workbooks; the lists are empty otherwise.</summary>
    public bool Recalculated { get; init; }

    /// <summary>One of <see cref="WorkbookRecalculationReasons"/>; null when <see cref="Recalculated"/>.</summary>
    public string? UnavailableReason { get; init; }

    /// <summary>Each formula result the edit moved, volatile cells left out, up to the runtime's list limit.</summary>
    public IReadOnlyList<RecalculatedChange> Changes { get; init; } = [];

    /// <summary>How many results moved in all, listed or not.</summary>
    public int ChangedCount { get; init; }

    /// <summary>Each error result the edit introduced.</summary>
    public IReadOnlyList<RecalculatedError> NewErrors { get; init; } = [];

    /// <summary>
    /// Each moved result that <c>TODAY()</c> or <c>NOW()</c> feeds, which <see cref="Changes"/> leaves
    /// out. The runtime fixes the clock for both workbooks, so the edit moved it, not the date. Empty
    /// from a runtime that does not report them.
    /// </summary>
    public IReadOnlyList<RecalculatedChange> VolatileChanges { get; init; } = [];

    /// <summary>How many such results moved in all, listed or not.</summary>
    public int VolatileChangedCount { get; init; }

    /// <summary>The stored results that are no error and still could not be confirmed. Empty from a runtime that does not report them.</summary>
    public IReadOnlyList<UnconfirmedCells> Unconfirmed { get; init; } = [];

    /// <summary>How many cells <see cref="Unconfirmed"/> stands for in all, listed or not.</summary>
    public int UnconfirmedCount { get; init; }

    /// <summary>Each cell whose stored result the engine cannot calculate, which keeps what it stores.</summary>
    public IReadOnlyList<UncalculatedCell> Uncalculated { get; init; } = [];

    /// <summary>How many cells the engine could not calculate in all.</summary>
    public int UncalculatedCount { get; init; }

    /// <summary>Each watched cell that holds a formula, moved or not, in the shape of a change.</summary>
    public IReadOnlyList<RecalculatedChange> Watched { get; init; } = [];

    /// <summary>The volatile cells, whose results move on every recalculation, up to the list limit.</summary>
    public IReadOnlyList<string> Volatile { get; init; } = [];

    /// <summary>How many volatile cells there are in all, listed or not.</summary>
    public int VolatileCount { get; init; }

    /// <summary>True when more results moved than the runtime listed.</summary>
    public bool ChangesCut => ChangedCount > Changes.Count || VolatileChangedCount > VolatileChanges.Count;

    public static WorkbookRecalculation Unavailable(string reason)
    {
        return new WorkbookRecalculation { UnavailableReason = reason };
    }
}

/// <summary>A cell's value as the runtime writes it: a number, a text, a true or false, an error such as <c>#REF!</c>, or empty.</summary>
public sealed record RecalculatedValue(double? Number = null, string? Text = null, bool? Boolean = null, string? Error = null)
{
    public static RecalculatedValue Empty { get; } = new();
}

/// <param name="Cell">The cell as the runtime writes it, <c>Sheet name!A1</c>.</param>
/// <param name="Before">The original's result, recalculated.</param>
/// <param name="After">The edited workbook's result, recalculated by the same engine.</param>
/// <param name="Stored">The result the edited workbook itself stores.</param>
/// <param name="Format">The cell's number format code.</param>
public sealed record RecalculatedChange(string Cell, RecalculatedValue Before, RecalculatedValue After, RecalculatedValue Stored, string? Formula, string Format)
{
    /// <summary>True for a watched cell that a volatile function, such as <c>TODAY()</c>, feeds: its before and after come from the same recalculation, but what it stores may be from another day.</summary>
    public bool Volatile { get; init; }

    /// <summary>
    /// What can make the result differ from one calculated at another moment: one of
    /// <see cref="RecalculationClocks"/>. Null when nothing can, and for every cell of a runtime that
    /// does not say.
    /// </summary>
    public string? Clock { get; init; }
}

/// <summary>What the runtime names as able to move a result between two calculations of one workbook.</summary>
public static class RecalculationClocks
{
    /// <summary>Only the day, as with <c>TODAY()</c>.</summary>
    public const string DATE = "date";

    /// <summary>Any moment, as with <c>NOW()</c>.</summary>
    public const string TIME = "time";
}

/// <param name="Value">The error, such as <c>#REF!</c>.</param>
public sealed record RecalculatedError(string Cell, string Value, string Format);

/// <param name="Cells">One cell, <c>Sheet name!A1</c>, or a data table's range, <c>Sheet name!A1:B2</c>.</param>
/// <param name="Count">How many cells that is.</param>
public sealed record UnconfirmedCells(string Cells, int Count);

/// <param name="Value">The result the cell stores and keeps: a number, a text, or a true or false.</param>
/// <param name="Calculated">What the engine made of it, such as <c>#NAME?</c>.</param>
public sealed record UncalculatedCell(string Cell, RecalculatedValue Value, string Calculated, string Format);

/// <summary>The recalculator of a host whose agent runtime is turned off, and the default of a host that registers none: every recalculation is unavailable.</summary>
public sealed class UnavailableWorkbookRecalculator : IAgentWorkbookRecalculator
{
    public Task<WorkbookRecalculation> RecalculateAsync(ReadOnlyMemory<byte> original, ReadOnlyMemory<byte> edited, bool macroEnabled, IReadOnlyList<string> watch, CancellationToken cancellationToken)
    {
        return Task.FromResult(WorkbookRecalculation.Unavailable(WorkbookRecalculationReasons.RUNTIME_OFF));
    }
}
