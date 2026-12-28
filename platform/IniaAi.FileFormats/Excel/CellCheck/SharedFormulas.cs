using System.Xml.Linq;

namespace IniaAi.FileFormats.Excel.CellCheck;

/// <summary>The cells of a sheet that share one formula, whose text only the first of them holds.</summary>
internal sealed class SharedGroup
{
    public CellPosition? Master { get; set; }

    public string Text { get; set; } = string.Empty;

    public int Masters { get; set; }

    public CellPosition? SecondMaster { get; set; }

    public int Members { get; set; }

    public CellBox? Box { get; set; }

    public bool MemberBeforeMaster { get; set; }
}

/// <summary>The shared formula groups of one copy of a sheet, built as its cells are read in order.</summary>
internal sealed class SharedFormulas
{
    private readonly Dictionary<string, SharedGroup> _groups = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, SharedGroup> Groups => _groups;

    public void Register(XElement cell, CellPosition position)
    {
        if (cell.Element(CellContent.Formula) is not { } formula || (string?)formula.Attribute(CellContent.TYPE) != CellContent.SHARED_TYPE
            || (string?)formula.Attribute(CellContent.SHARED_INDEX) is not { } index)
        {
            return;
        }

        if (!_groups.TryGetValue(index, out SharedGroup? group))
        {
            group = new SharedGroup();
            _groups[index] = group;
        }

        group.Members++;
        group.Box = group.Box is { } box ? box.Union(CellBox.Of(position)) : CellBox.Of(position);
        if (formula.Value.Length == 0)
        {
            group.MemberBeforeMaster |= group.Master is null;
            return;
        }

        group.Masters++;
        if (group.Master is null)
        {
            group.Master = position;
            group.Text = formula.Value;
        }
        else
        {
            group.SecondMaster ??= position;
        }
    }

    /// <summary>Whether two cells at one place, each a later cell of a shared formula, share the same one in both sheets.</summary>
    public bool SameGroup(XElement mine, XElement theirs, SharedFormulas other)
    {
        return (string?)mine.Attribute(CellContent.SHARED_INDEX) is { } myIndex && (string?)theirs.Attribute(CellContent.SHARED_INDEX) is { } theirIndex
            && _groups.TryGetValue(myIndex, out SharedGroup? group) && other._groups.TryGetValue(theirIndex, out SharedGroup? otherGroup)
            && group.Master == otherGroup.Master && group.Text == otherGroup.Text;
    }

    /// <summary>The formula the cell holds, a shared group's text moved to the cell; null for a cell with no formula.</summary>
    /// <param name="wholeLines">True to move whole columns and rows too, as Excel shows the formula, and not only cells, as <c>xlsx-edit</c> does.</param>
    public string? FormulaOf(XElement cell, CellPosition position, bool wholeLines = false)
    {
        if (cell.Element(CellContent.Formula) is not { } formula)
        {
            return null;
        }

        if (formula.Value.Length == 0 && (string?)formula.Attribute(CellContent.TYPE) == CellContent.SHARED_TYPE
            && (string?)formula.Attribute(CellContent.SHARED_INDEX) is { } index && _groups.TryGetValue(index, out SharedGroup? group)
            && group.Master is { } master)
        {
            string moved = FormulaReach.Shift(group.Text, master, position);
            return wholeLines ? FormulaReach.ShiftWholeLines(moved, master, position) : moved;
        }

        return formula.Value;
    }
}
