using System.Text.RegularExpressions;
using IniaAi.Application.RunDocuments;
using IniaAi.Domain.Entities.Documents;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.UserData.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// File names as the analyst reads them. A workbook a run makes can carry a unique id at the end of
/// its name, such as "Model-3f2b8c1e-5d47-4a90-9c36-7e1f0a2b4d58.xlsx", which says nothing to the analyst,
/// so it is left out wherever the API returns a text. When two files of the run would then read the
/// same, each keeps the first part of its id: "Model-3f2b8c1e.xlsx". What is stored, and what Inia
/// reads, keeps the whole name.
/// </summary>
internal sealed partial class ReportFileNames
{
    private const int SHORT_ID_CHARS = 8;

    /// <summary>The ids that tell two files with one readable name apart.</summary>
    private readonly HashSet<string> _telling;

    private ReportFileNames(HashSet<string> telling)
    {
        _telling = telling;
    }

    /// <param name="names">The file names of the run.</param>
    public static ReportFileNames Of(IEnumerable<string> names)
    {
        return new ReportFileNames(new HashSet<string>(
            names.Distinct(StringComparer.OrdinalIgnoreCase)
                .GroupBy(static name => IdBeforeExtensionRegex().Replace(name, string.Empty), StringComparer.OrdinalIgnoreCase)
                .Where(static same => same.Count() > 1)
                .SelectMany(static same => same)
                .SelectMany(static name => IdBeforeExtensionRegex().Matches(name))
                .Select(static id => id.Groups["id"].Value),
            StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>The names for a run's texts. The run's files are read only when one of <paramref name="texts"/> holds an id.</summary>
    public static async Task<ReportFileNames> ForAsync(
        IUserDataUnitOfWork userData,
        string organizationId,
        string executionId,
        IEnumerable<string?> texts,
        CancellationToken cancellationToken)
    {
        if (!texts.Any(static text => text is not null && IdBeforeExtensionRegex().IsMatch(text)))
        {
            return Of([]);
        }

        IQueryable<string?> job = userData.Repository<WorkflowExecution>()
            .GetAll()
            .Where(row => row.Id == executionId && row.OrganizationId == organizationId)
            .Select(static row => row.JobId);
        var files = await userData.Repository<DocumentInfo>()
            .GetAll()
            .AsNoTracking()
            .Where(DocumentInfo.IsRunInputOfAny(job))
            .Where(info => info.Document != null && info.Document.OrganizationId == organizationId && info.Document.FileMetadata != null)
            .Select(static info => new { info.Document!.Name, FileName = info.Document.FileMetadata!.Name, info.Document.FileMetadata.Extension })
            .ToListAsync(cancellationToken);
        return Of(files.Select(static file => RunDocumentStager.NameOf(file.Name, file.FileName, file.Extension)));
    }

    /// <summary><paramref name="text"/> with every file name in it as the analyst reads it.</summary>
    public string Shown(string text)
    {
        return IdBeforeExtensionRegex().Replace(text, id => _telling.Contains(id.Groups["id"].Value)
            ? id.Groups["separator"].Value + id.Groups["id"].Value[..SHORT_ID_CHARS]
            : string.Empty);
    }

    [GeneratedRegex(@"(?<=[^\s-])(?<separator>[-_ ])(?<id>[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12})(?=\.[A-Za-z]{3,4}\b)")]
    private static partial Regex IdBeforeExtensionRegex();
}
