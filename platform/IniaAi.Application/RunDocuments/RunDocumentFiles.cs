using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Domain.Entities.Documents.Enums;
using IniaAi.FileFormats.Inspection;

namespace IniaAi.Application.RunDocuments;

/// <summary>
/// A run's documents as staged files: for each, the original and its page text with a
/// <c>=== marker page N ===</c> line before each page, where the marker is drawn at random when
/// the file is staged so a document's own text cannot pass for a page break, plus a manifest that
/// names every file, every page the reader failed on and every file left out, in the caller's words
/// (<see cref="RunDocumentRules"/>).
/// Runtime document names are flat, so the files are named <c>report-&lt;id&gt;.in.&lt;name&gt;</c>
/// and <c>report-&lt;id&gt;.out.&lt;name&gt;</c>.
/// </summary>
public sealed class RunDocumentFiles
{
    public const int BYTES_PER_MEGABYTE = 1024 * 1024;

    /// <summary>Kept free of run documents for the turn's later files and re-carried out/ files.</summary>
    public const long RESERVED_BYTES = 10L * BYTES_PER_MEGABYTE;

    public const int RESERVED_FILES = 6;
    public const string PAGES_SUFFIX = ".pages.txt";
    public const string MANIFEST_SUFFIX = ".documents.json";
    public const string INPUT_INFIX = ".in.";
    public const string OUTPUT_INFIX = ".out.";
    /// <summary>A page's first line: the document's marker, the page number and its notes.</summary>
    public const string PAGE_MARKER = "=== {0} page {1}{2} ===";
    public const string INPUT = "input";
    public const string OUTPUT = "output";
    public const string READ_FAILED_NOTE = "the reader failed on this page";
    public const string OVER_FILE_LIMIT = "the original is over the {0} per-file limit";
    public const string BUDGET_USED = "too large to send with one message";
    public const string BUDGET_USED_TEXT_SENT = "too large to send whole with one message, so only its text can be read, not its pages";
    public const string FILES_USED = "the message already carries as many documents as it can";
    public const string NOT_READABLE = "the original could not be read from storage";

    public const string REPORT_PREFIX = "report-";
    private const string TEXT_MEDIA_TYPE = "text/plain";
    private const string JSON_MEDIA_TYPE = "application/json";
    private const int MAX_NAME_STEM = 100;
    private const string SECTION_TITLE = "## Documents of the run";
    private const string INPUTS_TITLE = "Input documents:";
    private const string OUTPUTS_TITLE = "Output documents:";
    private const string LEFT_OUT_TITLE = "Left out:";
    private const string NO_DOCUMENTS_LINE = "The run has no documents in your organization.";
    private const string NO_TEXT = "no stored text";
    private const string FAILED_PAGES = "; the reader failed on pages {0}";
    private const int MARKER_BYTES = 6;

    private static readonly HashSet<string> _ownTextMediaTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "text/plain", "text/csv", "text/markdown", "application/json",
    };
    private const string NOT_STAGED = "not staged";
    private const string FILE_PAGE_NOTE = "file page ";
    private const string LEFT_SIDE_NOTE = "left side";
    private const string RIGHT_SIDE_NOTE = "right side";

    private static readonly UTF8Encoding _utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions _manifestOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly List<Entry> _entries;
    private readonly RunDocumentRules _rules;

    private RunDocumentFiles(IReadOnlyList<AgentRunDocument> documents, List<Entry> entries, RunDocumentRules rules, IReadOnlyList<string> texts)
    {
        Documents = documents;
        _entries = entries;
        _rules = rules;
        Texts = texts;
    }

    public IReadOnlyList<AgentRunDocument> Documents { get; }

    /// <summary>Each staged document file, original or page text, by its staged name, with the document's own name.</summary>
    public IReadOnlyDictionary<string, string> DocumentNames => _entries
        .SelectMany(static entry => new string?[] { entry.OriginalName, entry.TextName }
            .OfType<string>()
            .Select(staged => KeyValuePair.Create(staged, entry.Document.Name)))
        .ToDictionary(StringComparer.Ordinal);

    /// <summary>Every document's text, staged or not, when <see cref="RunDocumentRules.RequiresText"/>; empty otherwise.</summary>
    public IReadOnlyList<string> Texts { get; }

    internal static string ManifestName(string executionId)
    {
        return REPORT_PREFIX + executionId + MANIFEST_SUFFIX;
    }

    /// <summary>
    /// Stages every page text first, since they are small and what the agent searches, then the
    /// originals in order while they fit: inputs first, or outputs first under <see cref="RunDocumentRules.ReportReaderView"/>. <paramref name="read"/> fetches an original's bytes and
    /// runs only for one that fits.
    /// </summary>
    internal static async Task<RunDocumentFiles> BuildAsync(
        string executionId,
        IReadOnlyList<RunDocument> documents,
        RunDocumentBudget budget,
        RunDocumentRules rules,
        Func<RunDocument, CancellationToken, Task<byte[]?>> read,
        CancellationToken cancellationToken)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        var entries = new List<Entry>();
        IEnumerable<RunDocument> ordered = rules.ReportReaderView ? documents.OrderByDescending(static document => document.IsOutput) : documents;
        foreach (RunDocument document in ordered)
        {
            string prefix = REPORT_PREFIX + executionId + (document.IsOutput ? OUTPUT_INFIX : INPUT_INFIX);
            string original = AgentStagedNames.Stage(prefix + ShortName(document.Name), used);
            string marker = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(MARKER_BYTES));
            entries.Add(new Entry(document, ClassOf(document, rules), original, marker, PageText(document, ClassOf(document, rules), marker)));
        }

        var staged = new List<AgentRunDocument>();
        List<string> texts = rules.RequiresText ? PageTexts(documents) : [];
        foreach (Entry entry in entries)
        {
            if (entry.PageText is not { } bytes)
            {
                continue;
            }

            if (!budget.TryCharge(bytes.LongLength))
            {
                entry.TextLeftOut = Refusal(budget);
                continue;
            }

            entry.TextName = AgentStagedNames.Stage(entry.OriginalName + PAGES_SUFFIX, used);
            staged.Add(new AgentRunDocument(entry.TextName, bytes, TEXT_MEDIA_TYPE));
        }

        foreach (Entry entry in entries)
        {
            bool ownText = entry.PageText is null && IsOwnText(entry.Document);
            if (rules.RequiresText && entry.PageText is null && !ownText)
            {
                entry.LeftOut = RunDocumentLeftOut.NoText;
                continue;
            }

            if (entry.Document.SizeBytes > rules.MaxFileBytes)
            {
                entry.LeftOut = RunDocumentLeftOut.OverFileLimit;
                continue;
            }

            if (!budget.Fits(entry.Document.SizeBytes))
            {
                entry.LeftOut = Refusal(budget);
                continue;
            }

            byte[]? bytes = await read(entry.Document, cancellationToken);
            if (bytes is null || bytes.Length == 0)
            {
                entry.LeftOut = RunDocumentLeftOut.NotReadable;
                continue;
            }

            if (bytes.LongLength > rules.MaxFileBytes)
            {
                entry.LeftOut = RunDocumentLeftOut.OverFileLimit;
                continue;
            }

            if (!budget.TryCharge(bytes.LongLength))
            {
                entry.LeftOut = Refusal(budget);
                continue;
            }

            entry.Staged = true;
            staged.Add(new AgentRunDocument(entry.OriginalName, bytes, entry.Document.MediaType));
            if (ownText && rules.RequiresText)
            {
                texts.Add(Encoding.UTF8.GetString(bytes));
            }
        }

        if (entries.Count > 0)
        {
            byte[] manifest = JsonSerializer.SerializeToUtf8Bytes(Manifest(entries, rules), _manifestOptions);
            budget.Charge(manifest.LongLength);
            staged.Insert(0, new AgentRunDocument(ManifestName(executionId), manifest, JSON_MEDIA_TYPE));
        }

        return new RunDocumentFiles(staged, entries, rules, texts);
    }

    /// <summary>The text of every page of <paramref name="documents"/> that has some.</summary>
    internal static List<string> PageTexts(IEnumerable<RunDocument> documents)
    {
        return [.. documents.SelectMany(static document => document.Pages).Select(static page => page.Text).OfType<string>()];
    }

    /// <summary>A document whose original is plain text, so the original is its own text.</summary>
    internal static bool IsOwnText(RunDocument document)
    {
        return _ownTextMediaTypes.Contains(document.MediaType);
    }

    /// <summary>The page text as UTF-8, with a marker line before each page; null when no page has text.</summary>
    private static byte[]? PageText(RunDocument document, string className, string marker)
    {
        if (document.Pages.All(static page => string.IsNullOrWhiteSpace(page.Text)))
        {
            return null;
        }

        using var stream = new MemoryStream();
        using var writer = new StreamWriter(stream, _utf8);
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{document.Name} ({(document.IsOutput ? OUTPUT : INPUT)}, {className}), {document.Pages.Count} pages"));
        foreach (RunDocumentPage page in document.Pages)
        {
            var notes = new List<string>();
            if (page.FilePageNumber > 0 && page.FilePageNumber != page.PageNumber)
            {
                notes.Add(FILE_PAGE_NOTE + page.FilePageNumber.ToString(CultureInfo.InvariantCulture));
            }

            if (page.Location != PageLocation.FullPage)
            {
                notes.Add(page.Location == PageLocation.LeftSide ? LEFT_SIDE_NOTE : RIGHT_SIDE_NOTE);
            }

            if (page.ReadFailed)
            {
                notes.Add(READ_FAILED_NOTE);
            }

            string note = notes.Count == 0 ? string.Empty : $" ({string.Join(", ", notes)})";
            writer.WriteLine();
            writer.WriteLine(string.Format(CultureInfo.InvariantCulture, PAGE_MARKER, marker, page.PageNumber, note));
            writer.WriteLine((page.Text ?? string.Empty).AsSpan().TrimEnd());
        }

        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>A section that names every file and every one left out, opened by <paramref name="intro"/>.</summary>
    public string Section(string intro)
    {
        var builder = new StringBuilder();
        _ = builder.AppendLine(SECTION_TITLE).AppendLine();
        if (_entries.Count == 0)
        {
            _ = builder.AppendLine(NO_DOCUMENTS_LINE);
            return builder.ToString();
        }

        _ = builder.AppendLine(intro);
        foreach ((string title, bool isOutput) in new[] { (INPUTS_TITLE, false), (OUTPUTS_TITLE, true) })
        {
            List<Entry> group = [.. _entries.Where(entry => entry.Document.IsOutput == isOutput)];
            if (group.Count == 0)
            {
                continue;
            }

            _ = builder.AppendLine().AppendLine(title);
            foreach (Entry entry in group)
            {
                string original = entry.Staged ? $"`{entry.OriginalName}`" : NOT_STAGED;
                string text = entry.TextName is not null
                    ? $"text `{entry.TextName}` ({FileSizeText.Of(entry.PageText!.LongLength)})"
                    : entry.TextLeftOut is not null ? "text " + NOT_STAGED : NO_TEXT;
                List<int> failed = FailedPages(entry.Document);
                string failedNote = failed.Count == 0
                    ? string.Empty
                    : string.Format(CultureInfo.InvariantCulture, FAILED_PAGES, string.Join(", ", failed));
                _ = builder.AppendLine(CultureInfo.InvariantCulture,
                    $"- {entry.Document.Name} ({entry.ClassName}): {entry.Document.Pages.Count} pages, {FileSizeText.Of(entry.Document.SizeBytes)}; original {original}; {text}{failedNote}");
            }
        }

        List<string> leftOut = [.. _entries.SelectMany(entry => LeftOutLines(entry, _rules))];
        if (leftOut.Count > 0)
        {
            _ = builder.AppendLine().AppendLine(LEFT_OUT_TITLE);
            foreach (string line in leftOut)
            {
                _ = builder.AppendLine(line);
            }
        }

        return builder.ToString();
    }

    private static List<int> FailedPages(RunDocument document)
    {
        return [.. document.Pages.Where(static page => page.ReadFailed).Select(static page => page.PageNumber)];
    }

    private static IEnumerable<string> LeftOutLines(Entry entry, RunDocumentRules rules)
    {
        string role = entry.Document.IsOutput ? OUTPUT : INPUT;
        if (entry.LeftOut is { } leftOut)
        {
            yield return $"- {entry.Document.Name} ({role} original, {FileSizeText.Of(entry.Document.SizeBytes)}): {Describe(leftOut, rules, entry.TextName is not null)}.";
        }

        if (entry.TextLeftOut is { } textLeftOut)
        {
            yield return $"- {entry.Document.Name} ({role} page text, {FileSizeText.Of(entry.PageText?.LongLength ?? 0)}): {Describe(textLeftOut, rules)}.";
        }
    }

    /// <summary>
    /// Why a file was left out, in words the agent reads and can pass on to its reader;
    /// <paramref name="textStaged"/> says the document's page text was staged in its place.
    /// </summary>
    internal static string Describe(RunDocumentLeftOut reason, RunDocumentRules rules, bool textStaged = false)
    {
        return reason switch
        {
            RunDocumentLeftOut.NoText => rules.NoTextReason ?? NOT_READABLE,
            RunDocumentLeftOut.OverFileLimit => string.Format(CultureInfo.InvariantCulture, OVER_FILE_LIMIT, FileSizeText.Of(rules.MaxFileBytes)),
            RunDocumentLeftOut.BudgetUsed => textStaged ? BUDGET_USED_TEXT_SENT : BUDGET_USED,
            RunDocumentLeftOut.FilesUsed => FILES_USED,
            _ => NOT_READABLE,
        };
    }

    /// <summary>Why <paramref name="budget"/> refused a file: no file left, or too few bytes.</summary>
    internal static RunDocumentLeftOut Refusal(RunDocumentBudget budget)
    {
        return budget.FilesLeft > 0 ? RunDocumentLeftOut.BudgetUsed : RunDocumentLeftOut.FilesUsed;
    }

    /// <summary>Why <paramref name="budget"/> refused a file, in words the agent reads.</summary>
    internal static string RefusalReason(RunDocumentBudget budget)
    {
        return Refusal(budget) == RunDocumentLeftOut.FilesUsed ? FILES_USED : BUDGET_USED;
    }

    private static string ClassOf(RunDocument document, RunDocumentRules rules)
    {
        return rules.ClassDisplayNames ? document.ClassName : document.DocumentClass;
    }

    private static object Manifest(List<Entry> entries, RunDocumentRules rules)
    {
        return new
        {
            Documents = entries.Select(entry => new
            {
                entry.Document.Id,
                Role = entry.Document.IsOutput ? OUTPUT : INPUT,
                entry.Document.Name,
                Class = entry.ClassName,
                entry.Document.MediaType,
                Bytes = entry.Document.SizeBytes,
                Pages = entry.Document.Pages.Count,
                FailedPages = FailedPages(entry.Document),
                File = entry.Staged ? entry.OriginalName : null,
                Text = entry.TextName,
                PageMarker = entry.TextName is null ? null : entry.Marker,
                TextBytes = entry.TextName is null ? null : entry.PageText?.LongLength,
                LeftOut = entry.LeftOut is { } leftOut ? Describe(leftOut, rules, entry.TextName is not null) : null,
                TextLeftOut = entry.TextLeftOut is { } textLeftOut ? Describe(textLeftOut, rules) : null,
            }),
        };
    }

    /// <summary>The name cut to a bounded stem, keeping its extension, so the staged names stay under the runtime's limit.</summary>
    private static string ShortName(string name)
    {
        string extension = Path.GetExtension(name);
        string stem = Path.GetFileNameWithoutExtension(name);
        return (stem.Length > MAX_NAME_STEM ? stem[..MAX_NAME_STEM] : stem) + extension;
    }

    private sealed class Entry(RunDocument document, string className, string originalName, string marker, byte[]? pageText)
    {
        public RunDocument Document { get; } = document;

        public string ClassName { get; } = className;

        public string OriginalName { get; } = originalName;

        public string Marker { get; } = marker;

        /// <summary>The page text as staged, UTF-8; null when no page has text.</summary>
        public byte[]? PageText { get; } = pageText;

        public string? TextName { get; set; }

        public RunDocumentLeftOut? TextLeftOut { get; set; }

        public bool Staged { get; set; }

        public RunDocumentLeftOut? LeftOut { get; set; }
    }
}
