using ErrorOr;
using IniaAi.Application.ReportAgent;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Enums;
using IniaAi.Domain.Persistence.UserData.Repositories;
using IniaAi.Infrastructure.Persistence.UserData;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Infrastructure.Persistence.UserData.UnitOfWork;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace IniaAi.WebApi.IntegrationTests.Persistence;

/// <summary>
/// Two saves of one paragraph from the same base, sent at the same moment through two connections,
/// on a real PostgreSQL database: the row lock lets exactly one through, the other is refused as
/// changed, and exactly one revision is written. Skips without a reachable PostgreSQL.
/// </summary>
public class ReportParagraphWriterConcurrencyTests : IClassFixture<PostgresUserDataDatabaseFixture>
{
    private const string ORIGINAL = "<p>Liquidity is adequate.</p>";

    private readonly PostgresUserDataDatabaseFixture _fixture;

    public ReportParagraphWriterConcurrencyTests(PostgresUserDataDatabaseFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task TwoSavesFromTheSameBase_AtTheSameMoment_WriteOnceAndRecordOneRevision()
    {
        if (!_fixture.DatabaseAvailable)
        {
            Assert.Skip(CleanupServiceTestHarness.SKIP_REASON);
        }

        CancellationToken ct = TestContext.Current.CancellationToken;
        string organizationId = $"org-{Guid.NewGuid():N}"[..20];
        var execution = new WorkflowExecution { OrganizationId = organizationId, Title = "Concurrent saves" };
        var report = new WorkflowReport { OrganizationId = organizationId, WorkflowExecutionId = execution.Id, Title = "Report" };
        var section = new ReportSection { WorkflowReportId = report.Id, WorkflowReport = report, Title = "Liquidity" };
        var paragraph = new ReportParagraph { SectionId = section.Id, Section = section, Content = ORIGINAL };
        section.Paragraphs.Add(paragraph);
        report.Sections.Add(section);
        await using (UserDataDbContext setup = _fixture.CreateContext())
        {
            _ = setup.WorkflowExecutions.Add(execution);
            _ = setup.WorkflowReports.Add(report);
            _ = await setup.SaveChangesAsync(ct);
        }

        string seenBase = ReportParagraphWriter.BaseOf(ORIGINAL);
        ErrorOr<Success>[] results = await Task.WhenAll(
            SaveAsync(organizationId, execution.Id, paragraph.Id, "<p>Liquidity is strong.</p>", seenBase, ct),
            SaveAsync(organizationId, execution.Id, paragraph.Id, "<p>Liquidity is weak.</p>", seenBase, ct));

        Assert.Single(results, result => !result.IsError);
        Assert.Single(results, result => result.IsError && result.FirstError.Code == ReportParagraphWriter.CHANGED_CODE);
        await using UserDataDbContext read = _fixture.CreateContext();
        Assert.Equal(1, await read.ReportParagraphRevisions.CountAsync(revision => revision.ReportParagraphId == paragraph.Id, ct));
        string stored = (await read.ReportParagraphs.SingleAsync(row => row.Id == paragraph.Id, ct)).Content!;
        Assert.Equal(
            (await read.ReportParagraphRevisions.SingleAsync(revision => revision.ReportParagraphId == paragraph.Id, ct)).NewContent,
            stored);
    }

    private async Task<ErrorOr<Success>> SaveAsync(string organizationId, string executionId, string paragraphId, string content, string baseSha256, CancellationToken ct)
    {
        await using UserDataDbContext context = _fixture.CreateContext();
        await using ServiceProvider repositories = new ServiceCollection()
            .AddSingleton(context)
            .AddScoped(typeof(IUserDataRepository<>), typeof(UserDataRepositoryWrapper<>))
            .BuildServiceProvider();
        var writer = new ReportParagraphWriter(new UserDataUnitOfWork(context, repositories), NullLogger<ReportParagraphWriter>.Instance);

        return await writer.EditAsync(
            new ParagraphTarget(organizationId, executionId, paragraphId, "analyst"),
            new ParagraphEdit(null, null, null, content, baseSha256, ReportParagraphRevisionOrigin.Hand),
            ct);
    }
}
