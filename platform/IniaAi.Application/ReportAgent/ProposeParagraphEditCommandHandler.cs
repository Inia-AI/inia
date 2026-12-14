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
/// item's text and keeps its first base and before text; the same call twice writes nothing. Calls of one turn that write at the same moment can collide on the set's or
/// the item's unique index: each tries again, and one still colliding after
/// <see cref="ATTEMPTS"/> tries gets <see cref="ReportProposalErrors.Busy"/>.
/// </summary>
public sealed partial class ProposeParagraphEditCommandHandler
    : IRequestHandler<ProposeParagraphEditCommand, ErrorOr<ProposeParagraphEditResult>>
{
    private const string RECORDED = "OK: recorded. The draft now changes {0}. A later call for this paragraph replaces this proposal.";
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
        AgentConversationTurn? turn = await TurnAsync(request, cancellationToken);
        if (turn is null || !turn.Status.IsInFlight() || turn.StopRequestedAt is not null)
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

        if (CheckText(request, paragraph) is Error text)
        {
            return text;
        }

        if (await CheckDocumentSourcesAsync(request, cancellationToken) is Error source)
        {
            return source;
        }

        ErrorOr<ReportProposalSet> found = await SetAsync(request, turn, cancellationToken);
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

        ReportProposalItem item = earlier ?? NewItem(set, request.ParagraphId);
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

        int count = set.Items.Count(static existing => existing.Kind == ReportProposalItemKind.Paragraph);
        return new ProposeParagraphEditResult(
            set.Id, item.Id, string.Format(CultureInfo.InvariantCulture, RECORDED, ReportProposalSetViews.Summary(count)), arguments, repeated);
    }

    /// <summary>Proposal-mode HTML, only the paragraph's own markers, sources in the text, and a real change.</summary>
    private static Error? CheckText(ProposeParagraphEditCommand request, ReportParagraph paragraph)
    {
        IReadOnlyList<ReportHtmlProblem> problems = ReportHtml.Problems(request.NewText);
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

        bool unchanged = string.Equals(request.NewText, paragraph.Content, StringComparison.Ordinal)
            || string.Equals(ReportHtml.Clean(request.NewText), paragraph.Content, StringComparison.Ordinal);
        return unchanged ? ReportProposalErrors.NoChange : null;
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

    /// <summary>The turn, when it is one of this report's conversation in this organization.</summary>
    private Task<AgentConversationTurn?> TurnAsync(ProposeParagraphEditCommand request, CancellationToken cancellationToken)
    {
        return _userData.Repository<AgentConversationTurn>()
            .GetAll()
            .AsNoTracking()
            .Where(turn => turn.Id == request.TurnId
                && turn.Conversation != null
                && turn.Conversation.OrganizationId == request.OrganizationId
                && turn.Conversation.Purpose == ReportAgentConversation.PURPOSE
                && turn.Conversation.SubjectId == request.ExecutionId)
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <summary>
    /// The open set the turn's proposals join: the draft the message joined while it stays open,
    /// otherwise the turn's own, opened on its first proposal. A draft the analyst accepted, discarded
    /// or that went stale while the message ran is left as it is, and the message starts a new one.
    /// </summary>
    private async Task<ErrorOr<ReportProposalSet>> SetAsync(ProposeParagraphEditCommand request, AgentConversationTurn turn, CancellationToken cancellationToken)
    {
        string? joined = await _userData.Repository<ReportAgentTurn>()
            .GetAll()
            .AsNoTracking()
            .Where(row => row.TurnId == turn.Id)
            .Select(static row => row.ProposalSetId)
            .SingleOrDefaultAsync(cancellationToken);
        IQueryable<ReportProposalSet> sets = _userData.Repository<ReportProposalSet>()
            .GetAll()
            .Include(static row => row.Items)
            .Where(row => row.OrganizationId == request.OrganizationId && row.WorkflowExecutionId == request.ExecutionId);
        List<ReportProposalSet> found = await sets.Where(row => row.Id == joined || row.TurnId == turn.Id).ToListAsync(cancellationToken);
        ReportProposalSet? set = found.Find(row => row.Id == joined && row.State == ReportProposalSetState.Open)
            ?? found.Find(row => row.TurnId == turn.Id);
        if (set is null)
        {
            set = new ReportProposalSet
            {
                OrganizationId = request.OrganizationId,
                WorkflowExecutionId = request.ExecutionId,
                ConversationId = turn.ConversationId,
                TurnId = turn.Id,
            };
            _userData.Repository<ReportProposalSet>().Add(set);
        }

        return set is { State: ReportProposalSetState.Open } ? set : ReportProposalErrors.SetClosed;
    }

    private ReportProposalItem NewItem(ReportProposalSet set, string paragraphId)
    {
        var item = new ReportProposalItem { SetId = set.Id, Set = set, Kind = ReportProposalItemKind.Paragraph, TargetId = paragraphId };
        set.Items.Add(item);
        _userData.Repository<ReportProposalItem>().Add(item);
        return item;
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
