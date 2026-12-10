using IniaAi.Core.Workflows.Annotations;
using IniaAi.Domain.Entities.Citations.Sources;
using IniaAi.Domain.Entities.Documents;

namespace IniaAi.Core.Workflows.Agents;

/// <summary>
/// Turns an agent run's claimed citations into <see cref="Fact"/>s whose sources are
/// <see cref="DocumentSource"/>s resolved against the platform's own pages, so agent
/// citations land in the existing citation pipeline instead of beside it.
///
/// Resolution is search-first: the quoted line is looked for across the staged document's
/// pages with <see cref="QuotedLineSearch"/>, and the page that carries it wins — preferring
/// the claimed file page when several do. A resolved source carries the real
/// <c>PageId</c>, so <c>VerifyNumericalFactSources</c> then checks every claimed figure
/// against the page's actual text for free. A quote found nowhere — an OCR-less scan, a
/// hallucinated line, an unknown document name — keeps its source flagged
/// <see cref="DocumentSource.Unverified"/> with no <c>PageId</c>: visible as unchecked,
/// never silently dropped and never rendered as confirmed.
/// </summary>
public static class AgentCitationFacts
{
    public static List<Fact> Build(
        string? runOutput,
        IReadOnlyDictionary<string, Document> stagedDocuments,
        IReadOnlyList<Page> allPages)
    {
        List<AgentCitationClaim> claims = AgentCitationClaims.Parse(runOutput);
        if (claims.Count == 0)
        {
            return [];
        }

        ILookup<string, Page> pagesByDocument = allPages.ToLookup(static page => page.DocumentId, StringComparer.Ordinal);
        Dictionary<string, CitableDocument> documents = stagedDocuments.ToDictionary(
            static pair => pair.Key,
            pair => new CitableDocument(
                pair.Value.Id,
                pair.Value.FileName,
                [.. pagesByDocument[pair.Value.Id].Select(static page => new CitablePage(page.Id, page.PageNumber, page.FilePageNumber, PageText.ReadableOf(page)))]),
            StringComparer.Ordinal);

        var pairs = new List<(string Claim, IReadOnlyList<BaseSource> Sources)>(claims.Count);
        foreach (AgentCitationClaim claim in claims)
        {
            pairs.Add((claim.AsPrinted, [ResolveClaim(claim, documents)]));
        }

        return CitationFactBuilder.BuildFacts(pairs);
    }

    /// <summary>
    /// One claim resolved search-first against the staged documents' pages: a source with the
    /// page's id when the quoted line is found, preferring the claimed file page, or one flagged
    /// <see cref="DocumentSource.Unverified"/>.
    /// </summary>
    public static DocumentSource ResolveClaim(AgentCitationClaim claim, IReadOnlyDictionary<string, CitableDocument> stagedDocuments)
    {
        CitableDocument? document = FindStagedDocument(claim.Document, stagedDocuments);
        if (document is null)
        {
            return new DocumentSource
            {
                CitedText = claim.AsPrinted,
                DocumentName = claim.Document,
                FilePageNumber = claim.FilePage ?? 0,
                Unverified = true,
            };
        }

        List<CitablePage> pages = [.. document.Pages.OrderBy(static page => page.PageNumber)];
        CitablePage? resolved = claim.FilePage is int filePage
            ? pages.FirstOrDefault(page => page.FilePageNumber == filePage && QuotedLineSearch.Matches(page.Text, claim.AsPrinted))
            : null;
        resolved ??= pages.FirstOrDefault(page => QuotedLineSearch.Matches(page.Text, claim.AsPrinted));

        if (resolved is null)
        {
            return new DocumentSource
            {
                CitedText = claim.AsPrinted,
                DocumentId = document.Id,
                DocumentName = document.Name,
                FilePageNumber = claim.FilePage ?? 0,
                Unverified = true,
            };
        }

        return new DocumentSource
        {
            CitedText = claim.AsPrinted,
            DocumentId = document.Id,
            PageId = resolved.Id,
            PageNumber = resolved.PageNumber,
            FilePageNumber = resolved.FilePageNumber,
            DocumentName = document.Name,
        };
    }

    private static CitableDocument? FindStagedDocument(string? claimedName, IReadOnlyDictionary<string, CitableDocument> stagedDocuments)
    {
        if (claimedName is null)
        {
            return stagedDocuments.Count == 1 ? stagedDocuments.Values.First() : null;
        }

        if (stagedDocuments.TryGetValue(claimedName, out CitableDocument? exact))
        {
            return exact;
        }

        return stagedDocuments.FirstOrDefault(pair => string.Equals(pair.Key, claimedName, StringComparison.OrdinalIgnoreCase)).Value;
    }
}

/// <summary>A staged document as a citation resolves against it: its id, its name and its pages' text.</summary>
public sealed record CitableDocument(string Id, string Name, IReadOnlyList<CitablePage> Pages);

/// <param name="Text">What the page reads as: its text, or its overview when the page is image-only.</param>
public sealed record CitablePage(string Id, int PageNumber, int FilePageNumber, string? Text);
