using System.Globalization;
using System.Text.Json;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Enums;
using IniaAi.Domain.UserData.Interfaces;
using IniaAi.WebApi.Contracts.Responses.WorkflowReports;
using Microsoft.EntityFrameworkCore;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// The proposal sets of a report conversation's turns as the API returns them: each item with its
/// section and subheading, the text before and after, Inia's explanation and the figures' sources,
/// the set's state with the reason it went stale, and whether a message that wrote one of its
/// changes ended unfinished.
/// </summary>
public sealed class ReportProposalSetViews
{
    private const string ONE_PARAGRAPH = "1 paragraph";
    private const string PARAGRAPHS = "{0} paragraphs";
    private const string ONE_WORKBOOK = "1 workbook";
    private const string WORKBOOKS = "{0} workbooks";
    private const string AND = " and ";
    private const string NOTICE_SEPARATOR = " ";

    private readonly IUserDataUnitOfWork _userData;

    public ReportProposalSetViews(IUserDataUnitOfWork userData)
    {
        _userData = userData;
    }

    /// <summary>
    /// For each of <paramref name="turnIds"/> whose request opened a set, and each whose message
    /// joined one through <paramref name="joinedSets"/>, that set. An open set whose last change was
    /// taken out is no draft, so it is left out.
    /// </summary>
    public async Task<Dictionary<string, ReportProposalSetDto>> ByTurnAsync(
        string conversationId,
        IReadOnlyCollection<string> turnIds,
        IReadOnlyDictionary<string, string> joinedSets,
        CancellationToken cancellationToken)
    {
        List<string> joinedIds = [.. joinedSets.Values.Distinct(StringComparer.Ordinal)];
        List<ReportProposalSet> sets = await _userData.Repository<ReportProposalSet>()
            .GetAll()
            .AsNoTracking()
            .Include(static set => set.Items)
            .Where(set => set.ConversationId == conversationId && (turnIds.Contains(set.TurnId) || joinedIds.Contains(set.Id)))
            .ToListAsync(cancellationToken);
        _ = sets.RemoveAll(static set => set.State == ReportProposalSetState.Open && !set.Changes.Any());
        if (sets.Count == 0)
        {
            return [];
        }

        Dictionary<string, ProposalPlace> places = await PlacesAsync(
            _userData, sets[0].OrganizationId, sets[0].WorkflowExecutionId, sets.SelectMany(static set => set.Changes), cancellationToken);
        HashSet<string> unfinished = await UnfinishedTurnIdsAsync(_userData, sets, cancellationToken);
        ReportFileNames names = await ReportFileNames.ForAsync(
            _userData,
            sets[0].OrganizationId,
            sets[0].WorkflowExecutionId,
            sets.SelectMany(static set => set.Changes
                .SelectMany(static item => new[] { item.Explanation, item.SourcesJson, item.Kind == ReportProposalItemKind.Workbook ? item.NewContent : null })
                .Append(set.FigureNotice)
                .Append(set.HeadlineWarning)),
            cancellationToken);
        Dictionary<string, ReportProposalSetDto> byId = sets.ToDictionary(
            static set => set.Id,
            set => View(set, places, WritingTurnIds(set).Overlaps(unfinished), names),
            StringComparer.Ordinal);

        var result = new Dictionary<string, ReportProposalSetDto>(StringComparer.Ordinal);
        foreach (ReportProposalSet set in sets)
        {
            result[set.TurnId] = byId[set.Id];
        }

        foreach ((string turnId, string setId) in joinedSets)
        {
            if (!result.ContainsKey(turnId) && byId.TryGetValue(setId, out ReportProposalSetDto? joined))
            {
                result[turnId] = joined;
            }
        }

        return result;
    }

    /// <summary>Where each item's paragraph sits in the report, removed paragraphs included.</summary>
    public static Task<Dictionary<string, ProposalPlace>> PlacesAsync(
        IUserDataUnitOfWork userData,
        string organizationId,
        string executionId,
        IEnumerable<ReportProposalItem> items,
        CancellationToken cancellationToken)
    {
        return PlacesAsync(userData, organizationId, executionId, items.Select(static item => item.TargetId), cancellationToken);
    }

    /// <summary>Where each paragraph of <paramref name="ids"/> sits in the report, removed paragraphs included.</summary>
    public static Task<Dictionary<string, ProposalPlace>> PlacesAsync(
        IUserDataUnitOfWork userData,
        string organizationId,
        string executionId,
        IEnumerable<string> ids,
        CancellationToken cancellationToken)
    {
        List<string> paragraphIds = [.. ids.Distinct(StringComparer.Ordinal)];
        return userData.Repository<ReportParagraph>()
            .GetAll()
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(paragraph => paragraphIds.Contains(paragraph.Id)
                && paragraph.Section.WorkflowReport.WorkflowExecutionId == executionId
                && paragraph.Section.WorkflowReport.OrganizationId == organizationId)
            .Select(static paragraph => new { paragraph.Id, Place = new ProposalPlace(paragraph.Section.Title, paragraph.Subtitle, paragraph.Section.Order, paragraph.Order) })
            .ToDictionaryAsync(static row => row.Id, static row => row.Place, StringComparer.Ordinal, cancellationToken);
    }

    /// <summary>
    /// The messages that wrote the set's changes: each item's last proposer, or the set's opener for
    /// an item older than that record. A message that took a paragraph out wrote a change too.
    /// </summary>
    public static HashSet<string> WritingTurnIds(ReportProposalSet set)
    {
        return [.. Written(set).Select(item => WriterOf(item, set))];
    }

    /// <summary>What messages wrote in the set: its changes, and the markers of paragraphs taken out of it.</summary>
    public static IEnumerable<ReportProposalItem> Written(ReportProposalSet set)
    {
        return set.Items.Where(static item => item.Kind is ReportProposalItemKind.Paragraph or ReportProposalItemKind.Workbook or ReportProposalItemKind.RemovedParagraph);
    }

    /// <summary>The message that last proposed <paramref name="item"/> of <paramref name="set"/>.</summary>
    public static string WriterOf(ReportProposalItem item, ReportProposalSet set)
    {
        return item.TurnId ?? set.TurnId;
    }

    /// <summary>
    /// The messages that wrote a change of <paramref name="sets"/> and ended without completing, or
    /// completed with an earlier round's answer while an open set holds what a later round wrote and
    /// no check saw (<see cref="ReportCheckedDraft"/>). The set cannot be accepted until that goes
    /// back or is proposed again.
    /// </summary>
    public static async Task<HashSet<string>> UnfinishedTurnIdsAsync(
        IUserDataUnitOfWork userData,
        IReadOnlyCollection<ReportProposalSet> sets,
        CancellationToken cancellationToken)
    {
        List<string> writing = [.. sets.SelectMany(WritingTurnIds).Distinct(StringComparer.Ordinal)];
        if (writing.Count == 0)
        {
            return [];
        }

        var settled = await userData.Repository<AgentConversationTurn>()
            .GetAll()
            .AsNoTracking()
            .Where(turn => writing.Contains(turn.Id)
                && turn.Status != AgentConversationTurnStatus.Queued
                && turn.Status != AgentConversationTurnStatus.Running)
            .Select(static turn => new { turn.Id, turn.Status })
            .ToListAsync(cancellationToken);
        List<ReportProposalItem> stored = await userData.Repository<ReportProposalItem>()
            .GetAll()
            .AsNoTracking()
            .Where(item => item.Kind == ReportProposalItemKind.CheckedDraft && writing.Contains(item.TargetId))
            .ToListAsync(cancellationToken);
        HashSet<string> uncheckedTurns = [.. stored
            .Where(item => sets.Any(set => set.State == ReportProposalSetState.Open
                && ReportCheckedDraft.Unchecked(item, set).Count > 0))
            .Select(static item => item.TargetId)];
        return [.. settled
            .Where(turn => turn.Status != AgentConversationTurnStatus.Completed || uncheckedTurns.Contains(turn.Id))
            .Select(static turn => turn.Id)];
    }

    /// <summary>"1 paragraph" or "N paragraphs".</summary>
    public static string Summary(int paragraphs)
    {
        return paragraphs == 1 ? ONE_PARAGRAPH : string.Format(CultureInfo.InvariantCulture, PARAGRAPHS, paragraphs);
    }

    /// <summary>What <paramref name="items"/> change: "N paragraphs", "N workbooks", or both joined by "and".</summary>
    public static string Summary(IEnumerable<ReportProposalItem> items)
    {
        List<ReportProposalItem> all = [.. items];
        int paragraphs = all.Count(static item => item.Kind == ReportProposalItemKind.Paragraph);
        int workbooks = all.Count(static item => item.Kind == ReportProposalItemKind.Workbook);
        if (workbooks == 0)
        {
            return Summary(paragraphs);
        }

        string books = workbooks == 1 ? ONE_WORKBOOK : string.Format(CultureInfo.InvariantCulture, WORKBOOKS, workbooks);
        return paragraphs == 0 ? books : Summary(paragraphs) + AND + books;
    }

    /// <summary>A figure source of an item as the API shows it.</summary>
    public static List<ReportProposalSourceDto> Sources(string? sourcesJson)
    {
        if (sourcesJson is null)
        {
            return [];
        }

        return [.. (JsonSerializer.Deserialize<List<ProposedFigureSource>>(sourcesJson, JsonSerializerOptions.Web) ?? [])
            .Select(static source => new ReportProposalSourceDto
            {
                Figure = source.Figure,
                FromYou = source.From == ReportAgentTools.FROM_ANALYST,
                Document = source.Document,
                Page = source.Page,
            })];
    }

    /// <summary>
    /// The set's own notice, then one sentence for each workbook whose file stores figures the final
    /// recalculation could not confirm, while the analyst can accept that file or has accepted it.
    /// </summary>
    private static string? FigureNotice(ReportProposalSet set)
    {
        if (set.State is not (ReportProposalSetState.Open or ReportProposalSetState.Accepted))
        {
            return set.FigureNotice;
        }

        List<string> notices = [.. set.Items
            .Where(static item => item.Kind == ReportProposalItemKind.Workbook)
            .Select(static item => ReportWorkbookProposal.FromJson(item.NewContent)?.Check)
            .Where(static check => check is { Passed: true })
            .Select(static check => check!.UnconfirmedNotice)
            .Prepend(set.FigureNotice)
            .OfType<string>()];
        return notices.Count == 0 ? null : string.Join(NOTICE_SEPARATOR, notices);
    }

    private static ReportProposalSetDto View(ReportProposalSet set, Dictionary<string, ProposalPlace> places, bool incomplete, ReportFileNames names)
    {
        return new ReportProposalSetDto
        {
            Id = set.Id,
            State = JsonNamingPolicy.CamelCase.ConvertName(set.State.ToString()),
            StaleReason = set.State == ReportProposalSetState.Stale && set.StaleReason is ReportProposalStaleReason reason
                ? JsonNamingPolicy.CamelCase.ConvertName(reason.ToString())
                : null,
            Version = set.Version,
            Summary = Summary(set.Items),
            HeadlineWarning = set.HeadlineWarning is { } warning ? names.Shown(warning) : null,
            FigureNotice = FigureNotice(set) is { } notice ? names.Shown(notice) : null,
            Incomplete = incomplete,
            Items = [.. set.Changes
                .Select(item => (Item: item, Place: places.GetValueOrDefault(item.TargetId) ?? ProposalPlace.Gone))
                .OrderBy(static pair => pair.Place.SectionOrder)
                .ThenBy(static pair => pair.Place.Order)
                .Select(pair => pair.Item.Kind == ReportProposalItemKind.Workbook
                    ? WorkbookView(pair.Item, names)
                    : new ReportProposalItemDto
                    {
                        Id = pair.Item.Id,
                        Kind = JsonNamingPolicy.CamelCase.ConvertName(pair.Item.Kind.ToString()),
                        ParagraphId = pair.Item.TargetId,
                        Section = pair.Place.Section,
                        Subheading = pair.Place.Subheading,
                        OldText = pair.Item.OldContent,
                        NewText = pair.Item.NewContent,
                        Explanation = names.Shown(pair.Item.Explanation),
                        Sources = [.. Sources(pair.Item.SourcesJson).Select(source => source with { Document = source.Document is { } document ? names.Shown(document) : null })],
                    })],
        };
    }

    /// <summary>A workbook item: no paragraph or text, and the workbook, its cells and its pending file in their place.</summary>
    private static ReportProposalItemDto WorkbookView(ReportProposalItem item, ReportFileNames names)
    {
        ReportWorkbookProposal? proposal = ReportWorkbookProposal.FromJson(item.NewContent);
        ReportWorkbookCheck? check = proposal?.Check;
        Dictionary<string, ReportShownValue> shown = check?.ShownByCell() ?? [];
        return new ReportProposalItemDto
        {
            Id = item.Id,
            Kind = JsonNamingPolicy.CamelCase.ConvertName(item.Kind.ToString()),
            Explanation = names.Shown(item.Explanation),
            Workbook = new ReportProposalWorkbookDto
            {
                DocumentId = item.TargetId,
                Name = names.Shown(proposal?.WorkbookName ?? string.Empty),
                ParagraphIds = proposal?.ParagraphIds ?? [],
                Checked = check is not null,
                Passed = check?.Passed ?? false,
                Recalculated = check?.Recalculated ?? false,
                PendingDocumentId = check?.File?.DocumentId,
                Cells = [.. (check?.Cells.Select(cell => new ReportProposalCellDto
                {
                    Cell = cell.Cell,
                    OldValue = cell.OldValue,
                    NewValue = cell.NewValue,
                    OldFormula = cell.OldFormula,
                    NewFormula = cell.NewFormula,
                    OldShown = shown.GetValueOrDefault(cell.Cell)?.OldValue,
                    NewShown = shown.GetValueOrDefault(cell.Cell)?.NewValue,
                    Row = check?.RowLabels.GetValueOrDefault(cell.Cell),
                    Column = check?.ColumnHeadings.GetValueOrDefault(cell.Cell),
                }) ?? (proposal?.Cells ?? []).Select(static cell => new ReportProposalCellDto { Cell = cell }))],
                MovedResultCount = check?.MovedResultCount ?? 0,
                MovedResults = [.. (check?.MovedResults ?? []).Select(moved => new ReportProposalCellDto
                {
                    Cell = moved.Cell,
                    OldValue = moved.OldValue,
                    NewValue = moved.NewValue,
                    OldFormula = moved.Formula,
                    NewFormula = moved.Formula,
                    OldShown = shown.GetValueOrDefault(moved.Cell)?.OldValue,
                    NewShown = shown.GetValueOrDefault(moved.Cell)?.NewValue,
                    Row = check?.RowLabels.GetValueOrDefault(moved.Cell),
                    Column = check?.ColumnHeadings.GetValueOrDefault(moved.Cell),
                })],
                KeyResults = [.. (check?.KeyResults ?? []).Select(result => new ReportProposalCellDto
                {
                    Cell = result.Cell,
                    OldValue = result.OldValue,
                    NewValue = result.NewValue,
                    OldShown = result.OldShown,
                    NewShown = result.NewShown,
                    Row = result.Outcome ?? check?.RowLabels.GetValueOrDefault(result.Cell),
                    Column = check?.ColumnHeadings.GetValueOrDefault(result.Cell),
                })],
                Beside = [.. (check?.Beside ?? []).Select(beside => new ReportProposalBesideCellDto
                {
                    Cell = beside.Cell,
                    Shown = beside.Shown,
                    Column = check?.ColumnHeadings.GetValueOrDefault(beside.Cell),
                })],
                KeptCells = [.. (check?.KeptCells ?? []).Select(static kept => new ReportProposalKeptCellDto
                {
                    Cell = kept.Cell,
                    Value = kept.Value,
                    Calculated = kept.Calculated,
                })],
                Headline = [.. (proposal?.Headline() ?? []).Select(names.Shown)],
            },
        };
    }
}

/// <summary>Where a proposed change's paragraph sits: its section's title, its subheading, and their order.</summary>
public sealed record ProposalPlace(string? Section, string? Subheading, int SectionOrder, int Order)
{
    /// <summary>The place of a paragraph no longer in the report, which sorts last.</summary>
    public static ProposalPlace Gone { get; } = new(null, null, int.MaxValue, int.MaxValue);
}
