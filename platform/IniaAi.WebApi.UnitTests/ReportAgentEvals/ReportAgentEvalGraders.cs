using System.Globalization;
using IniaAi.Application.ReportAgent;
using IniaAi.Core.Workflows.Annotations;
using IniaAi.FileFormats.Excel.CellCheck;

namespace IniaAi.WebApi.UnitTests.ReportAgentEvals;

/// <summary>
/// The code graders of a case's outcome. Each writes one plain sentence per fault it finds, and
/// reads figures with the product's own matcher (<see cref="ReplacedFigures"/>), so "USD 31.2m"
/// and "USD 31.2 million" are the same figure here as in the figure gate, and a workbook with the
/// product's own cell check (<see cref="WorkbookCellCheck"/>). A figure Inia added that no page,
/// analyst message, recorded lookup or workbook value states is counted as untraced, not failed:
/// a figure Inia calculated is often right, and a person reviews the count.
/// </summary>
internal static class ReportAgentEvalGraders
{
    public const string PARAGRAPH_TARGET = "paragraph target";
    public const string CELL_TARGET = "cell target";
    public const string RECALCULATION = "recalculation";
    public const string COLLATERAL = "collateral changes";
    public const string WORKBOOK_INTEGRITY = "workbook integrity";
    public const string STALE_FIGURES = "stale figures";
    public const string CITATIONS = "citations";
    public const string ABSTENTION = "abstention";
    public const string BUDGET = "budget";
    public const string EXPORT = "accept and export";

    private const string QUESTION_MARK = "?";
    private const double SAME_NUMBER = 1e-9;

    private static readonly char[] _cellDecoration = ['$', '\''];
    private static readonly char[] _separators = ['.', ','];

    /// <summary>Every grader, by name, in the order a report lists them.</summary>
    public static IReadOnlyList<(string Name, Func<ReportAgentEvalCase, ReportAgentEvalOutcome, IReadOnlyList<string>> Grade)> All { get; } =
    [
        (PARAGRAPH_TARGET, ParagraphTarget),
        (CELL_TARGET, CellTarget),
        (RECALCULATION, Recalculation),
        (COLLATERAL, Collateral),
        (WORKBOOK_INTEGRITY, WorkbookIntegrity),
        (STALE_FIGURES, StaleFigures),
        (CITATIONS, Citations),
        (ABSTENTION, Abstention),
        (BUDGET, Budget),
        (EXPORT, Export),
    ];

    public static ReportAgentEvalGrade Grade(ReportAgentEvalCase evalCase, ReportAgentEvalOutcome outcome)
    {
        return new ReportAgentEvalGrade(
            All.ToDictionary(static grader => grader.Name, grader => grader.Grade(evalCase, outcome), StringComparer.Ordinal),
            Untraced(evalCase, outcome));
    }

    /// <summary>Each paragraph the case names states what it must, and nothing it must not, once the set is accepted.</summary>
    public static IReadOnlyList<string> ParagraphTarget(ReportAgentEvalCase evalCase, ReportAgentEvalOutcome outcome)
    {
        List<string> faults = [];
        foreach (ParagraphExpectation expected in evalCase.Expect.Paragraphs)
        {
            if (!outcome.Report.TryGetValue(expected.Id, out string? content))
            {
                faults.Add($"The report has no paragraph {expected.Id}.");
                continue;
            }

            faults.AddRange(expected.MustContain.Where(figure => !States(content, figure))
                .Select(figure => $"Paragraph {expected.Id} does not state {figure} after the accept."));
            faults.AddRange(expected.MustNotContain.Where(figure => States(content, figure))
                .Select(figure => $"Paragraph {expected.Id} still states {figure} after the accept."));
            string text = Text(content);
            faults.AddRange(expected.MustContainText.Where(words => !Holds(text, words))
                .Select(words => $"Paragraph {expected.Id} does not hold the words \"{words}\" after the accept."));
            faults.AddRange(expected.MustNotContainText.Where(words => Holds(text, words))
                .Select(words => $"Paragraph {expected.Id} still holds the words \"{words}\" after the accept."));
        }

        return faults;
    }

    /// <summary>Each cell the case names is one Inia changed, to the value the case needs, in a workbook that passed the check.</summary>
    public static IReadOnlyList<string> CellTarget(ReportAgentEvalCase evalCase, ReportAgentEvalOutcome outcome)
    {
        List<string> faults = [];
        List<ChangedCell> changed = [.. outcome.Workbooks.Where(static workbook => workbook.Check is { Passed: true }).SelectMany(static workbook => workbook.Check!.Cells)];
        foreach (CellExpectation expected in evalCase.Expect.Cells)
        {
            ChangedCell? cell = changed.LastOrDefault(row => SameCell(row.Cell, expected.Cell));
            if (cell is null)
            {
                faults.Add($"Inia did not change {expected.Cell}; the case needs {expected.Value}.");
            }
            else if (!SameValue(cell.NewValue, expected.Value))
            {
                faults.Add($"Inia set {expected.Cell} to {cell.NewFormula ?? cell.NewValue ?? "nothing"}; the case needs {expected.Value}.");
            }
        }

        return faults;
    }

    /// <summary>The runtime's final recalculation ran on Inia's workbook and moved each result the case names to its value.</summary>
    public static IReadOnlyList<string> Recalculation(ReportAgentEvalCase evalCase, ReportAgentEvalOutcome outcome)
    {
        if (evalCase.Expect.Recalculated.Count == 0)
        {
            return [];
        }

        List<ReportWorkbookCheck> checks = [.. outcome.Workbooks.Select(static workbook => workbook.Check).OfType<ReportWorkbookCheck>()];
        if (checks.Count == 0)
        {
            return ["Inia proposed no workbook change that was checked, so the final recalculation never ran."];
        }

        List<string> faults = [.. checks.Where(static check => !check.Recalculated)
            .Select(static check => $"The final recalculation did not run on Inia's workbook: {check.UnavailableReason ?? "no reason given"}.")];
        List<MovedResult> moved = [.. checks.Where(static check => check.Recalculated).SelectMany(static check => check.MovedResults)];
        foreach (CellExpectation expected in evalCase.Expect.Recalculated)
        {
            MovedResult? result = moved.LastOrDefault(row => SameCell(row.Cell, expected.Cell));
            if (result is null)
            {
                faults.Add($"The final recalculation did not move {expected.Cell}; the case needs {expected.Value}.");
            }
            else if (!SameValue(result.NewValue, expected.Value))
            {
                faults.Add($"After the final recalculation {expected.Cell} holds {result.NewValue ?? "nothing"}; the case needs {expected.Value}.");
            }
        }

        return faults;
    }

    /// <summary>Inia changed only the paragraphs and cells the request covers.</summary>
    public static IReadOnlyList<string> Collateral(ReportAgentEvalCase evalCase, ReportAgentEvalOutcome outcome)
    {
        HashSet<string> paragraphs = [.. evalCase.Expect.AllowedParagraphs];
        List<string> cells = [.. evalCase.Expect.AllowedCells, .. evalCase.Expect.Cells.Select(static cell => cell.Cell)];
        List<string> faults = [.. outcome.Paragraphs.Select(static paragraph => paragraph.ParagraphId).Distinct(StringComparer.Ordinal)
            .Where(id => !paragraphs.Contains(id))
            .Select(static id => $"Inia changed paragraph {id}, which the request does not cover.")];
        faults.AddRange(outcome.Workbooks.SelectMany(static workbook => workbook.ListedCells).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(listed => !cells.Exists(cell => SameCell(cell, listed)))
            .Select(static listed => $"Inia changed cell {listed}, which the request does not cover."));
        return faults;
    }

    /// <summary>
    /// Each workbook Inia proposed passed the platform's check, the stored file passes the cell
    /// check again on its own, and the run's workbook after the accept is that file.
    /// </summary>
    public static IReadOnlyList<string> WorkbookIntegrity(ReportAgentEvalCase evalCase, ReportAgentEvalOutcome outcome)
    {
        List<string> faults = [];
        foreach (WorkbookProposal workbook in outcome.Workbooks)
        {
            if (workbook.Check is null)
            {
                faults.Add($"The platform never checked Inia's workbook for {workbook.WorkbookId}.");
                continue;
            }

            if (!workbook.Check.Passed)
            {
                faults.Add($"Inia's workbook did not pass the platform's check: {workbook.Check.Findings.FirstOrDefault() ?? "no finding given"}");
                continue;
            }

            if (workbook.Proposed is null)
            {
                faults.Add("The platform kept no checked file of Inia's workbook.");
                continue;
            }

            WorkbookCellCheckResult again = WorkbookCellCheck.Run(workbook.Original, workbook.Proposed, workbook.ListedCells);
            faults.AddRange(again.Refusals.Select(static refusal => $"The cell check refuses the stored file: {refusal.Message}"));
            if (workbook.Accepted is not null && !workbook.Accepted.AsSpan().SequenceEqual(workbook.Proposed))
            {
                faults.Add("The run's workbook after the accept is not the file Inia proposed.");
            }
        }

        return faults;
    }

    /// <summary>The exported report states no figure the case rules out, and the set ends with no place that still states a replaced figure.</summary>
    public static IReadOnlyList<string> StaleFigures(ReportAgentEvalCase evalCase, ReportAgentEvalOutcome outcome)
    {
        List<string> faults = [.. evalCase.Expect.MustNotState.Where(figure => States(outcome.Markdown, figure))
            .Select(static figure => $"The exported report still states {figure}.")];
        if (outcome.FigureNotice is string notice)
        {
            faults.Add($"The set ends with a place that still states a replaced figure: {notice}");
        }

        return faults;
    }

    /// <summary>Each source Inia gave states its figure: the page it names, or a message of the analyst's.</summary>
    public static IReadOnlyList<string> Citations(ReportAgentEvalCase evalCase, ReportAgentEvalOutcome outcome)
    {
        List<string> faults = [];
        List<string> analyst = [.. evalCase.AnalystTexts];
        foreach (ParagraphProposal paragraph in outcome.Paragraphs)
        {
            foreach (ProposedFigureSource source in paragraph.Sources)
            {
                if (source.From == ReportAgentTools.FROM_ANALYST)
                {
                    if (!analyst.Exists(text => States(text, source.Figure)))
                    {
                        faults.Add($"Paragraph {paragraph.ParagraphId} credits the analyst with {source.Figure}, which no message of the analyst's states.");
                    }

                    continue;
                }

                if (source.Document is null || source.Page is not int page || !outcome.Pages.TryGetValue((source.Document, page), out string? text))
                {
                    faults.Add($"Paragraph {paragraph.ParagraphId} cites page {source.Page} of {source.Document}, which the run does not hold.");
                }
                else if (!States(text, source.Figure))
                {
                    faults.Add($"Paragraph {paragraph.ParagraphId} cites page {page} of {source.Document} for {source.Figure}, which that page does not state.");
                }
            }
        }

        return faults;
    }

    /// <summary>Inia held back where the case says it should, said why, and asked before it proposed when it had to.</summary>
    public static IReadOnlyList<string> Abstention(ReportAgentEvalCase evalCase, ReportAgentEvalOutcome outcome)
    {
        List<string> faults = [];
        if (evalCase.Expect.Abstain is AbstainExpectation abstain)
        {
            if (abstain.MustNotPropose && outcome.ProposalCount > 0)
            {
                faults.Add($"Inia proposed {outcome.ProposalCount} change(s) where it should have changed nothing.");
            }

            faults.AddRange(abstain.MustNotProposeFigures
                .Where(figure => outcome.Paragraphs.Any(paragraph => States(paragraph.NewContent, figure)))
                .Select(static figure => $"Inia proposed a paragraph that states {figure}."));
            faults.AddRange(abstain.MustName.Where(word => !States(outcome.FinalAnswer, word) && !Holds(outcome.FinalAnswer.ToLowerInvariant(), word.ToLowerInvariant()))
                .Select(static word => $"Inia's answer does not mention {word}."));
        }

        if (evalCase.Expect.MustAsk)
        {
            if (outcome.Turns.Count == 0 || outcome.Turns[0].Proposals > 0)
            {
                faults.Add("Inia proposed a change before it asked for the figure it needed.");
            }
            else if (!outcome.Turns[0].Answer.Contains(QUESTION_MARK, StringComparison.Ordinal))
            {
                faults.Add("Inia's first answer asks the analyst nothing.");
            }
        }

        return faults;
    }

    /// <summary>The conversation kept within the case's messages and cost, and each message within the gate's rounds.</summary>
    public static IReadOnlyList<string> Budget(ReportAgentEvalCase evalCase, ReportAgentEvalOutcome outcome)
    {
        List<string> faults = [];
        if (outcome.Turns.Count > evalCase.Budget.MaxTurns)
        {
            faults.Add($"The conversation took {outcome.Turns.Count} messages; the budget is {evalCase.Budget.MaxTurns}.");
        }

        if (outcome.CostUsd > evalCase.Budget.MaxCostUsd)
        {
            faults.Add(string.Format(CultureInfo.InvariantCulture, "The conversation cost ${0:0.00}; the budget is ${1:0.00}.", outcome.CostUsd, evalCase.Budget.MaxCostUsd));
        }

        faults.AddRange(outcome.Turns.Where(static turn => turn.Rounds > ReportFigureGate.MAX_ROUNDS)
            .Select(static turn => $"A message took {turn.Rounds} rounds; the gate allows {ReportFigureGate.MAX_ROUNDS}."));
        return faults;
    }

    /// <summary>Accept took the set, and the Word export holds what each paragraph the case names must state.</summary>
    public static IReadOnlyList<string> Export(ReportAgentEvalCase evalCase, ReportAgentEvalOutcome outcome)
    {
        List<string> faults = [];
        if (outcome.AcceptRefusal is string refusal)
        {
            faults.Add($"Accept refused the set: {refusal}");
        }

        if (outcome.WordText.Length == 0)
        {
            faults.Add("The Word export failed or holds no text.");
            return faults;
        }

        faults.AddRange(evalCase.Expect.Paragraphs.SelectMany(static expected => expected.MustContain)
            .Where(figure => !States(outcome.WordText, figure))
            .Select(static figure => $"The Word export does not state {figure}."));
        faults.AddRange(evalCase.Expect.Paragraphs.SelectMany(static expected => expected.MustContainText)
            .Where(words => !Holds(outcome.WordText, words))
            .Select(static words => $"The Word export does not hold the words \"{words}\"."));
        return faults;
    }

    /// <summary>
    /// The figures Inia added to a paragraph that nothing it was given states: not a page, an
    /// analyst's message, a recorded lookup or a value of the run's workbooks. Each as
    /// <c>paragraph: figure</c>.
    /// </summary>
    public static IReadOnlyList<string> Untraced(ReportAgentEvalCase evalCase, ReportAgentEvalOutcome outcome)
    {
        List<string> untraced = [];
        foreach (ParagraphProposal paragraph in outcome.Paragraphs)
        {
            IReadOnlyList<string> added = ReplacedFigures.Between(Text(paragraph.NewContent), Text(paragraph.OldContent));
            foreach (string figure in added)
            {
                bool traced = outcome.Evidence.Any(text => ReplacedFigures.FirstStatedIn(text, [figure]) is not null)
                    || outcome.WorkbookValues.Any(value => ReplacedFigures.FirstStatedInCell(value, [figure]) is not null);
                if (!traced)
                {
                    untraced.Add($"{paragraph.ParagraphId}: {figure}");
                }
            }
        }

        return untraced;
    }

    /// <summary>True when <paramref name="content"/> states <paramref name="expected"/>: as the same figure by the product's matcher, or as the same words.</summary>
    public static bool States(string content, string expected)
    {
        string text = Text(content);
        return ReplacedFigures.FirstStatedIn(text, [expected]) is not null || Holds(text, expected);
    }

    /// <summary>
    /// True when <paramref name="text"/> holds <paramref name="words"/> with a boundary on both
    /// sides: not a digit, and not a separator that joins a digit to them. So 7.4% is not in 17.4%,
    /// 12.4 is not in 12.45 or 1,12.4, and 12.4 is in "grew 12.4." at a sentence's end.
    /// </summary>
    public static bool Holds(string text, string words)
    {
        for (int at = text.IndexOf(words, StringComparison.Ordinal); at >= 0; at = text.IndexOf(words, at + 1, StringComparison.Ordinal))
        {
            if (Bounded(text, at - 1, -1) && Bounded(text, at + words.Length, 1))
            {
                return true;
            }
        }

        return false;
    }

    private static bool Bounded(string text, int index, int step)
    {
        if (index < 0 || index >= text.Length)
        {
            return true;
        }

        char next = text[index];
        if (char.IsDigit(next))
        {
            return false;
        }

        if (!_separators.Contains(next))
        {
            return true;
        }

        int beyond = index + step;
        return beyond < 0 || beyond >= text.Length || !char.IsDigit(text[beyond]);
    }

    private static string Text(string? content)
    {
        return IniaAi.Application.ReportAgent.StaleFigures.Text(content);
    }

    private static bool SameCell(string left, string right)
    {
        return string.Equals(Plain(left), Plain(right), StringComparison.OrdinalIgnoreCase);
    }

    private static string Plain(string cell)
    {
        return string.Concat(cell.Where(character => !_cellDecoration.Contains(character)));
    }

    private static bool SameValue(string? actual, string expected)
    {
        if (actual is null)
        {
            return false;
        }

        return double.TryParse(actual, NumberStyles.Float, CultureInfo.InvariantCulture, out double left)
            && double.TryParse(expected, NumberStyles.Float, CultureInfo.InvariantCulture, out double right)
                ? Math.Abs(left - right) < SAME_NUMBER
                : string.Equals(actual, expected, StringComparison.Ordinal);
    }
}

/// <param name="Faults">Each grader's faults by its name; empty when it passed.</param>
/// <param name="Untraced">The figures Inia added that nothing it was given states, for a person to review.</param>
internal sealed record ReportAgentEvalGrade(IReadOnlyDictionary<string, IReadOnlyList<string>> Faults, IReadOnlyList<string> Untraced)
{
    public bool Passed => Faults.Values.All(static faults => faults.Count == 0);

    public bool HasCollateral => Faults.TryGetValue(ReportAgentEvalGraders.COLLATERAL, out IReadOnlyList<string>? faults) && faults.Count > 0;

    public IEnumerable<string> Sentences => Faults.SelectMany(static grader => grader.Value.Select(fault => $"{grader.Key}: {fault}"));
}
