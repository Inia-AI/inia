using System.Text;
using ErrorOr;
using IniaAi.Application.Common.Services;
using IniaAi.Application.ReportAgent;
using IniaAi.Application.RunDocuments;
using IniaAi.Common.Enums;
using IniaAi.Common.Interfaces.Services.Reports;
using IniaAi.Configuration;
using IniaAi.Services.Export.Models;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Enums;
using IniaAi.Domain.UserData.Interfaces;
using IniaAi.FileFormats.Markdown;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Services.Export;
using IniaAi.Testing.DependencyInjection;
using IniaAi.WebApi.Contracts.Requests.WorkflowReports;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace IniaAi.Services.Tests.Export;

/// <summary>An export made after the analyst accepts Inia's set, or restores an earlier version, holds that text, with no other step.</summary>
public sealed class ExportAfterAcceptTests : IDisposable
{
    private const string ORG_ID = "org-export-accept";
    private const string EXECUTION_ID = "exec-export-accept";
    private const string ANALYST = "analyst-export";
    private const string OLD_TEXT = "Revenue rose in 2025.";
    private const string NEW_SENTENCE = "Revenue rose 8% in 2025, to $412m.";

    private readonly Microsoft.Extensions.DependencyInjection.ServiceProvider _services;
    private readonly UserDataDbContext _context;
    private readonly IUserDataUnitOfWork _userData;
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    public ExportAfterAcceptTests()
    {
        var services = new ServiceCollection();
        _ = services.AddSqliteTestDatabaseServices();
        _ = services.AddTestFileStorage().AddLogging().AddScoped<RunDocumentStager>();
        _services = services.BuildServiceProvider();
        _context = _services.GetRequiredService<UserDataDbContext>();
        _userData = _services.GetRequiredService<IUserDataUnitOfWork>();
    }

    public void Dispose()
    {
        _context.Dispose();
        _services.Dispose();
    }

    [Fact]
    public async Task AnExportAfterAccept_HoldsTheNewText()
    {
        _ = await AcceptAsync();
        string markdown = await ExportAsync();

        Assert.Contains(NEW_SENTENCE, markdown, StringComparison.Ordinal);
        Assert.DoesNotContain(OLD_TEXT, markdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnExportAfterRestoringVersionOne_HoldsTheOldTextAgain()
    {
        string paragraphId = await AcceptAsync();

        ErrorOr<Success> restored = await new RestoreReportParagraphVersionCommandHandler(new ReportParagraphWriter(_userData, NullLogger<ReportParagraphWriter>.Instance)).Handle(
            new RestoreReportParagraphVersionCommand(ORG_ID, ANALYST, EXECUTION_ID, paragraphId, 1, null),
            _ct);
        _context.ChangeTracker.Clear();
        string markdown = await ExportAsync();

        Assert.False(restored.IsError);
        Assert.Contains(OLD_TEXT, markdown, StringComparison.Ordinal);
        Assert.DoesNotContain(NEW_SENTENCE, markdown, StringComparison.Ordinal);
    }

    private async Task<string> AcceptAsync()
    {
        (string turnId, string paragraphId) = await SeedAsync();
        ErrorOr<ProposeParagraphEditResult> proposed = await new ProposeParagraphEditCommandHandler(_userData, _services.GetRequiredService<RunDocumentStager>()).Handle(
            new ProposeParagraphEditCommand(ORG_ID, EXECUTION_ID, turnId, paragraphId, ReportParagraphWriter.BaseOf(OLD_TEXT), $"<p>{NEW_SENTENCE}</p>", "Added the growth rate.", null),
            _ct);
        _ = await _context.AgentConversationTurns.ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, AgentConversationTurnStatus.Completed), _ct);
        ReportProposalSet set = await _context.ReportProposalSets.AsNoTracking().SingleAsync(_ct);
        _context.ChangeTracker.Clear();

        ErrorOr<Success> accepted = await new AcceptReportProposalSetCommandHandler(new ReportParagraphWriter(_userData, NullLogger<ReportParagraphWriter>.Instance)).Handle(
            new AcceptReportProposalSetCommand(ORG_ID, ANALYST, EXECUTION_ID, set.Id, new AcceptReportProposalSetRequest { Version = set.Version }),
            _ct);
        _context.ChangeTracker.Clear();
        Assert.False(proposed.IsError);
        Assert.False(accepted.IsError);
        return paragraphId;
    }

    private async Task<string> ExportAsync()
    {
        WorkflowOutputExportResult export = await NewExportService().ExportByIdAsync(EXECUTION_ID, ORG_ID, ExportFormat.Markdown);
        return Encoding.UTF8.GetString(export.Content!.BinaryData.ToArray());
    }

    private ExportService NewExportService()
    {
        return new ExportService(
            NullLogger<ExportService>.Instance,
            _userData,
            new UserDisplayNameResolver(_userData),
            [new MarkdownReportWriter()],
            new ChartImageRenderService(Options.Create(new PlatformSettings()), NullLogger<ChartImageRenderService>.Instance),
            new NoReportNotice());
    }

    private async Task<(string TurnId, string ParagraphId)> SeedAsync()
    {
        var report = new WorkflowReport { WorkflowExecutionId = EXECUTION_ID, OrganizationId = ORG_ID, Title = "Acme credit review" };
        var section = new ReportSection { WorkflowReportId = report.Id, WorkflowReport = report, Title = "Financial performance" };
        var paragraph = new ReportParagraph { SectionId = section.Id, Section = section, Subtitle = "Revenue", Content = OLD_TEXT };
        section.Paragraphs.Add(paragraph);
        report.Sections.Add(section);
        _ = _context.WorkflowExecutions.Add(new WorkflowExecution { Id = EXECUTION_ID, OrganizationId = ORG_ID, Title = "Run" });
        _ = _context.WorkflowReports.Add(report);
        var conversation = new AgentConversation { OrganizationId = ORG_ID, UserId = ANALYST, Purpose = ReportAgentConversation.PURPOSE, SubjectId = EXECUTION_ID, ModelId = "model" };
        var turn = new AgentConversationTurn
        {
            ConversationId = conversation.Id,
            UserId = ANALYST,
            Number = 1,
            UserMessage = "Add the growth rate.",
            ModelId = "model",
            Status = AgentConversationTurnStatus.Running,
        };
        _ = _context.AgentConversations.Add(conversation);
        _ = _context.AgentConversationTurns.Add(turn);
        _ = await _context.SaveChangesAsync(_ct);
        _context.ChangeTracker.Clear();
        return (turn.Id, paragraph.Id);
    }
}
