using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using IniaAi.Application.ReportAgent;
using IniaAi.Application.RunDocuments;
using IniaAi.Common.Enums;
using IniaAi.Configuration.Storage;
using IniaAi.Domain.Entities.Documents;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Entities.Workflows;
using IniaAi.Domain.Enums;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Testing.DependencyInjection;
using IniaAi.Configuration.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using File = System.IO.File;

namespace IniaAi.WebApi.UnitTests.ReportAgentEvals;

/// <summary>
/// A run frozen for the evals: the rows Inia's turn reads and the files behind them, as
/// <c>Data/snapshots/&lt;name&gt;/snapshot.json</c> and its <c>files</c> folder. The rows are only
/// those the product's stager (<see cref="ReportTurnFiles"/>) turns into what Inia sees: the run,
/// its document classes, the documents the report's reader sees with their pages, and the report.
/// <see cref="ImportAsync"/> writes them into a fresh database; <see cref="ExportAsync"/> reads a
/// run back out through the stager, so a snapshot holds exactly what a turn would stage, and a run
/// exported, imported and exported again gives the same snapshot.
/// </summary>
internal sealed record ReportAgentEvalSnapshot(
    string Name,
    string OrganizationId,
    string ExecutionId,
    string JobId,
    string Title,
    string Workflow,
    string? PlatformVersion,
    string? TemplateVersionId,
    IReadOnlyList<SnapshotClass> Classes,
    IReadOnlyList<SnapshotDocument> Documents,
    SnapshotReport Report,
    IReadOnlyList<string> Watch)
{
    public const string MANIFEST = "snapshot.json";

    private const string FILES = "files";
    private const string REPORT_ID = "report-{0}";
    private const string EXPORT_CONVERSATION = "snapshot-export";
    private const string FILE_SEPARATOR = "/";

    public static ReportAgentEvalSnapshot Read(string name)
    {
        string folder = Path.Combine(ReportAgentEvalData.SnapshotsFolder, name);
        return JsonSerializer.Deserialize<ReportAgentEvalSnapshot>(File.ReadAllText(Path.Combine(folder, MANIFEST)), ReportAgentEvalData.Json)
            ?? throw new InvalidDataException($"The snapshot {name} holds no manifest.");
    }

    [JsonIgnore]
    public string Folder => Path.Combine(ReportAgentEvalData.SnapshotsFolder, Name);

    public byte[] Bytes(SnapshotDocument document)
    {
        return File.ReadAllBytes(Path.Combine(Folder, document.File.Replace(FILE_SEPARATOR, Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)));
    }

    [JsonIgnore]
    public SnapshotDocument OutputWorkbook => Documents.Single(document => Classes.Single(row => row.Key == document.Class).IsOutput);

    /// <summary>Every page text by document name and page, as a source names it.</summary>
    [JsonIgnore]
    public IReadOnlyDictionary<(string Document, int Page), string> PageTexts =>
        Documents.SelectMany(static document => document.Pages.Select(page => ((document.Name, page.Number), page.Text)))
            .ToDictionary(static row => row.Item1, static row => row.Text);

    /// <summary>
    /// Writes the run into a database that holds its organization: the run completed, its workflow
    /// with the classes, each document with its file in storage and its pages, and the report.
    /// </summary>
    public async Task ImportAsync(UserDataDbContext context, TestFileStorageService storage, CancellationToken cancellationToken)
    {
        var execution = new WorkflowExecution
        {
            Id = ExecutionId,
            OrganizationId = OrganizationId,
            Title = Title,
            WorkflowState = WorkflowState.Confirmed,
            JobId = JobId,
            TemplateVersionId = TemplateVersionId,
            StartedAt = DateTime.UtcNow,
            CompletedAt = DateTime.UtcNow,
        };
        var workflow = new Workflow(Workflow) { Id = ExecutionId, OrganizationId = OrganizationId };
        foreach (SnapshotClass documentClass in Classes)
        {
            _ = new DocumentClass(workflow, documentClass.Key) { DisplayName = documentClass.DisplayName, IsOutputDocument = documentClass.IsOutput };
        }

        _ = context.Workflows.Add(workflow);
        _ = context.WorkflowExecutions.Add(execution);
        foreach (SnapshotDocument row in Documents)
        {
            byte[] content = Bytes(row);
            string storagePath = $"{ExecutionId}/{row.Id}";
            storage.AddTestFile(OrganizationId, StorageCategories.Documents, storagePath, content);
            var file = new FileMetadata(OrganizationId, row.Name, content.Length, StorageProvider.Database, storagePath);
            var document = new Document(file, Enum.Parse<MediaType>(row.MediaType)) { Id = row.Id, OrganizationId = OrganizationId, Name = Path.GetFileNameWithoutExtension(row.Name) };
            file.DocumentId = row.Id;
            foreach (SnapshotPage page in row.Pages)
            {
                _ = new Page(document, page.Number, page.Number) { Text = page.Text, Status = PageStatus.ProcessedSuccessfully };
            }

            _ = context.FileMetadata.Add(file);
            _ = context.Documents.Add(document);
            _ = context.DocumentInfos.Add(new DocumentInfo(row.Id) { JobId = JobId, DocumentClass = row.Class, ShouldBeDisplayedInOutput = true });
        }

        var report = new WorkflowReport
        {
            Id = string.Format(System.Globalization.CultureInfo.InvariantCulture, REPORT_ID, ExecutionId),
            WorkflowExecutionId = ExecutionId,
            OrganizationId = OrganizationId,
            JobId = JobId,
            Title = Report.Title,
        };
        foreach (SnapshotSection row in Report.Sections)
        {
            var section = new ReportSection { Id = row.Id, WorkflowReportId = report.Id, WorkflowReport = report, Title = row.Title, Order = row.Order };
            foreach (SnapshotParagraph paragraph in row.Paragraphs)
            {
                section.Paragraphs.Add(new ReportParagraph
                {
                    Id = paragraph.Id,
                    SectionId = section.Id,
                    Section = section,
                    Order = paragraph.Order,
                    Subtitle = paragraph.Subtitle,
                    Content = paragraph.Content,
                });
            }

            report.Sections.Add(section);
        }

        _ = context.WorkflowReports.Add(report);
        _ = await context.SaveChangesAsync(cancellationToken);
        context.ChangeTracker.Clear();
    }

    /// <summary>
    /// Reads a run out as a snapshot named <paramref name="name"/>, with its files: the documents
    /// come through the product's stager, in the report reader's view, so a document a run hides
    /// stays out. The files are keyed by their path in the snapshot's folder. The stager's own
    /// output for a fresh conversation comes back too, by file name, for a person to read.
    /// </summary>
    public static async Task<ReportAgentEvalExport> ExportAsync(
        IServiceProvider services,
        string name,
        string organizationId,
        string executionId,
        IReadOnlyList<string> watch,
        CancellationToken cancellationToken)
    {
        UserDataDbContext context = services.GetRequiredService<UserDataDbContext>();
        RunDocumentStager stager = services.GetRequiredService<RunDocumentStager>();
        ReportTurnFiles turnFiles = services.GetRequiredService<ReportTurnFiles>();
        WorkflowExecution execution = await context.WorkflowExecutions.AsNoTracking()
            .SingleAsync(row => row.Id == executionId && row.OrganizationId == organizationId, cancellationToken);
        Workflow workflow = await context.Workflows.AsNoTracking().SingleAsync(row => row.Id == executionId, cancellationToken);
        List<SnapshotClass> classes = await context.DocumentClasses.AsNoTracking()
            .Where(row => row.WorkflowId == executionId)
            .OrderBy(static row => row.Key)
            .Select(static row => new SnapshotClass(row.Key, row.DisplayName, row.IsOutputDocument))
            .ToListAsync(cancellationToken);

        List<RunDocument> documents = await stager.ReportDocumentsAsync(organizationId, executionId, withPagesOf: null, cancellationToken) ?? [];
        List<string> ids = [.. documents.Select(static document => document.Id)];
        Dictionary<string, MediaType> mediaTypes = await context.Documents.AsNoTracking()
            .Where(row => ids.Contains(row.Id))
            .ToDictionaryAsync(static row => row.Id, static row => row.MediaType, cancellationToken);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        List<SnapshotDocument> exported = [];
        foreach (RunDocument document in documents.OrderBy(static document => document.Id, StringComparer.Ordinal))
        {
            byte[] content = await stager.ReadOriginalAsync(document, cancellationToken)
                ?? throw new InvalidDataException($"The original of {document.Name} could not be read.");
            string file = FILES + FILE_SEPARATOR + document.Id + Path.GetExtension(document.Name);
            files[file] = content;
            exported.Add(new SnapshotDocument(
                document.Id,
                document.Name,
                document.DocumentClass,
                mediaTypes[document.Id].ToString(),
                file,
                Convert.ToHexStringLower(SHA256.HashData(content)),
                [.. document.Pages.Select(static page => new SnapshotPage(page.FilePage, page.Text ?? string.Empty))]));
        }

        WorkflowReport report = await context.WorkflowReports.AsNoTracking()
            .Include(static row => row.Sections).ThenInclude(static section => section.Paragraphs)
            .SingleAsync(row => row.WorkflowExecutionId == executionId && row.OrganizationId == organizationId, cancellationToken);
        var snapshot = new ReportAgentEvalSnapshot(
            name,
            organizationId,
            executionId,
            execution.JobId ?? string.Empty,
            execution.Title,
            workflow.Name,
            RunningPlatformVersion(),
            execution.TemplateVersionId,
            classes,
            exported,
            new SnapshotReport(
                report.Title ?? string.Empty,
                [.. report.Sections.OrderBy(static section => section.Order).Select(static section => new SnapshotSection(
                    section.Id,
                    section.Title ?? string.Empty,
                    section.Order,
                    [.. section.Paragraphs.OrderBy(static paragraph => paragraph.Order).Select(static paragraph => new SnapshotParagraph(
                        paragraph.Id, paragraph.Order, paragraph.Subtitle, paragraph.Content ?? string.Empty))]))]),
            watch);

        ReportTurnStaged staged = await turnFiles.StageAsync(
                organizationId,
                executionId,
                EXPORT_CONVERSATION,
                RunDocumentBudget.ForMessage(ReportTurnFiles.MessageBytes(new ReportAgentSettings()), [], []),
                cancellationToken)
            ?? throw new InvalidDataException("The run has no report to stage.");
        return new ReportAgentEvalExport(snapshot, files, staged.Files.ToDictionary(static file => file.Name, static file => file.Content, StringComparer.Ordinal));
    }

    /// <summary>The informational version of the platform that exports a snapshot, as a live run's report stamps it.</summary>
    public static string RunningPlatformVersion()
    {
        return typeof(ReportAgentToolCalls).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? string.Empty;
    }

    /// <summary>
    /// The snapshot's rows as a run holds them, for comparing two snapshots row by row: the
    /// documents' files at the paths an export gives them, and without
    /// <see cref="PlatformVersion"/>, which says which platform exported the snapshot, not what the
    /// run holds.
    /// </summary>
    public ReportAgentEvalSnapshot Canonical()
    {
        return this with
        {
            PlatformVersion = null,
            Documents = [.. Documents.OrderBy(static document => document.Id, StringComparer.Ordinal)
                .Select(static document => document with { File = FILES + FILE_SEPARATOR + document.Id + Path.GetExtension(document.Name) })],
            Classes = [.. Classes.OrderBy(static row => row.Key, StringComparer.Ordinal)],
        };
    }
}

internal sealed record SnapshotClass(string Key, string DisplayName, bool IsOutput);

/// <param name="Class">The document class's key.</param>
/// <param name="MediaType">The platform's media type, by name.</param>
/// <param name="File">The file's path in the snapshot's folder.</param>
internal sealed record SnapshotDocument(string Id, string Name, string Class, string MediaType, string File, string Sha256, IReadOnlyList<SnapshotPage> Pages);

internal sealed record SnapshotPage(int Number, string Text);

internal sealed record SnapshotReport(string Title, IReadOnlyList<SnapshotSection> Sections);

internal sealed record SnapshotSection(string Id, string Title, int Order, IReadOnlyList<SnapshotParagraph> Paragraphs);

internal sealed record SnapshotParagraph(string Id, int Order, string? Subtitle, string Content);

/// <param name="Files">The documents' files by their path in the snapshot's folder.</param>
/// <param name="Staged">What the product's stager stages for a fresh conversation about the run, by file name.</param>
internal sealed record ReportAgentEvalExport(
    ReportAgentEvalSnapshot Snapshot,
    IReadOnlyDictionary<string, byte[]> Files,
    IReadOnlyDictionary<string, ReadOnlyMemory<byte>> Staged);
