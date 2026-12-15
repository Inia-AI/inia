using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Enums;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Testing.DependencyInjection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace IniaAi.Infrastructure.Tests.Persistence;

/// <summary>
/// A report paragraph's sources and a run log's inputs are lists the code may change in place on
/// a tracked row. EF saves such a change only when the column's comparer compares by content.
/// </summary>
public class ListColumnChangeTrackingTests
{
    private const string EXECUTION_ID = "execution-1";
    private const string SQLITE = "sqlite";
    private const string NPGSQL = "npgsql";
    private const string SQL_SERVER = "sqlserver";

    public static TheoryData<string> Providers => [SQLITE, NPGSQL, SQL_SERVER];

    [Fact]
    public void AParagraphsSourcesAndALogsInputs_ChangedInPlaceOnATrackedRow_AreSaved()
    {
        using SqliteConnection database = SqliteUserDataSchema.OpenInMemoryDatabase();
        DbContextOptions<UserDataDbContext> options = new DbContextOptionsBuilder<UserDataDbContext>().UseSqlite(database).Options;
        (string paragraphId, string logId) = Seed(options);

        using (var context = new SqliteUserDataDbContext(options))
        {
            context.Set<ReportParagraph>().Single(row => row.Id == paragraphId).Sources.Add("annual-report.pdf, page 4");
            context.Set<WorkflowExecutionLog>().Single(row => row.Id == logId).Inputs["period"] = "2025";
            _ = context.SaveChanges();
        }

        using var read = new SqliteUserDataDbContext(options);
        Assert.Equal(
            ["annual-report.pdf, page 2", "annual-report.pdf, page 4"],
            read.Set<ReportParagraph>().AsNoTracking().Single(row => row.Id == paragraphId).Sources);
        Assert.Equal(
            new Dictionary<string, string?> { ["counterparty"] = "Acme", ["period"] = "2025" },
            read.Set<WorkflowExecutionLog>().AsNoTracking().Single(row => row.Id == logId).Inputs);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void ThePairedListColumns_CompareByContent(string provider)
    {
        using var context = new UserDataDbContext(OptionsFor(provider));
        ValueComparer sources = context.Model.FindEntityType(typeof(ReportParagraph))!
            .FindProperty(nameof(ReportParagraph.Sources))!
            .GetValueComparer();
        ValueComparer inputs = context.Model.FindEntityType(typeof(WorkflowExecutionLog))!
            .FindProperty(nameof(WorkflowExecutionLog.Inputs))!
            .GetValueComparer();

        List<string> sourceList = ["page 2"];
        object sourcesBefore = sources.Snapshot(sourceList);
        sourceList.Add("page 4");
        Dictionary<string, string?> inputMap = new() { ["counterparty"] = "Acme" };
        object inputsBefore = inputs.Snapshot(inputMap);
        inputMap["period"] = "2025";

        Assert.False(sources.Equals(sourcesBefore, sourceList));
        Assert.False(inputs.Equals(inputsBefore, inputMap));
        Assert.True(sources.Equals(sources.Snapshot(sourceList), sourceList));
        Assert.True(inputs.Equals(inputs.Snapshot(inputMap), inputMap));
    }

    private static DbContextOptions<UserDataDbContext> OptionsFor(string provider)
    {
        DbContextOptionsBuilder<UserDataDbContext> builder = new();
        return provider switch
        {
            NPGSQL => builder.UseNpgsql("Host=localhost;Database=model-only").Options,
            SQL_SERVER => builder.UseSqlServer("Server=localhost;Database=model-only").Options,
            _ => builder.UseSqlite("DataSource=:memory:").Options,
        };
    }

    private static (string ParagraphId, string LogId) Seed(DbContextOptions<UserDataDbContext> options)
    {
        using var context = new SqliteUserDataDbContext(options);
        var paragraph = new ReportParagraph { Content = "Revenue grew.", Sources = ["annual-report.pdf, page 2"] };
        var section = new ReportSection { Order = 0, Title = "Revenue" };
        section.Add(paragraph);
        var report = new WorkflowReport { WorkflowExecutionId = EXECUTION_ID, OrganizationId = "org-1", Title = "Report" };
        report.Sections.Add(section);
        var log = new WorkflowExecutionLog
        {
            WorkflowExecutionId = EXECUTION_ID,
            BlockName = "Revenue",
            Inputs = new Dictionary<string, string?> { ["counterparty"] = "Acme" },
        };

        _ = context.WorkflowExecutions.Add(new WorkflowExecution
        {
            Id = EXECUTION_ID,
            OrganizationId = "org-1",
            WorkflowTypeId = "wt-1",
            WorkflowState = WorkflowState.Draft,
        });
        _ = context.WorkflowReports.Add(report);
        _ = context.Set<WorkflowExecutionLog>().Add(log);
        _ = context.SaveChanges();

        return (paragraph.Id, log.Id);
    }
}
