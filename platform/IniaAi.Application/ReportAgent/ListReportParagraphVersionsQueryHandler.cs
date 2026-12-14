using System.Text.Json;
using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.Application.Common.Interfaces.Services;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Specifications.WorkflowExecutions;
using IniaAi.Domain.UserData.Interfaces;
using IniaAi.WebApi.Contracts.Responses.WorkflowReports;
using Microsoft.EntityFrameworkCore;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// Reads a paragraph's versions from its revisions by <see cref="ParagraphVersions"/>, with the name
/// of who made each. Version 1 is the original text only when the paragraph was written after its
/// organization's first revision: every write since then is recorded, while an older paragraph may
/// carry a hand edit from before the writer kept revisions, so its version 1 is the earliest kept text.
/// </summary>
public sealed class ListReportParagraphVersionsQueryHandler : IRequestHandler<ListReportParagraphVersionsQuery, ErrorOr<List<ReportParagraphVersionDto>>>
{
    public const string ORIGINAL = "original";
    public const string EARLIEST = "earliest";

    private readonly IUserDataUnitOfWork _userData;
    private readonly IUserDisplayNameResolver _names;

    public ListReportParagraphVersionsQueryHandler(IUserDataUnitOfWork userData, IUserDisplayNameResolver names)
    {
        _userData = userData;
        _names = names;
    }

    public async Task<ErrorOr<List<ReportParagraphVersionDto>>> Handle(ListReportParagraphVersionsQuery request, CancellationToken cancellationToken)
    {
        ReportParagraph? paragraph = await _userData.Repository<ReportParagraph>().GetFirstOrDefaultAsync(
            new ReportParagraphByIdSpec(request.ParagraphId, request.ExecutionId, request.OrganizationId),
            cancellationToken);
        if (paragraph is null)
        {
            return ReportParagraphWriter.NotFound;
        }

        IQueryable<ReportParagraphRevision> rows = _userData.Repository<ReportParagraphRevision>().GetAll();
        List<ReportParagraphRevision> revisions = await ParagraphVersions.RevisionsOfAsync(rows, request.OrganizationId, request.ExecutionId, paragraph.Id, cancellationToken);
        DateTime? revisionsBegan = await rows
            .Where(row => row.OrganizationId == request.OrganizationId)
            .MinAsync(static row => (DateTime?)row.CreatedAt, cancellationToken);
        string first = revisionsBegan is DateTime began && paragraph.CreatedAt >= began ? ORIGINAL : EARLIEST;

        List<ParagraphVersion> versions = ParagraphVersions.Of(paragraph.Content, revisions);
        IReadOnlyDictionary<string, string> names = await _names.ResolveAsync(
            [.. versions.Select(static version => version.WrittenBy?.UserId).OfType<string>()],
            cancellationToken);

        return versions
            .AsEnumerable()
            .Reverse()
            .Select(version => new ReportParagraphVersionDto
            {
                Number = version.Number,
                Kind = version.WrittenBy is null ? first : JsonNamingPolicy.CamelCase.ConvertName(version.WrittenBy.Origin.ToString()),
                By = version.WrittenBy is null ? null : names.GetValueOrDefault(version.WrittenBy.UserId),
                At = version.WrittenBy?.CreatedAt ?? paragraph.CreatedAt,
                Content = version.Content,
                Request = version.WrittenBy?.Request,
                RestoredVersion = version.WrittenBy?.RestoredVersion,
                FigureNotice = version.WrittenBy?.FigureNotice,
                Current = version.Number == versions.Count,
            })
            .ToList();
    }
}
