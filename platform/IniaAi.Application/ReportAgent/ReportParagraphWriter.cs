using ErrorOr;
using IniaAi.Common;
using IniaAi.Domain.Entities.Citations;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Enums;
using IniaAi.Domain.Specifications.WorkflowExecutions;
using IniaAi.Common.Text;
using IniaAi.Domain.UserData.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// The one writer of a report paragraph: a hand edit, a paragraph or section delete, and Inia's
/// Accept and Restore all write through it. Each write runs in one transaction: it locks the
/// paragraph's row by id, reads the row again, and refuses when the paragraph is gone or, for a
/// write that names a base, when the content read no longer hashes to it. It then cleans the text
/// by <see cref="ReportHtml.Clean"/>, drops a numerical citation whose marker left the text, and
/// appends a <see cref="ReportParagraphRevision"/> built from the row it read.
/// </summary>
public sealed class ReportParagraphWriter
{
    public const string CHANGED_CODE = "ReportParagraph.Changed";
    public const string REMOVED_CODE = "ReportParagraph.Removed";
    public const string TOO_LONG_CODE = "ReportParagraph.TooLong";
    public const string TOO_DEEP_CODE = "ReportParagraph.TooDeep";

    /// <summary>The key of the paragraph's current base in a refusal's metadata, so a client can take it.</summary>
    public const string BASE_METADATA_KEY = "baseSha256";

    private readonly IUserDataUnitOfWork _userData;
    private readonly ILogger<ReportParagraphWriter> _logger;

    public ReportParagraphWriter(IUserDataUnitOfWork userData, ILogger<ReportParagraphWriter> logger)
    {
        _userData = userData;
        _logger = logger;
    }

    private static Error NotFound => Error.NotFound(
        description: "This paragraph was not found in the report. Open the report again to see its paragraphs.");

    private static Error SectionNotFound => Error.NotFound(
        description: "This section was not found in the report. Open the report again to see its sections.");

    private static Error EditChanged(string currentBase)
    {
        return Error.Conflict(
            CHANGED_CODE,
            "This paragraph changed after you opened it, so your edit was not saved. Save again to replace the newer text, or cancel to read it first.",
            new Dictionary<string, object> { [BASE_METADATA_KEY] = currentBase });
    }

    private static Error RemoveChanged => Error.Conflict(
        CHANGED_CODE,
        "This paragraph changed after you opened it, so it was not removed. Read the newer text, then remove it again if you still want to.");

    private static Error EditRemoved => Error.NotFound(
        REMOVED_CODE,
        "This paragraph was removed, so your edit was not saved. Copy your text before you close the editor.");

    private static Error AlreadyRemoved => Error.NotFound(
        REMOVED_CODE,
        "This paragraph was already removed. Open the report again to see its paragraphs.");

    private static Error TooLong => Error.Validation(
        TOO_LONG_CODE,
        $"The text is longer than {ReportHtml.MAX_LENGTH:N0} characters, so it was not saved. Shorten it, then save again.");

    private static Error TooDeep => Error.Validation(
        TOO_DEEP_CODE,
        $"The text has tags nested more than {ReportHtml.MAX_NESTING} deep, so it was not saved. Remove some of the nesting, then save again.");

    /// <summary>The base of a paragraph: the SHA-256 of its content in UTF-8, as lowercase hex.</summary>
    public static string BaseOf(string? content)
    {
        return (content ?? string.Empty).GetSha256HashLowercase();
    }

    /// <summary>Writes the fields of <paramref name="edit"/> that are set, and records the write.</summary>
    public async Task<ErrorOr<Success>> EditAsync(ParagraphTarget target, ParagraphEdit edit, CancellationToken cancellationToken)
    {
        string?[] texts = [edit.Title, edit.Subtitle, edit.Content];
        if (texts.Any(static text => text?.Length > ReportHtml.MAX_LENGTH))
        {
            return Logged(TooLong, target);
        }

        if (texts.Any(static text => text is not null && ReportHtml.NestingDepth(text) > ReportHtml.MAX_NESTING))
        {
            return Logged(TooDeep, target);
        }

        string? title = edit.Title is null ? null : ReportHtml.Clean(edit.Title);
        string? subtitle = edit.Subtitle is null ? null : ReportHtml.Clean(edit.Subtitle);
        string? content = edit.Content is null ? null : ReportHtml.Clean(edit.Content);

        ReportParagraph? paragraph = await FindAsync(target, cancellationToken);
        if (paragraph is null)
        {
            return Logged(NotFound, target);
        }

        return Logged(await WriteAsync(paragraph, edit.BaseSha256, EditChanged, EditRemoved, () =>
        {
            ReportParagraphRevision revision = NewRevision(paragraph, target, edit.Origin);
            if (title is not null)
            {
                paragraph.Title = title;
            }

            if (subtitle is not null)
            {
                paragraph.Subtitle = subtitle;
            }

            if (edit.Confidence.HasValue)
            {
                paragraph.Confidence = edit.Confidence.Value;
            }

            if (content is not null)
            {
                paragraph.Content = content;
                paragraph.Citations = CitationMarkers.KeepShownIn(paragraph.Citations, content);
            }

            paragraph.UpdatedAt = DateTime.UtcNow;
            paragraph.UpdatedByUserId = target.UserId;
            revision.NewTitle = paragraph.Title;
            revision.NewSubtitle = paragraph.Subtitle;
            revision.NewContent = paragraph.Content;
            _userData.Repository<ReportParagraphRevision>().Add(revision);
        }, cancellationToken), target);
    }

    /// <summary>Records the delete of the paragraph, then deletes it softly.</summary>
    public async Task<ErrorOr<Success>> DeleteAsync(ParagraphTarget target, string? baseSha256, CancellationToken cancellationToken)
    {
        ReportParagraph? paragraph = await FindAsync(target, cancellationToken);
        if (paragraph is null)
        {
            return Logged(NotFound, target);
        }

        return Logged(await WriteAsync(paragraph, baseSha256, _ => RemoveChanged, AlreadyRemoved, () => Delete(paragraph, target), cancellationToken), target);
    }

    /// <summary>
    /// Deletes a section softly with every paragraph in it, recording each paragraph's delete, under
    /// the same row locks as a paragraph write.
    /// </summary>
    public async Task<ErrorOr<Success>> DeleteSectionAsync(string organizationId, string workflowExecutionId, string sectionId, string userId, CancellationToken cancellationToken)
    {
        ReportSection? found = await _userData.Repository<ReportSection>()
            .GetFirstOrDefaultAsync(new ReportSectionByIdSpec(sectionId, workflowExecutionId, organizationId), cancellationToken);
        if (found is null)
        {
            _logger.LogInformation("ReportSection {SectionId} of execution {ExecutionId} not deleted: not found", LogSanitizer.ForLog(sectionId), LogSanitizer.ForLog(workflowExecutionId));
            return SectionNotFound;
        }

        return await _userData.InTransactionAsync<ErrorOr<Success>>(
            async token =>
            {
                _ = await LockAsync(_userData.Repository<ReportParagraph>().GetAll().Where(row => row.SectionId == sectionId), token);
                foreach (ReportParagraph paragraph in found.Paragraphs.ToList())
                {
                    if (await _userData.ReloadAsync(paragraph) && !paragraph.IsDeleted)
                    {
                        Delete(paragraph, new ParagraphTarget(organizationId, workflowExecutionId, paragraph.Id, userId));
                    }
                }

                found.DeletedByUserId = userId;
                _userData.Repository<ReportSection>().Remove(found);
                _ = await _userData.CompleteAsync(token);
                return Result.Success;
            },
            static outcome => !outcome.IsError,
            cancellationToken);
    }

    private void Delete(ReportParagraph paragraph, ParagraphTarget target)
    {
        _userData.Repository<ReportParagraphRevision>().Add(NewRevision(paragraph, target, ReportParagraphRevisionOrigin.Delete));
        paragraph.DeletedByUserId = target.UserId;
        _userData.Repository<ReportParagraph>().Remove(paragraph);
    }

    /// <summary>The paragraph, removed ones included, so a write to a removed paragraph can say so.</summary>
    private Task<ReportParagraph?> FindAsync(ParagraphTarget target, CancellationToken cancellationToken)
    {
        return _userData.Repository<ReportParagraph>().GetFirstOrDefaultAsync(
            new ReportParagraphIncludingRemovedSpec(target.ParagraphId, target.WorkflowExecutionId, target.OrganizationId),
            cancellationToken);
    }

    private ErrorOr<Success> Logged(ErrorOr<Success> result, ParagraphTarget target)
    {
        if (result.IsError)
        {
            LogLevel level = result.FirstError.Type is ErrorType.Conflict or ErrorType.NotFound ? LogLevel.Information : LogLevel.Warning;
            _logger.Log(
                level,
                "ReportParagraph {ParagraphId} of execution {ExecutionId} not written: {ErrorCode}",
                LogSanitizer.ForLog(target.ParagraphId),
                LogSanitizer.ForLog(target.WorkflowExecutionId),
                result.FirstError.Code);
        }

        return result;
    }

    /// <summary>
    /// Runs <paramref name="write"/> and saves it in one transaction, after locking the paragraph's
    /// row and reading it again: a second writer waits for the first, then reads the first's text.
    /// The revision is built inside, from the row read, so a retried attempt records the right text.
    /// </summary>
    private Task<ErrorOr<Success>> WriteAsync(
        ReportParagraph paragraph,
        string? baseSha256,
        Func<string, Error> changed,
        Error removed,
        Action write,
        CancellationToken cancellationToken)
    {
        string id = paragraph.Id;
        return _userData.InTransactionAsync<ErrorOr<Success>>(
            async token =>
            {
                int locked = await LockAsync(_userData.Repository<ReportParagraph>().GetAll().Where(row => row.Id == id), token);
                if (locked == 0 || !await _userData.ReloadAsync(paragraph) || paragraph.IsDeleted)
                {
                    return removed;
                }

                string currentBase = BaseOf(paragraph.Content);
                if (baseSha256 is not null && !string.Equals(baseSha256, currentBase, StringComparison.OrdinalIgnoreCase))
                {
                    return changed(currentBase);
                }

                write();
                _ = await _userData.CompleteAsync(token);
                return Result.Success;
            },
            static outcome => !outcome.IsError,
            cancellationToken);
    }

    /// <summary>Takes the write lock on the rows with an update that changes nothing.</summary>
    private static Task<int> LockAsync(IQueryable<ReportParagraph> rows, CancellationToken cancellationToken)
    {
        return rows.ExecuteUpdateAsync(set => set.SetProperty(row => row.UpdatedAt, row => row.UpdatedAt), cancellationToken);
    }

    private static ReportParagraphRevision NewRevision(ReportParagraph paragraph, ParagraphTarget target, ReportParagraphRevisionOrigin origin)
    {
        return new ReportParagraphRevision
        {
            OrganizationId = target.OrganizationId,
            WorkflowExecutionId = target.WorkflowExecutionId,
            ReportParagraphId = paragraph.Id,
            Origin = origin,
            UserId = target.UserId,
            OldTitle = paragraph.Title,
            OldSubtitle = paragraph.Subtitle,
            OldContent = paragraph.Content,
        };
    }
}

/// <summary>The paragraph a write is for, within its run and organization, and the user who writes.</summary>
public sealed record ParagraphTarget(string OrganizationId, string WorkflowExecutionId, string ParagraphId, string UserId);

/// <summary>
/// The fields a write sets; a null field stays as it is. <see cref="BaseSha256"/> is the base the
/// writer saw, or null to write without the check.
/// </summary>
public sealed record ParagraphEdit(
    string? Title,
    string? Subtitle,
    double? Confidence,
    string? Content,
    string? BaseSha256,
    ReportParagraphRevisionOrigin Origin);
