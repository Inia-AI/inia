namespace IniaAi.FileFormats.Excel.CellCheck;

/// <summary>
/// Collects the findings of one check, refusals and warnings apart. A workbook rewritten by another program differs
/// in every cell, so each list keeps its first findings and counts the rest in one closing finding.
/// </summary>
internal sealed class CellCheckFindings
{
    public const string WHOLE_FILE = "";
    public const string AGAIN = "Edit the original workbook again with xlsx-edit.";

    private const int MAX_FINDINGS = 50;

    // A warning goes back to Inia and never stops the workbook. Remove a kind from this set to make it a refusal.
    private static readonly HashSet<CellCheckFindingKind> _warningKinds = [CellCheckFindingKind.MissingFunctionPrefix, CellCheckFindingKind.ValueOutsideList];

    private readonly List<CellCheckFinding> _refusals = [];
    private readonly List<CellCheckFinding> _warnings = [];
    private int _droppedRefusals;
    private int _droppedWarnings;

    /// <summary>True once the refusals fill the list, after which a comparison may stop early.</summary>
    public bool RefusalsFull => _refusals.Count >= MAX_FINDINGS;

    public IReadOnlyList<CellCheckFinding> Refusals => _droppedRefusals == 0
        ? _refusals
        : [.. _refusals, new CellCheckFinding(CellCheckFindingKind.TooManyFindings, WHOLE_FILE, null,
            $"At least {_droppedRefusals} more changes are left out of this list. {AGAIN} Change only the listed cells.")];

    public IReadOnlyList<CellCheckFinding> Warnings => _droppedWarnings == 0
        ? _warnings
        : [.. _warnings, new CellCheckFinding(CellCheckFindingKind.TooManyWarnings, WHOLE_FILE, null,
            $"{_droppedWarnings} more warnings are left out of this list.")];

    public void Add(CellCheckFindingKind kind, string part, string? cell, string message)
    {
        bool warning = _warningKinds.Contains(kind);
        List<CellCheckFinding> list = warning ? _warnings : _refusals;
        if (list.Count >= MAX_FINDINGS)
        {
            if (warning)
            {
                _droppedWarnings++;
            }
            else
            {
                _droppedRefusals++;
            }

            return;
        }

        list.Add(new CellCheckFinding(kind, part, cell, message));
    }

    /// <summary>
    /// A file or part that cannot be read. For the original workbook the finding says the fault is not Inia's, since
    /// editing again cannot mend the original.
    /// </summary>
    public void Unreadable(bool original, string part, string reason)
    {
        if (original)
        {
            Add(CellCheckFindingKind.OriginalUnreadable, part, null,
                $"The original workbook {reason}, so the check cannot compare Inia's workbook with it. Editing again does not help; a person needs to look at the original workbook.");
        }
        else
        {
            Add(CellCheckFindingKind.UnreadablePackage, part, null, $"Inia's workbook {reason}. {AGAIN}");
        }
    }
}
