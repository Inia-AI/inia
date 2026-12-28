namespace IniaAi.FileFormats.Excel.Preview;

/// <summary>Chooses which rows, or which columns, of a sheet a preview shows.</summary>
internal static class PreviewWindow
{
    /// <summary>
    /// Every visible line and every hidden line that is wanted, when they fit. Otherwise the first lines, which hold the
    /// headings, the lines in <paramref name="wanted"/> in their order, the visible ones before the hidden ones, and then
    /// the lines around those, nearest first, until <paramref name="max"/> are chosen.
    /// </summary>
    /// <param name="last">The last line that holds something.</param>
    /// <param name="first">How many visible lines at the start to keep.</param>
    /// <param name="wanted">The lines to show, each once.</param>
    /// <param name="hidden">The hidden lines, none of them past <paramref name="last"/>.</param>
    public static SortedSet<int> Choose(int last, int max, int first, IReadOnlyList<int> wanted, IReadOnlySet<int> hidden)
    {
        if (last - hidden.Count + wanted.Count(hidden.Contains) <= max)
        {
            return [.. Enumerable.Range(1, last).Where(line => !hidden.Contains(line)), .. wanted];
        }

        SortedSet<int> chosen = [.. Enumerable.Range(1, last).Where(line => !hidden.Contains(line)).Take(first)];
        List<int> centres = [];
        foreach (int line in wanted.OrderBy(hidden.Contains))
        {
            if (chosen.Count >= max)
            {
                break;
            }

            _ = chosen.Add(line);
            centres.Add(line);
        }

        for (int distance = 1; distance < max; distance++)
        {
            foreach (int centre in centres)
            {
                foreach (int line in (int[])[centre + distance, centre - distance])
                {
                    if (chosen.Count >= max)
                    {
                        return chosen;
                    }

                    if (line >= 1 && line <= last && !hidden.Contains(line))
                    {
                        _ = chosen.Add(line);
                    }
                }
            }
        }

        return chosen;
    }

    /// <summary>The runs of lines not chosen, up to <paramref name="last"/>, with the differing cells on them.</summary>
    public static List<PreviewGap> Gaps(SortedSet<int> chosen, int last, IReadOnlyDictionary<int, CellCount> counts, IReadOnlySet<int> hidden)
    {
        List<PreviewGap> gaps = [];
        int previous = 0;
        foreach (int line in chosen.Append(last + 1))
        {
            if (line > previous + 1)
            {
                gaps.Add(Gap(previous + 1, line - 1, counts, hidden));
            }

            previous = line;
        }

        return gaps;
    }

    private static PreviewGap Gap(int first, int last, IReadOnlyDictionary<int, CellCount> counts, IReadOnlySet<int> hidden)
    {
        CellCount total = counts.Where(line => line.Key >= first && line.Key <= last)
            .Aggregate(default(CellCount), static (sum, line) => sum.Plus(line.Value));
        return new PreviewGap(first, last, total.Edited, total.Moved, hidden.Count(line => line >= first && line <= last) == last - first + 1);
    }
}

/// <summary>How many cells of a line differ, by kind.</summary>
internal readonly record struct CellCount(int Edited, int Moved)
{
    public CellCount Plus(CellCount other)
    {
        return new CellCount(Edited + other.Edited, Moved + other.Moved);
    }

    public CellCount With(PreviewMark mark)
    {
        return mark == PreviewMark.Edited ? this with { Edited = Edited + 1 } : this with { Moved = Moved + 1 };
    }
}
