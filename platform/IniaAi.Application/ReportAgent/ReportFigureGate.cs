using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Enums;
using IniaAi.Domain.UserData.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// The check at the end of each round of a report turn. When the turn's own changes replace a
/// figure that another paragraph or a table of the report still states (<see cref="StaleFigures"/>),
/// the gate sends Inia the places as numbered lines for <see cref="EXTRA_ROUNDS"/> more round in
/// the same turn. A table alone sends no round, because Inia cannot change a table. In that round
/// Inia updates a paragraph, or answers <c>KEEP F1</c> for a place whose figure means something
/// else; a kept place leaves the analyst's sentence, and the line never reaches the analyst. After
/// each round the set keeps one sentence for the analyst while a place still states a figure the
/// set replaces, and none once every place agrees or was kept. A message that joins an earlier
/// request's open set is checked for its own changes only, so the earlier request's leftover never
/// starts a round, though it stays in the sentence. The gate logs ids and counts only.
/// </summary>
public sealed partial class ReportFigureGate
{
    /// <summary>The rounds Inia gets to update the places the check finds, after its first.</summary>
    public const int EXTRA_ROUNDS = 1;

    /// <summary>The rounds of one turn, the first included, as the shared runner counts them.</summary>
    public const int MAX_ROUNDS = 1 + EXTRA_ROUNDS;

    public const string MESSAGE_RESOURCE = "report-agent-figure-check.md";

    private const string PLACES_SLOT = "{places}";
    private const string PARAGRAPH_LINE = "[F{0}] Paragraph {1} ({2}) still states {3}.";
    private const string TABLE_LINE = "[F{0}] Table {1} ({2}) still states {3}.";
    private const int MAX_LINES = 40;

    private static readonly Lazy<string> _message = new(() => ReportAgentConversationConsumer.ReadResource(MESSAGE_RESOURCE));

    private readonly IUserDataUnitOfWork _userData;
    private readonly ILogger<ReportFigureGate> _logger;

    /// <summary>The places each turn's extra round was sent, in their numbered order, so its KEEP lines can be read.</summary>
    private readonly Dictionary<string, IReadOnlyList<StaleFigure>> _sent = new(StringComparer.Ordinal);

    public ReportFigureGate(IUserDataUnitOfWork userData, ILogger<ReportFigureGate> logger)
    {
        _userData = userData;
        _logger = logger;
    }

    public async Task<AgentConversationRoundReview> ReviewAsync(
        AgentConversationTurn turn,
        string organizationId,
        string executionId,
        AgentConversationRound round,
        CancellationToken cancellationToken)
    {
        HashSet<string> kept = _sent.Remove(turn.Id, out IReadOnlyList<StaleFigure>? sent) ? Kept(round.Answer, sent) : [];
        ReportProposalSet? set = await SetOfAsync(turn.Id, organizationId, executionId, cancellationToken);
        if (set is null)
        {
            return AgentConversationRoundReview.Finish;
        }

        List<ReportProposalItem> paragraphs = [.. set.Items.Where(static item => item.Kind == ReportProposalItemKind.Paragraph)];
        List<TextChange> all = [.. paragraphs.Select(static item => new TextChange(item.TargetId, item.OldContent, item.NewContent))];
        List<TextChange> own = set.TurnId == turn.Id
            ? all
            : [.. paragraphs.Where(item => item.TurnId == turn.Id).Select(static item => new TextChange(item.TargetId, item.OldContent, item.NewContent))];
        List<ReportTextPlace> report = StaleFigures.ReplaceAFigure(all)
            ? await StaleFigures.ReportAsync(_userData, organizationId, executionId, cancellationToken)
            : [];

        string? notice = StaleFigures.Notice(Unkept(StaleFigures.Find(report, all), kept), StaleFigureCause.Set);
        if (!string.Equals(set.FigureNotice, notice, StringComparison.Ordinal))
        {
            await RecordAsync(set.Id, notice, cancellationToken);
        }

        List<StaleFigure> stale = Unkept(StaleFigures.Find(report, own), kept);
        int staleParagraphs = stale.Count(static found => !found.IsTable);
        bool again = staleParagraphs > 0 && !round.IsLastRound;
        _logger.LogInformation(
            "Report turn {TurnId} round {Round}: {Paragraphs} paragraph(s) and {Tables} table(s) still state a figure set {SetId} replaces, {Kept} kept; {Next}",
            turn.Id,
            round.Round,
            staleParagraphs,
            stale.Count - staleParagraphs,
            set.Id,
            kept.Count,
            again ? "Inia gets another round" : "the turn ends");

        if (!again)
        {
            return AgentConversationRoundReview.Finish;
        }

        List<StaleFigure> lines = [.. stale.Take(MAX_LINES)];
        _sent[turn.Id] = lines;
        return AgentConversationRoundReview.Continue(Message(lines));
    }

    /// <summary>What Inia reads in its next round: the places as numbered lines, then what to do.</summary>
    public static string Message(IReadOnlyList<StaleFigure> stale)
    {
        var lines = new StringBuilder();
        foreach ((StaleFigure found, int index) in stale.Take(MAX_LINES).Select(static (found, index) => (found, index)))
        {
            _ = lines.AppendLine(string.Format(
                CultureInfo.InvariantCulture,
                found.IsTable ? TABLE_LINE : PARAGRAPH_LINE,
                index + 1,
                found.ParagraphId,
                found.Place,
                found.Figure));
        }

        return _message.Value.Replace(PLACES_SLOT, lines.ToString().TrimEnd(), StringComparison.Ordinal);
    }

    /// <summary>The answer without its <c>KEEP F1</c> lines, which are for the platform, not the analyst.</summary>
    public static string WithoutKeepLines(string answer)
    {
        return KeepLineRegex().Replace(answer, string.Empty).TrimEnd();
    }

    /// <summary>The line numbers the answer's KEEP lines name, such as 1 for <c>KEEP F1</c>.</summary>
    public static IReadOnlySet<int> KeepNumbers(string answer)
    {
        return KeepLineRegex().Matches(answer)
            .SelectMany(static match => match.Groups["number"].Captures)
            .Select(static number => int.TryParse(number.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : 0)
            .ToHashSet();
    }

    /// <summary>The places of <paramref name="sent"/> the answer keeps, by the number of their line; an unknown number is ignored.</summary>
    private static HashSet<string> Kept(string answer, IReadOnlyList<StaleFigure> sent)
    {
        return [.. KeepNumbers(answer)
            .Where(number => number >= 1 && number <= sent.Count)
            .Select(number => sent[number - 1].ParagraphId)];
    }

    private static List<StaleFigure> Unkept(List<StaleFigure> stale, HashSet<string> kept)
    {
        return kept.Count == 0 ? stale : [.. stale.Where(found => !kept.Contains(found.ParagraphId))];
    }
    /// <summary>
    /// The open set the turn's proposals went to: the draft the message joined while it stays open,
    /// otherwise the turn's own; null when the turn proposed nothing or the set is no longer open.
    /// </summary>
    private async Task<ReportProposalSet?> SetOfAsync(string turnId, string organizationId, string executionId, CancellationToken cancellationToken)
    {
        string? joined = await _userData.Repository<ReportAgentTurn>()
            .GetAll()
            .AsNoTracking()
            .Where(row => row.TurnId == turnId)
            .Select(static row => row.ProposalSetId)
            .SingleOrDefaultAsync(cancellationToken);
        IQueryable<ReportProposalSet> sets = _userData.Repository<ReportProposalSet>()
            .GetAll()
            .AsNoTracking()
            .Include(static row => row.Items)
            .Where(row => row.OrganizationId == organizationId
                && row.WorkflowExecutionId == executionId
                && row.State == ReportProposalSetState.Open);
        List<ReportProposalSet> open = await sets.Where(row => row.Id == joined || row.TurnId == turnId).ToListAsync(cancellationToken);
        return open.Find(row => row.Id == joined) ?? open.Find(row => row.TurnId == turnId);
    }

    /// <summary>Stores the sentence with the set while it is open, and renews its version, since the set the analyst sees changed.</summary>
    private Task<int> RecordAsync(string setId, string? notice, CancellationToken cancellationToken)
    {
        string version = ReportProposalSet.NewVersion();
        DateTime now = DateTime.UtcNow;
        return _userData.Repository<ReportProposalSet>()
            .GetAll()
            .Where(row => row.Id == setId && row.State == ReportProposalSetState.Open)
            .ExecuteUpdateAsync(
                row => row
                    .SetProperty(set => set.FigureNotice, notice)
                    .SetProperty(set => set.Version, version)
                    .SetProperty(set => set.UpdatedAt, now),
                cancellationToken);
    }

    /// <summary>
    /// A line that holds only KEEP and its numbers, such as <c>KEEP F1</c> or <c>KEEP F1, F2</c>,
    /// after an optional list marker, in optional bold or code marks, with an optional full stop.
    /// </summary>
    [GeneratedRegex(@"^[ \t]*(?:[-*+][ \t]+|\d+[.)][ \t]+)?(?:\*\*|__|`)?[ \t]*KEEP[ \t]+F(?<number>\d+)(?:[ \t]*,[ \t]*F(?<number>\d+))*[ \t]*(?:\*\*|__|`)?[ \t]*\.?[ \t]*(?:\r?\n|$)", RegexOptions.Multiline)]
    private static partial Regex KeepLineRegex();
}
