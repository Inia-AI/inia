using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.Application.RunDocuments;
using IniaAi.Common;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.Citations;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Enums;
using IniaAi.Domain.Specifications.WorkflowExecutions;
using IniaAi.Domain.UserData.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// Checks a <c>propose_paragraph_edit</c> call and records it in the request's set: a paragraph of
/// kind Paragraph of this run, a current base, proposal-mode HTML (<see cref="ReportHtml.Problems"/>),
/// only the paragraph's own citation markers, sources the text holds, a real change and an
/// explanation that fits. The set is the conversation's open draft the message joined, or the
/// turn's own, opened on its first proposal. A later call for the same paragraph replaces the
/// item's text and keeps its first base and before text; the same call twice writes nothing. A call
/// with the report's own text takes the paragraph out of the draft, and leaves a marker with the
/// change it had (<see cref="ReportRemovedParagraph"/>), so the change goes back when the message
/// ends unfinished. Calls of one turn that write at the same moment can collide on the set's or
/// the item's unique index: each tries again, and one still colliding after
/// <see cref="ATTEMPTS"/> tries gets <see cref="ReportProposalErrors.Busy"/>.
/// </summary>
public sealed partial class ProposeParagraphEditCommandHandler
    : IRequestHandler<ProposeParagraphEditCommand, ErrorOr<ProposeParagraphEditResult>>
{
    private const string RECORDED = "OK: recorded. The draft now changes {0}. A later call for this paragraph replaces this proposal.";
    private const string TAKEN_OUT = "OK: taken out. The draft no longer changes this paragraph, and now {0}.";
    private const string STILL_CHANGES = "changes {0}";
    private const string HOLDS_NOTHING = "holds no change";
    private const int ATTEMPTS = 3;

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    private readonly IUserDataUnitOfWork _userData;
    private readonly RunDocumentStager _documents;

    public ProposeParagraphEditCommandHandler(IUserDataUnitOfWork userData, RunDocumentStager documents)
    {
        _userData = userData;
        _documents = documents;
    }

    public async Task<ErrorOr<ProposeParagraphEditResult>> Handle(ProposeParagraphEditCommand request, CancellationToken cancellationToken)
    {
        if (CheckInput(request) is Error invalid)
        {
            return invalid;
        }

        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await ProposeAsync(request, cancellationToken);
            }
            catch (DbUpdateException)
            {
                _userData.ClearChangeTracker();
                if (attempt == ATTEMPTS)
                {
                    return ReportProposalErrors.Busy;
                }
            }
        }
    }

    /// <summary>The paragraph's new text, its sources and its explanation, as the schema bounds them.</summary>
    private static Error? CheckInput(ProposeParagraphEditCommand request)
    {
        if (!ReportAgentTools.IsParagraphId(request.ParagraphId))
        {
            return ReportProposalErrors.InputInvalid("paragraphId", "is not a paragraph id from report.json");
        }

        if (!ReportAgentTools.IsSha256(request.BaseSha256))
        {
            return ReportProposalErrors.InputInvalid("baseSha256", "is not 64 lowercase hex characters");
        }

        if (string.IsNullOrWhiteSpace(request.NewText))
        {
            return ReportProposalErrors.InputInvalid("newText", "is empty");
        }

        if (request.NewText.Length > ReportAgentTools.NEW_TEXT_MAX_LENGTH)
        {
            return ReportProposalErrors.InputInvalid("newText", $"is longer than {ReportAgentTools.NEW_TEXT_MAX_LENGTH:N0} characters");
        }

        if (string.IsNullOrWhiteSpace(request.Explanation))
        {
            return ReportProposalErrors.ExplanationMissing;
        }

        if (request.Explanation.Length > ReportAgentTools.EXPLANATION_MAX_LENGTH)
        {
            return ReportProposalErrors.ExplanationTooLong;
        }

        IReadOnlyList<ProposedFigureSource> sources = request.Sources ?? [];
        if (sources.Count > ReportAgentTools.MAX_SOURCES)
        {
            return ReportProposalErrors.InputInvalid("sources", $"has more than {ReportAgentTools.MAX_SOURCES} items");
        }

        for (int index = 0; index < sources.Count; index++)
        {
            if (CheckSource(sources[index], index) is Error source)
            {
                return source;
            }
        }

        return null;
    }

    private static Error? CheckSource(ProposedFigureSource source, int index)
    {
        string item = string.Format(CultureInfo.InvariantCulture, "sources item {0}", index + 1);
        if (string.IsNullOrWhiteSpace(source.Figure) || source.Figure.Length > ReportAgentTools.FIGURE_MAX_LENGTH)
        {
            return ReportProposalErrors.InputInvalid(item, $"needs a figure of 1 to {ReportAgentTools.FIGURE_MAX_LENGTH} characters");
        }

        return source.From switch
        {
            ReportAgentTools.FROM_ANALYST when source.Document is null && source.Page is null => null,
            ReportAgentTools.FROM_ANALYST => ReportProposalErrors.InputInvalid(item, "is from the analyst, so it takes no document or page"),
            ReportAgentTools.FROM_DOCUMENT when string.IsNullOrWhiteSpace(source.Document)
                || source.Document.Length > ReportAgentTools.DOCUMENT_MAX_LENGTH
                || source.Page is not (>= 1 and <= ReportAgentTools.MAX_PAGE)
                => ReportProposalErrors.InputInvalid(item, "is from a document, so it needs the document's name and the page"),
            ReportAgentTools.FROM_DOCUMENT => null,
            _ => ReportProposalErrors.InputInvalid(item, "needs from set to document or analyst"),
        };
    }

    private async Task<ErrorOr<ProposeParagraphEditResult>> ProposeAsync(ProposeParagraphEditCommand request, CancellationToken cancellationToken)
    {
        AgentConversationTurn? turn = await ReportProposalDrafts.TurnAsync(
            _userData, request.OrganizationId, request.ExecutionId, request.TurnId, cancellationToken);
        if (turn is null || !ReportProposalDrafts.MayPropose(turn))
        {
            return ReportProposalErrors.TurnClosed;
        }

        ReportParagraph? paragraph = await _userData.Repository<ReportParagraph>()
            .GetAll(new ReportParagraphByIdSpec(request.ParagraphId, request.ExecutionId, request.OrganizationId))
            .AsNoTracking()
            .SingleOrDefaultAsync(cancellationToken);
        if (paragraph is null || paragraph.Kind != ReportParagraphKind.Paragraph)
        {
            return ReportProposalErrors.ParagraphNotFound(request.ParagraphId);
        }

        if (!string.Equals(request.BaseSha256, ReportParagraphWriter.BaseOf(paragraph.Content), StringComparison.Ordinal))
        {
            return ReportProposalErrors.BaseChanged;
        }

        if (IsReportsText(request.NewText, paragraph))
        {
            return await ReportProposalDrafts.SaveWhileOpenAsync(_userData, turn.Id, token => TakeOutAsync(request, turn, token), cancellationToken);
        }

        if (CheckText(request, paragraph) is Error text)
        {
            return text;
        }

        if (await CheckDocumentSourcesAsync(request, cancellationToken) is Error source)
        {
            return source;
        }

        return await ReportProposalDrafts.SaveWhileOpenAsync(_userData, turn.Id, token => RecordAsync(request, turn, paragraph, token), cancellationToken);
    }

    /// <summary>Records the change in the open draft, in place of an earlier one of the same paragraph.</summary>
    private async Task<ErrorOr<ProposeParagraphEditResult>> RecordAsync(ProposeParagraphEditCommand request, AgentConversationTurn turn, ReportParagraph paragraph, CancellationToken cancellationToken)
    {
        ErrorOr<ReportProposalSet> found = await ReportProposalDrafts.OpenSetAsync(
            _userData, request.OrganizationId, request.ExecutionId, turn, cancellationToken);
        if (found.IsError)
        {
            return found.Errors;
        }

        ReportProposalSet set = found.Value;
        string arguments = ArgumentsSha256(request);
        ReportProposalItem? earlier = set.Items.FirstOrDefault(existing =>
            existing.Kind == ReportProposalItemKind.Paragraph && existing.TargetId == request.ParagraphId);
        bool repeated = earlier?.ArgumentsSha256 == arguments;
        if (!repeated && request.RefuseNew is Error refused)
        {
            return refused;
        }

        ReportProposalItem item = earlier ?? ReportProposalDrafts.NewItem(_userData, set, ReportProposalItemKind.Paragraph, request.ParagraphId);
        if (!repeated)
        {
            if (earlier is null)
            {
                item.BaseSha256 = request.BaseSha256;
                item.OldContent = paragraph.Content;
            }

            item.NewContent = request.NewText;
            item.Explanation = request.Explanation.Trim();
            item.SourcesJson = request.Sources is { Count: > 0 } sources ? JsonSerializer.Serialize(sources, _json) : null;
            item.ArgumentsSha256 = arguments;
            item.TurnId = turn.Id;
            if (Marker(set, request.ParagraphId) is { } marker)
            {
                ReportProposalDrafts.Remove(_userData, set, marker);
            }

            set.Version = ReportProposalSet.NewVersion();
            set.UpdatedAt = DateTime.UtcNow;
            _ = await _userData.CompleteAsync(cancellationToken);
        }
        else if (!string.Equals(item.TurnId, turn.Id, StringComparison.Ordinal))
        {
            item.TurnId = turn.Id;
            set.UpdatedAt = DateTime.UtcNow;
            _ = await _userData.CompleteAsync(cancellationToken);
        }

        return new ProposeParagraphEditResult(
            set.Id, item.Id, string.Format(CultureInfo.InvariantCulture, RECORDED, ReportProposalSetViews.Summary(set.Items)), arguments, repeated);
    }

    /// <summary>
    /// Takes the paragraph's change out of the open draft, so the paragraph keeps the report's own
    /// text. With no change to take out, the call is <see cref="ReportProposalErrors.NoChange"/>.
    /// </summary>
    private async Task<ErrorOr<ProposeParagraphEditResult>> TakeOutAsync(ProposeParagraphEditCommand request, AgentConversationTurn turn, CancellationToken cancellationToken)
    {
        ReportProposalSet? set = await ReportProposalDrafts.FindSetAsync(
            _userData, request.OrganizationId, request.ExecutionId, turn, cancellationToken);
        if (set is not { State: ReportProposalSetState.Open })
        {
            return ReportProposalErrors.NoChange;
        }

        string arguments = ArgumentsSha256(request);
        ReportProposalItem? marker = Marker(set, request.ParagraphId);
        ReportProposalItem? item = set.Items.FirstOrDefault(existing =>
            existing.Kind == ReportProposalItemKind.Paragraph && existing.TargetId == request.ParagraphId);
        if (item is null)
        {
            return marker?.TurnId == turn.Id && marker.ArgumentsSha256 == arguments
                ? new ProposeParagraphEditResult(set.Id, marker.Id, TakenOut(set), arguments, Repeated: true)
                : ReportProposalErrors.NoChange;
        }

        if (request.RefuseNew is Error refused)
        {
            return refused;
        }

        marker ??= ReportProposalDrafts.NewItem(_userData, set, ReportProposalItemKind.RemovedParagraph, request.ParagraphId);
        marker.BaseSha256 = item.BaseSha256;
        marker.OldContent = item.OldContent;
        marker.NewContent = ReportRemovedParagraph.Of(item, set).ToJson();
        marker.Explanation = request.Explanation.Trim();
        marker.ArgumentsSha256 = arguments;
        marker.TurnId = turn.Id;
        ReportProposalDrafts.Remove(_userData, set, item);
        set.Version = ReportProposalSet.NewVersion();
        set.UpdatedAt = DateTime.UtcNow;
        _ = await _userData.CompleteAsync(cancellationToken);
        return new ProposeParagraphEditResult(set.Id, marker.Id, TakenOut(set), arguments, Repeated: false);
    }

    private static string TakenOut(ReportProposalSet set)
    {
        string now = set.Changes.Any()
            ? string.Format(CultureInfo.InvariantCulture, STILL_CHANGES, ReportProposalSetViews.Summary(set.Items))
            : HOLDS_NOTHING;
        return string.Format(CultureInfo.InvariantCulture, TAKEN_OUT, now);
    }

    /// <summary>The record that the paragraph was taken out of the set; null when it was not.</summary>
    private static ReportProposalItem? Marker(ReportProposalSet set, string paragraphId)
    {
        return set.Items.FirstOrDefault(existing => existing.Kind == ReportProposalItemKind.RemovedParagraph && existing.TargetId == paragraphId);
    }

    private static bool IsReportsText(string newText, ReportParagraph paragraph)
    {
        return string.Equals(newText, paragraph.Content, StringComparison.Ordinal)
            || string.Equals(ReportHtml.Clean(newText), paragraph.Content, StringComparison.Ordinal);
    }

    /// <summary>Proposal-mode HTML, only the paragraph's own markers, and sources in the text.</summary>
    private static Error? CheckText(ProposeParagraphEditCommand request, ReportParagraph paragraph)
    {
        IReadOnlyList<ReportHtmlProblem> problems = ReportHtml.Problems(request.NewText, paragraph.Content);
        if (problems.Count > 0)
        {
            return ReportProposalErrors.Html(problems);
        }

        if (FactTagRegex().Count(request.NewText) != CitationMarkers.ExactCount(request.NewText))
        {
            return ReportProposalErrors.MarkerNotExact;
        }

        HashSet<string> cited = [.. paragraph.Citations.Select(static citation => citation.Id)];
        if (CitationMarkers.IdsIn(request.NewText).FirstOrDefault(id => !cited.Contains(id)) is string unknown)
        {
            return ReportProposalErrors.CitationNotFound(unknown);
        }

        IReadOnlyList<ProposedFigureSource> sources = request.Sources ?? [];
        for (int index = 0; index < sources.Count; index++)
        {
            if (!request.NewText.Contains(sources[index].Figure, StringComparison.Ordinal))
            {
                return ReportProposalErrors.SourceNotInText(index);
            }
        }

        return null;
    }

    /// <summary>
    /// Each source from a document names a document the report's reader sees (hidden ones are left
    /// out) and a page of its file.
    /// </summary>
    private async Task<Error?> CheckDocumentSourcesAsync(ProposeParagraphEditCommand request, CancellationToken cancellationToken)
    {
        IReadOnlyList<ProposedFigureSource> sources = request.Sources ?? [];
        HashSet<string> named = [.. sources.Where(static source => source.From == ReportAgentTools.FROM_DOCUMENT).Select(static source => source.Document!)];
        if (named.Count == 0)
        {
            return null;
        }

        List<RunDocument> documents = await _documents.ReportDocumentsAsync(
            request.OrganizationId, request.ExecutionId, document => named.Contains(document.Name), cancellationToken) ?? [];
        for (int index = 0; index < sources.Count; index++)
        {
            ProposedFigureSource source = sources[index];
            if (source.From == ReportAgentTools.FROM_DOCUMENT
                && !documents.Any(document => document.Name == source.Document && document.Pages.Any(page => page.FilePage == source.Page)))
            {
                return ReportProposalErrors.SourceNotFound(index);
            }
        }

        return null;
    }

    private static string ArgumentsSha256(ProposeParagraphEditCommand request)
    {
        return JsonSerializer.Serialize(
            new { request.ParagraphId, request.BaseSha256, request.NewText, request.Explanation, Sources = request.Sources ?? [] },
            _json).GetSha256HashLowercase();
    }

    /// <summary>The start of a fact tag in any case, followed by what a browser reads as the end of its name.</summary>
    [GeneratedRegex(@"<fact(?=[\s/>])", RegexOptions.IgnoreCase)]
    private static partial Regex FactTagRegex();
}
