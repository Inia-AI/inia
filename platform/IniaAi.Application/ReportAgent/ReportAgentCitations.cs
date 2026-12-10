using System.Text.RegularExpressions;
using IniaAi.Application.RunDocuments;
using IniaAi.Core.Workflows.Agents;
using IniaAi.Domain.Entities.Citations.Sources;
using IniaAi.WebApi.Contracts.Responses.WorkflowReports;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// The citations of Inia's answer, each <c>"the line as printed" (file name, page N)</c>, resolved
/// to the run's pages: the file name against the documents the report's reader sees and the quoted
/// line searched on that document's pages (<see cref="AgentCitationFacts.ResolveClaim"/>),
/// preferring page N of the file. Only the cited documents' pages are read. A citation whose line
/// is found on no page stays plain text. A file name in backticks, brackets, quotes or emphasis is
/// tried as written, then without that pair; <c>p. N</c>, <c>pp. N-M</c> and <c>pages N to M</c>
/// name a page (the first counts); and <c>(page N)</c> or <c>(same page)</c> takes the document of
/// the citation before it when that one resolved. The quote and the file name are matched as Inia wrote
/// them, without the backslashes the sanitiser put before <c>[</c>, <c>]</c>, <c>&lt;</c> and
/// <c>!</c>; each citation's text stays as the stored answer holds it.
/// </summary>
public sealed partial class ReportAgentCitations
{
    private const string QUOTE_GROUP = "quote";
    private const string DOCUMENT_GROUP = "document";
    private const string PAGE_GROUP = "page";
    private const string SAME_PAGE_GROUP = "same";

    private static readonly (string Open, string Close)[] _nameWrappers =
        [("`", "`"), ("**", "**"), ("*", "*"), ("[", "]"), ("\"", "\""), ("'", "'"), ("“", "”"), ("‘", "’")];

    private readonly RunDocumentStager _documents;

    public ReportAgentCitations(RunDocumentStager documents)
    {
        _documents = documents;
    }

    public async Task<List<ReportAgentCitationDto>> ResolveAsync(
        string organizationId,
        string executionId,
        string answer,
        CancellationToken cancellationToken)
    {
        List<Written> written = [.. Citation().Matches(answer).Select(Written.Of)];
        if (written.Count == 0)
        {
            return [];
        }

        HashSet<string> cited = new(written.SelectMany(static citation => citation.Names), StringComparer.OrdinalIgnoreCase);
        List<RunDocument> documents = cited.Count == 0
            ? []
            : await _documents.ReportDocumentsAsync(organizationId, executionId, document => cited.Contains(document.Name), cancellationToken) ?? [];
        var citable = new Dictionary<string, CitableDocument>(StringComparer.Ordinal);
        foreach (RunDocument document in documents.Where(document => cited.Contains(document.Name)))
        {
            _ = citable.TryAdd(document.Name, new CitableDocument(
                document.Id,
                document.Name,
                [.. document.Pages.Select(static page => new CitablePage(page.Id, page.PageNumber, page.FilePageNumber, page.Text))]));
        }

        List<ReportAgentCitationDto> citations = [];
        ReportAgentCitationDto? resolvedBefore = null;
        foreach (Written citation in written)
        {
            string? document = citation.Names.Count > 0
                ? citation.Names.FirstOrDefault(name => citable.Keys.Contains(name, StringComparer.OrdinalIgnoreCase)) ?? citation.Names[0]
                : resolvedBefore?.Document;
            int? page = citation.SamePage ? resolvedBefore?.Page : citation.Page;
            if (document is null || page is null)
            {
                continue;
            }

            DocumentSource source = AgentCitationFacts.ResolveClaim(new AgentCitationClaim(document, page, citation.Quote), citable);
            bool found = !string.IsNullOrEmpty(source.PageId);
            var dto = new ReportAgentCitationDto
            {
                Text = citation.Text,
                Quote = citation.Quote,
                Document = citation.Names.Count > 0 || found ? document : string.Empty,
                Page = page.Value,
                DocumentId = found ? source.DocumentId : null,
                PageId = found ? source.PageId : null,
                PageNumber = found ? source.PageNumber : null,
            };
            citations.Add(dto);
            resolvedBefore = found ? dto with { Document = source.DocumentName ?? document } : null;
        }

        return citations;
    }

    /// <summary>
    /// The names a written file name may stand for: first as written, then without one pair of
    /// backticks, brackets, quotes or emphasis around the whole of it, so "[Draft] AR.pdf" is tried
    /// as written before it is stripped.
    /// </summary>
    private static List<string> NamesOf(string written)
    {
        string name = ReportAgentSanitiser.Unescaped(written).Trim();
        List<string> names = [name];
        foreach ((string open, string close) in _nameWrappers)
        {
            if (name.Length > open.Length + close.Length
                && name.StartsWith(open, StringComparison.Ordinal)
                && name.EndsWith(close, StringComparison.Ordinal))
            {
                names.Add(name[open.Length..^close.Length].Trim());
                break;
            }
        }

        return names;
    }

    /// <summary>
    /// One citation as Inia wrote it: its text, the quoted line, the names its file name may stand
    /// for (none when it names only a page), and its page, or that it says "same page". A citation
    /// that names no file takes the document of the citation before it, and "same page" its page
    /// too, only when that citation resolved to a page; otherwise it is left as written.
    /// </summary>
    private sealed record Written(string Text, string Quote, IReadOnlyList<string> Names, int? Page, bool SamePage)
    {
        public static Written Of(Match match)
        {
            Group document = match.Groups[DOCUMENT_GROUP];
            return new Written(
                match.Value,
                ReportAgentSanitiser.Unescaped(match.Groups[QUOTE_GROUP].Value.Trim()),
                document.Success && !string.IsNullOrWhiteSpace(document.Value) ? NamesOf(document.Value) : [],
                int.TryParse(match.Groups[PAGE_GROUP].Value, out int page) ? page : null,
                match.Groups[SAME_PAGE_GROUP].Success);
        }
    }

    /// <summary>
    /// <c>"quote" (file name, page N)</c>, the quote in straight or curly double quotes. The file
    /// name may sit in backticks or brackets, the page may read <c>p. N</c>, <c>pp. N-M</c> or
    /// <c>pages N to M</c> (the first page counts), and the file name may be left out, or the whole
    /// place read <c>same page</c>, after an earlier citation.
    /// </summary>
    [GeneratedRegex(@"[""“](?<quote>[^""“”\n]{1,500})[""”]\s*\(\s*(?:(?<document>[^()\n]{1,250}?)\s*[,;]\s*)?(?:(?:pages?|pp?\.)\s*(?<page>\d{1,5})(?:\s*(?:-|–|to|and|,)\s*\d{1,5})*|(?<same>same page))\s*\)", RegexOptions.IgnoreCase)]
    private static partial Regex Citation();
}
