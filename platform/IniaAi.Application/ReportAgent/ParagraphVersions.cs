using IniaAi.Domain.Entities.Citations;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace IniaAi.Application.ReportAgent;

/// <summary>One version of a paragraph's text, and the revision that wrote it; null for version 1.</summary>
public sealed record ParagraphVersion(int Number, string Content, ReportParagraphRevision? WrittenBy);

/// <summary>
/// The versions of a paragraph's text, read from its revisions. Version 1 is the text before the
/// first revision, and each revision that changed the text adds the next version, so a number never
/// moves: revisions are only ever appended. A heading edit and a delete change no text and add none.
/// </summary>
public static class ParagraphVersions
{
    /// <summary>
    /// The paragraph's revisions in its run and organization, oldest first, with only the columns
    /// the versions, their History and a restore read.
    /// </summary>
    public static Task<List<ReportParagraphRevision>> RevisionsOfAsync(
        IQueryable<ReportParagraphRevision> rows,
        string organizationId,
        string workflowExecutionId,
        string paragraphId,
        CancellationToken cancellationToken)
    {
        return rows
            .AsNoTracking()
            .Where(row => row.OrganizationId == organizationId
                && row.WorkflowExecutionId == workflowExecutionId
                && row.ReportParagraphId == paragraphId)
            .OrderBy(static row => row.CreatedAt)
            .Select(static row => new ReportParagraphRevision
            {
                Id = row.Id,
                Origin = row.Origin,
                UserId = row.UserId,
                OldContent = row.OldContent,
                NewContent = row.NewContent,
                Request = row.Request,
                RestoredVersion = row.RestoredVersion,
                FigureNotice = row.FigureNotice,
                DroppedCitations = row.DroppedCitations,
                CreatedAt = row.CreatedAt,
            })
            .ToListAsync(cancellationToken);
    }

    /// <summary>Every version, oldest first, of a paragraph whose text is now <paramref name="currentContent"/>.</summary>
    public static List<ParagraphVersion> Of(string? currentContent, IEnumerable<ReportParagraphRevision> revisionsOldestFirst)
    {
        List<ReportParagraphRevision> writes = [.. revisionsOldestFirst.Where(static revision =>
            revision.Origin != ReportParagraphRevisionOrigin.Delete
            && !string.Equals(revision.OldContent, revision.NewContent, StringComparison.Ordinal))];
        List<ParagraphVersion> versions = [new(1, (writes.Count > 0 ? writes[0].OldContent : currentContent) ?? string.Empty, null)];
        versions.AddRange(writes.Select(static (write, index) => new ParagraphVersion(index + 2, write.NewContent ?? string.Empty, write)));
        return versions;
    }

    /// <summary>The citations the revisions dropped, the most recently dropped first.</summary>
    public static IEnumerable<Citation> DroppedCitations(IEnumerable<ReportParagraphRevision> revisionsOldestFirst)
    {
        return revisionsOldestFirst.Reverse().SelectMany(static revision => revision.DroppedCitations);
    }
}
