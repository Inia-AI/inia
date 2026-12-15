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

    private readonly IUserDataUnitOfWork _userData;

    public ReportProposalSetViews(IUserDataUnitOfWork userData)
    {
        _userData = userData;
    }

    /// <summary>
    /// For each of <paramref name="turnIds"/> whose request opened a set, and each whose message
    /// joined one through <paramref name="joinedSets"/>, that set.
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
        if (sets.Count == 0)
        {
            return [];
        }

        Dictionary<string, ProposalPlace> places = await PlacesAsync(
            _userData, sets[0].OrganizationId, sets[0].WorkflowExecutionId, sets.SelectMany(static set => set.Items), cancellationToken);
        List<string> writing = [.. sets.SelectMany(WritingTurnIds).Distinct(StringComparer.Ordinal)];
        HashSet<string> unfinished = [.. await _userData.Repository<AgentConversationTurn>()
            .GetAll()
            .AsNoTracking()
            .Where(turn => writing.Contains(turn.Id)
                && turn.Status != AgentConversationTurnStatus.Completed
                && turn.Status != AgentConversationTurnStatus.Queued
                && turn.Status != AgentConversationTurnStatus.Running)
            .Select(static turn => turn.Id)
            .ToListAsync(cancellationToken)];
        Dictionary<string, ReportProposalSetDto> byId = sets.ToDictionary(
            static set => set.Id,
            set => View(set, places, WritingTurnIds(set).Overlaps(unfinished)),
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

    /// <summary>The messages that wrote the set's changes: each item's last proposer, or the set's opener for an item older than that record.</summary>
    public static HashSet<string> WritingTurnIds(ReportProposalSet set)
    {
        return [.. set.Items.Select(item => item.TurnId ?? set.TurnId)];
    }

    /// <summary>"1 paragraph" or "N paragraphs".</summary>
    public static string Summary(int paragraphs)
    {
        return paragraphs == 1 ? ONE_PARAGRAPH : string.Format(CultureInfo.InvariantCulture, PARAGRAPHS, paragraphs);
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

    private static ReportProposalSetDto View(ReportProposalSet set, Dictionary<string, ProposalPlace> places, bool incomplete)
    {
        return new ReportProposalSetDto
        {
            Id = set.Id,
            State = JsonNamingPolicy.CamelCase.ConvertName(set.State.ToString()),
            StaleReason = set.State == ReportProposalSetState.Stale && set.StaleReason is ReportProposalStaleReason reason
                ? JsonNamingPolicy.CamelCase.ConvertName(reason.ToString())
                : null,
            Version = set.Version,
            Summary = Summary(set.Items.Count(static item => item.Kind == ReportProposalItemKind.Paragraph)),
            HeadlineWarning = set.HeadlineWarning,
            FigureNotice = set.FigureNotice,
            Incomplete = incomplete,
            Items = [.. set.Items
                .Select(item => (Item: item, Place: places.GetValueOrDefault(item.TargetId) ?? ProposalPlace.Gone))
                .OrderBy(static pair => pair.Place.SectionOrder)
                .ThenBy(static pair => pair.Place.Order)
                .Select(static pair => new ReportProposalItemDto
                {
                    Id = pair.Item.Id,
                    Kind = JsonNamingPolicy.CamelCase.ConvertName(pair.Item.Kind.ToString()),
                    ParagraphId = pair.Item.TargetId,
                    Section = pair.Place.Section,
                    Subheading = pair.Place.Subheading,
                    OldText = pair.Item.OldContent,
                    NewText = pair.Item.NewContent,
                    Explanation = pair.Item.Explanation,
                    Sources = Sources(pair.Item.SourcesJson),
                })],
        };
    }
}

/// <summary>Where a proposed change's paragraph sits: its section's title, its subheading, and their order.</summary>
public sealed record ProposalPlace(string? Section, string? Subheading, int SectionOrder, int Order)
{
    /// <summary>The place of a paragraph no longer in the report, which sorts last.</summary>
    public static ProposalPlace Gone { get; } = new(null, null, int.MaxValue, int.MaxValue);
}
