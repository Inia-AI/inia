using ErrorOr;
using IniaAi.Application.ReportAgent;
using IniaAi.Domain.Entities.Citations;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Enums;
using IniaAi.Domain.UserData.Interfaces;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Testing.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace IniaAi.Application.UnitTests.ReportAgent;

public sealed class ReportParagraphWriterTests : IDisposable
{
    private const string EXECUTION_ID = "exec-1";
    private const string ORG_ID = "org-1";
    private const string ANALYST = "analyst-1";
    private const string OLD_CONTENT = "Revenue was <fact id=\"c0\">$5M</fact> and margin <fact id=\"c1\">12%</fact>.";

    private readonly Microsoft.Extensions.DependencyInjection.ServiceProvider _services;
    private readonly UserDataDbContext _context;
    private readonly ReportParagraphWriter _writer;
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    public ReportParagraphWriterTests()
    {
        var services = new ServiceCollection();
        _ = services.AddSqliteTestDatabaseServices();
        _services = services.BuildServiceProvider();
        _context = _services.GetRequiredService<UserDataDbContext>();
        _writer = new ReportParagraphWriter(_services.GetRequiredService<IUserDataUnitOfWork>(), NullLogger<ReportParagraphWriter>.Instance);
    }

    [Fact]
    public void BaseOf_IsTheSha256OfTheContentInLowercaseHex()
    {
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", ReportParagraphWriter.BaseOf("abc"));
        Assert.Equal(ReportParagraphWriter.BaseOf(string.Empty), ReportParagraphWriter.BaseOf(null));
    }

    [Fact]
    public async Task AHandEdit_WritesTheContentAndOneRevision()
    {
        ReportSection section = await SeedAsync();
        ReportParagraph paragraph = section.Paragraphs.First();

        ErrorOr<Success> result = await _writer.EditAsync(
            Target(paragraph),
            new ParagraphEdit(null, null, null, "Revenue was <fact id=\"c0\">$5M</fact>.", ReportParagraphWriter.BaseOf(OLD_CONTENT), ReportParagraphRevisionOrigin.Hand),
            _ct);

        Assert.False(result.IsError);
        ReportParagraph stored = await ReloadAsync(paragraph.Id);
        Assert.Equal("Revenue was <fact id=\"c0\">$5M</fact>.", stored.Content);
        Assert.Equal(ANALYST, stored.UpdatedByUserId);
        ReportParagraphRevision revision = Assert.Single(await RevisionsAsync(paragraph.Id));
        Assert.Equal(ReportParagraphRevisionOrigin.Hand, revision.Origin);
        Assert.Equal(OLD_CONTENT, revision.OldContent);
        Assert.Equal(stored.Content, revision.NewContent);
        Assert.Equal(ANALYST, revision.UserId);
        Assert.Equal(ORG_ID, revision.OrganizationId);
        Assert.Equal(EXECUTION_ID, revision.WorkflowExecutionId);
    }

    [Fact]
    public async Task AStaleBase_IsRefusedAndWritesNothing()
    {
        ReportSection section = await SeedAsync();
        ReportParagraph paragraph = section.Paragraphs.First();

        ErrorOr<Success> result = await _writer.EditAsync(
            Target(paragraph),
            new ParagraphEdit(null, null, null, "Mine", ReportParagraphWriter.BaseOf("what I saw earlier"), ReportParagraphRevisionOrigin.Hand),
            _ct);

        Assert.True(result.IsError);
        Assert.Equal(ErrorType.Conflict, result.FirstError.Type);
        Assert.Equal(ReportParagraphWriter.CHANGED_CODE, result.FirstError.Code);
        Assert.Equal(ReportParagraphWriter.BaseOf(OLD_CONTENT), result.FirstError.Metadata![ReportParagraphWriter.BASE_METADATA_KEY]);
        Assert.Equal(OLD_CONTENT, (await ReloadAsync(paragraph.Id)).Content);
        Assert.Empty(await RevisionsAsync(paragraph.Id));
    }

    [Fact]
    public async Task TheSecondOfTwoEditsFromTheSameBase_IsRefused()
    {
        ReportSection section = await SeedAsync();
        ReportParagraph paragraph = section.Paragraphs.First();
        string seen = ReportParagraphWriter.BaseOf(OLD_CONTENT);

        ErrorOr<Success> first = await _writer.EditAsync(Target(paragraph), new ParagraphEdit(null, null, null, "First window", seen, ReportParagraphRevisionOrigin.Hand), _ct);
        _context.ChangeTracker.Clear();
        ErrorOr<Success> second = await _writer.EditAsync(Target(paragraph), new ParagraphEdit(null, null, null, "Second window", seen, ReportParagraphRevisionOrigin.Hand), _ct);

        Assert.False(first.IsError);
        Assert.Equal(ErrorType.Conflict, second.FirstError.Type);
        Assert.Equal("First window", (await ReloadAsync(paragraph.Id)).Content);
        _ = Assert.Single(await RevisionsAsync(paragraph.Id));
    }

    [Fact]
    public async Task AnEditWithNoBase_IsWrittenAndRecorded()
    {
        ReportSection section = await SeedAsync();
        ReportParagraph paragraph = section.Paragraphs.First();

        ErrorOr<Success> result = await _writer.EditAsync(Target(paragraph), new ParagraphEdit(null, null, null, "Plain", null, ReportParagraphRevisionOrigin.Hand), _ct);

        Assert.False(result.IsError);
        Assert.Equal("Plain", (await ReloadAsync(paragraph.Id)).Content);
        _ = Assert.Single(await RevisionsAsync(paragraph.Id));
    }

    [Fact]
    public async Task AHeadingEdit_IsRecordedWithTheOldAndNewSubtitle()
    {
        ReportSection section = await SeedAsync();
        ReportParagraph paragraph = section.Paragraphs.First();

        ErrorOr<Success> result = await _writer.EditAsync(
            Target(paragraph),
            new ParagraphEdit(null, "Capital", null, null, ReportParagraphWriter.BaseOf(OLD_CONTENT), ReportParagraphRevisionOrigin.Hand),
            _ct);

        Assert.False(result.IsError);
        ReportParagraphRevision revision = Assert.Single(await RevisionsAsync(paragraph.Id));
        Assert.Equal("Funding", revision.OldSubtitle);
        Assert.Equal("Capital", revision.NewSubtitle);
        Assert.Equal(OLD_CONTENT, revision.NewContent);
    }

    [Fact]
    public async Task ACitationWhoseMarkerLeftTheText_IsDropped_AndABroadCitationStays()
    {
        ReportSection section = await SeedAsync();
        ReportParagraph paragraph = section.Paragraphs.First();

        _ = await _writer.EditAsync(
            Target(paragraph),
            new ParagraphEdit(null, null, null, "Revenue was <fact id=\"c0\">$5M</fact>.", null, ReportParagraphRevisionOrigin.Hand),
            _ct);

        Assert.Equal(["c0", "broad"], (await ReloadAsync(paragraph.Id)).Citations.Select(citation => citation.Id));
    }

    [Fact]
    public async Task AnEdit_WritesAScriptAsText_AndDropsARemoteImage()
    {
        ReportSection section = await SeedAsync();
        ReportParagraph paragraph = section.Paragraphs.First();

        _ = await _writer.EditAsync(
            Target(paragraph),
            new ParagraphEdit(null, null, null, "<p>Hi<script>x()</script><img src=\"https://tracker.example/a.gif\"></p>", null, ReportParagraphRevisionOrigin.Hand),
            _ct);

        string stored = (await ReloadAsync(paragraph.Id)).Content!;
        Assert.DoesNotContain("<script", stored);
        Assert.Contains("&lt;script&gt;x()&lt;/script&gt;", stored);
        Assert.DoesNotContain("tracker.example", stored);
        Assert.Contains("Hi", stored);
    }

    [Fact]
    public async Task ADelete_WritesADeleteRevisionThenDeletesSoftly()
    {
        ReportSection section = await SeedAsync();
        ReportParagraph paragraph = section.Paragraphs.First();

        ErrorOr<Success> result = await _writer.DeleteAsync(Target(paragraph), ReportParagraphWriter.BaseOf(OLD_CONTENT), _ct);

        Assert.False(result.IsError);
        ReportParagraph deleted = await _context.ReportParagraphs.IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.Id == paragraph.Id, _ct);
        Assert.True(deleted.IsDeleted);
        Assert.Equal(ANALYST, deleted.DeletedByUserId);
        ReportParagraphRevision revision = Assert.Single(await RevisionsAsync(paragraph.Id));
        Assert.Equal(ReportParagraphRevisionOrigin.Delete, revision.Origin);
        Assert.Equal(OLD_CONTENT, revision.OldContent);
        Assert.Null(revision.NewContent);
    }

    [Fact]
    public async Task ADeleteFromAStaleBase_KeepsTheParagraph()
    {
        ReportSection section = await SeedAsync();
        ReportParagraph paragraph = section.Paragraphs.First();

        ErrorOr<Success> result = await _writer.DeleteAsync(Target(paragraph), ReportParagraphWriter.BaseOf("older"), _ct);

        Assert.Equal(ErrorType.Conflict, result.FirstError.Type);
        Assert.False((await ReloadAsync(paragraph.Id)).IsDeleted);
        Assert.Empty(await RevisionsAsync(paragraph.Id));
    }

    [Fact]
    public async Task ASectionDelete_WritesADeleteRevisionForEachParagraph_AndDeletesTheSectionSoftly()
    {
        ReportSection section = await SeedAsync();

        ErrorOr<Success> result = await _writer.DeleteSectionAsync(ORG_ID, EXECUTION_ID, section.Id, ANALYST, _ct);

        Assert.False(result.IsError);
        List<ReportParagraphRevision> revisions = await _context.ReportParagraphRevisions.AsNoTracking().ToListAsync(_ct);
        Assert.Equal(2, revisions.Count);
        Assert.All(revisions, revision => Assert.Equal(ReportParagraphRevisionOrigin.Delete, revision.Origin));
        Assert.True((await _context.ReportSections.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.Id == section.Id, _ct)).IsDeleted);
    }

    [Fact]
    public async Task AnEditCheckedAgainstARowChangedBehindATrackedStaleCopy_IsRefused()
    {
        ReportSection section = await SeedAsync();
        ReportParagraph paragraph = section.Paragraphs.First();
        _ = await _context.ReportParagraphs.SingleAsync(p => p.Id == paragraph.Id, _ct);
        _ = await _context.ReportParagraphs
            .Where(p => p.Id == paragraph.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.Content, OLD_CONTENT.ToUpperInvariant() + " "), _ct);

        ErrorOr<Success> result = await _writer.EditAsync(
            Target(paragraph),
            new ParagraphEdit(null, null, null, "Mine", ReportParagraphWriter.BaseOf(OLD_CONTENT), ReportParagraphRevisionOrigin.Hand),
            _ct);

        Assert.Equal(ReportParagraphWriter.CHANGED_CODE, result.FirstError.Code);
        Assert.Equal(OLD_CONTENT.ToUpperInvariant() + " ", (await ReloadAsync(paragraph.Id)).Content);
        Assert.Empty(await RevisionsAsync(paragraph.Id));
    }

    [Fact]
    public async Task AnEditOfAParagraphRemovedElsewhere_SaysSo()
    {
        ReportSection section = await SeedAsync();
        ReportParagraph paragraph = section.Paragraphs.First();
        _ = await _writer.DeleteAsync(Target(paragraph), null, _ct);
        _context.ChangeTracker.Clear();

        ErrorOr<Success> result = await _writer.EditAsync(
            Target(paragraph),
            new ParagraphEdit(null, null, null, "Mine", ReportParagraphWriter.BaseOf(OLD_CONTENT), ReportParagraphRevisionOrigin.Hand),
            _ct);

        Assert.Equal(ErrorType.NotFound, result.FirstError.Type);
        Assert.Equal(ReportParagraphWriter.REMOVED_CODE, result.FirstError.Code);
        Assert.Equal(
            "This paragraph was removed, so your edit was not saved. Copy your text before you close the editor.",
            result.FirstError.Description);
    }

    [Fact]
    public async Task AnEditNestedTooDeep_IsRefusedBeforeItIsRead()
    {
        ReportSection section = await SeedAsync();
        string nested = string.Concat(Enumerable.Repeat("<div>", 100_000)) + "x";

        ErrorOr<Success> result = await _writer.EditAsync(
            Target(section.Paragraphs.First()),
            new ParagraphEdit(null, null, null, nested, null, ReportParagraphRevisionOrigin.Hand),
            _ct);

        Assert.Equal(ReportParagraphWriter.TOO_DEEP_CODE, result.FirstError.Code);
    }

    [Theory]
    [InlineData("<div/>", 20_000)]
    [InlineData("<div></span>", 20_000)]
    public async Task AnEditWhoseTagsABrowserKeepsOpenPastTheCap_IsRefused(string repeated, int times)
    {
        ReportSection section = await SeedAsync();

        ErrorOr<Success> result = await _writer.EditAsync(
            Target(section.Paragraphs.First()),
            new ParagraphEdit(null, null, null, string.Concat(Enumerable.Repeat(repeated, times)) + "x", null, ReportParagraphRevisionOrigin.Hand),
            _ct);

        Assert.Equal(ReportParagraphWriter.TOO_DEEP_CODE, result.FirstError.Code);
    }

    [Fact]
    public async Task AnEditWithManyPlaceholders_IsWrittenAsText()
    {
        ReportSection section = await SeedAsync();
        string placeholders = string.Concat(Enumerable.Repeat("<N/A> ", ReportHtml.MAX_NESTING + 1));

        ErrorOr<Success> result = await _writer.EditAsync(
            Target(section.Paragraphs.First()),
            new ParagraphEdit(null, null, null, placeholders, null, ReportParagraphRevisionOrigin.Hand),
            _ct);

        Assert.False(result.IsError);
        Assert.Equal(placeholders.Replace("<N/A>", "&lt;N/A&gt;", StringComparison.Ordinal), (await ReloadAsync(section.Paragraphs.First().Id)).Content);
    }

    [Fact]
    public async Task AParagraphInARemovedSection_IsNotFound()
    {
        ReportSection section = await SeedAsync();
        _ = await _context.ReportSections
            .Where(s => s.Id == section.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.IsDeleted, true), _ct);

        ErrorOr<Success> result = await _writer.EditAsync(
            Target(section.Paragraphs.First()),
            new ParagraphEdit(null, null, null, "Mine", null, ReportParagraphRevisionOrigin.Hand),
            _ct);

        Assert.Equal(ErrorType.NotFound, result.FirstError.Type);
        Assert.NotEqual(ReportParagraphWriter.REMOVED_CODE, result.FirstError.Code);
    }

    [Fact]
    public async Task AnEditOverTheLengthCap_IsRefused()
    {
        ReportSection section = await SeedAsync();

        ErrorOr<Success> result = await _writer.EditAsync(
            Target(section.Paragraphs.First()),
            new ParagraphEdit(null, null, null, new string('a', ReportHtml.MAX_LENGTH + 1), null, ReportParagraphRevisionOrigin.Hand),
            _ct);

        Assert.Equal(ReportParagraphWriter.TOO_LONG_CODE, result.FirstError.Code);
    }

    [Fact]
    public async Task AnUnknownParagraph_IsNotFound()
    {
        _ = await SeedAsync();

        ErrorOr<Success> result = await _writer.EditAsync(
            new ParagraphTarget("another-org", EXECUTION_ID, "missing", ANALYST),
            new ParagraphEdit(null, null, null, "x", null, ReportParagraphRevisionOrigin.Hand),
            _ct);

        Assert.Equal(ErrorType.NotFound, result.FirstError.Type);
    }

    public void Dispose()
    {
        _context.Dispose();
        _services.Dispose();
    }

    private static ParagraphTarget Target(ReportParagraph paragraph)
    {
        return new ParagraphTarget(ORG_ID, EXECUTION_ID, paragraph.Id, ANALYST);
    }

    private async Task<ReportParagraph> ReloadAsync(string id)
    {
        _context.ChangeTracker.Clear();
        return await _context.ReportParagraphs.IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.Id == id, _ct);
    }

    private Task<List<ReportParagraphRevision>> RevisionsAsync(string paragraphId)
    {
        return _context.ReportParagraphRevisions.AsNoTracking().Where(r => r.ReportParagraphId == paragraphId).ToListAsync(_ct);
    }

    private async Task<ReportSection> SeedAsync()
    {
        var report = new WorkflowReport { WorkflowExecutionId = EXECUTION_ID, OrganizationId = ORG_ID, Title = "Report" };
        var section = new ReportSection { WorkflowReportId = report.Id, WorkflowReport = report, Title = "Section" };
        var cited = new ReportParagraph
        {
            SectionId = section.Id,
            Section = section,
            Order = 0,
            Subtitle = "Funding",
            Content = OLD_CONTENT,
            Citations =
            [
                new Citation { Id = "c0", IsNumerical = true },
                new Citation { Id = "c1", IsNumerical = true },
                new Citation { Id = "broad", IsNumerical = false },
            ],
        };
        var other = new ReportParagraph { SectionId = section.Id, Section = section, Order = 1, Content = "Other" };
        section.Paragraphs.Add(cited);
        section.Paragraphs.Add(other);
        report.Sections.Add(section);
        _ = _context.WorkflowExecutions.Add(new WorkflowExecution { Id = EXECUTION_ID, OrganizationId = ORG_ID, Title = "Run" });
        _ = _context.WorkflowReports.Add(report);
        _ = await _context.SaveChangesAsync(_ct);
        _context.ChangeTracker.Clear();
        return section;
    }
}
