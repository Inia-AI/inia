using System.Text.Json;
using IniaAi.Common;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Enums;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// A paragraph's change as it was when a message took it out of the draft, stored as the content of
/// a <see cref="ReportProposalItemKind.RemovedParagraph"/> item. It goes back into the draft when
/// that message ends unfinished (<see cref="ReportDraftRestore"/>), and means nothing once it completed.
/// </summary>
/// <param name="TurnId">The message that last proposed the change.</param>
/// <param name="FigureNotice">The figure sentence of the set when the change was in it.</param>
public sealed record ReportRemovedParagraph(
    string NewContent,
    string Explanation,
    string? SourcesJson,
    string ArgumentsSha256,
    string TurnId,
    string? FigureNotice)
{
    /// <summary>The change of <paramref name="item"/>, a paragraph item of <paramref name="set"/>.</summary>
    public static ReportRemovedParagraph Of(ReportProposalItem item, ReportProposalSet set)
    {
        return new ReportRemovedParagraph(item.NewContent, item.Explanation, item.SourcesJson, item.ArgumentsSha256, item.TurnId ?? set.TurnId, set.FigureNotice);
    }

    public string ToJson()
    {
        return JsonSerializer.Serialize(this, JsonSerializerOptions.Web);
    }

    /// <summary>The change a marker item holds; null when its content is not one.</summary>
    public static ReportRemovedParagraph? FromJson(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<ReportRemovedParagraph>(json, JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>A figure Inia kept in a place the set does not change, because it means something else there.</summary>
/// <param name="TurnId">The message that kept it, for whose later rounds it stays kept.</param>
/// <param name="ReplacedBy">
/// The changes that replaced the figure when Inia kept it. Once another change of the set replaces
/// it too, the place may mean that one, so Inia is asked again.
/// </param>
public sealed record ReportKeptFigure(string ParagraphId, string Figure, string TurnId, IReadOnlyList<string> ReplacedBy)
{
    /// <summary>The kept figures of <paramref name="set"/>, from its one <see cref="ReportProposalItemKind.KeptFigures"/> item.</summary>
    public static List<ReportKeptFigure> In(ReportProposalSet set)
    {
        ReportProposalItem? item = set.Items.FirstOrDefault(static item => item.Kind == ReportProposalItemKind.KeptFigures);
        try
        {
            return item is null ? [] : JsonSerializer.Deserialize<List<ReportKeptFigure>>(item.NewContent, JsonSerializerOptions.Web) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The content of the set's item for <paramref name="kept"/>.</summary>
    public static string ToJson(IReadOnlyList<ReportKeptFigure> kept)
    {
        return JsonSerializer.Serialize(kept, JsonSerializerOptions.Web);
    }

    /// <summary>A new item of <paramref name="setId"/> for the kept figures <paramref name="json"/>.</summary>
    public static ReportProposalItem ItemOf(string setId, string json)
    {
        string sha256 = json.GetSha256HashLowercase();
        return new ReportProposalItem
        {
            SetId = setId,
            Kind = ReportProposalItemKind.KeptFigures,
            TargetId = setId,
            BaseSha256 = sha256,
            NewContent = json,
            ArgumentsSha256 = sha256,
        };
    }
}

/// <summary>
/// A draft as the check at the end of a round left it, stored in the
/// <see cref="ReportProposalItemKind.CheckedDraft"/> item of its set, whose target is the turn, from
/// the moment that check asks for another round until the next check finishes, or until the next
/// message starts when no check follows. It outlives the undo of a lost round, because a late call of
/// that round can still land while the turn runs. So whatever a settled turn wrote beyond it was
/// never checked, however the turn settled.
/// </summary>
public sealed record ReportCheckedDraft(string? FigureNotice, string? HeadlineWarning, IReadOnlyList<ReportCheckedItem> Items)
{
    public static ReportCheckedDraft Of(ReportProposalSet set)
    {
        return new ReportCheckedDraft(
            set.FigureNotice,
            set.HeadlineWarning,
            [.. set.Items.Where(static item => item.Kind != ReportProposalItemKind.CheckedDraft).Select(ReportCheckedItem.Of)]);
    }

    /// <summary>The state a stored item holds; null when its content is not one.</summary>
    public static ReportCheckedDraft? FromJson(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<ReportCheckedDraft>(json, JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The item that stores this state of set <paramref name="setId"/> for turn <paramref name="turnId"/>.</summary>
    public ReportProposalItem ItemOf(string setId, string turnId)
    {
        string json = JsonSerializer.Serialize(this, JsonSerializerOptions.Web);
        string sha256 = json.GetSha256HashLowercase();
        return new ReportProposalItem
        {
            SetId = setId,
            Kind = ReportProposalItemKind.CheckedDraft,
            TargetId = turnId,
            BaseSha256 = sha256,
            NewContent = json,
            ArgumentsSha256 = sha256,
        };
    }

    /// <summary>
    /// The changes and markers of <paramref name="set"/> that the turn of <paramref name="stored"/>
    /// wrote and its last finished check did not see. What another message wrote since does not count,
    /// so a stored state that outlived its message blocks nothing by itself.
    /// </summary>
    public static List<ReportProposalItem> Unchecked(ReportProposalItem stored, ReportProposalSet set)
    {
        IReadOnlyList<ReportCheckedItem> seen = set.Id == stored.SetId ? FromJson(stored.NewContent)?.Items ?? [] : [];
        return [.. ReportProposalSetViews.Written(set)
            .Where(item => ReportProposalSetViews.WriterOf(item, set) == stored.TargetId && !seen.Contains(ReportCheckedItem.Of(item)))];
    }
}

/// <summary>One item of a <see cref="ReportCheckedDraft"/>.</summary>
public sealed record ReportCheckedItem(
    ReportProposalItemKind Kind,
    string TargetId,
    string BaseSha256,
    string? OldContent,
    string NewContent,
    string Explanation,
    string? SourcesJson,
    string ArgumentsSha256,
    string? TurnId)
{
    public static ReportCheckedItem Of(ReportProposalItem item)
    {
        return new ReportCheckedItem(
            item.Kind, item.TargetId, item.BaseSha256, item.OldContent, item.NewContent, item.Explanation, item.SourcesJson, item.ArgumentsSha256, item.TurnId);
    }
}
