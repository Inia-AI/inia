using AngleSharp.Dom;
using Bunit;
using IniaAi.Domain.Enums;
using IniaAi.FileFormats.Word;
using IniaAi.Testing.Documents;
using IniaAi.WebApp.Components.WorkflowEditor.Pages;

namespace IniaAi.WebApp.Tests.Components.WorkflowEditor;

/// <summary>
/// The Report Layout tab says which exported documents its settings shape, so it names only a format
/// that a finished report can be exported to: one the platform registers a report writer for.
/// </summary>
public class ReportLayoutTabTests : DesignerPageOpeningTest
{
    private const string WORKFLOW_TYPE_ID = "QA-layout";
    private const string REPORT_LAYOUT = "Report Layout";

    private static readonly Dictionary<ExportFormat, string> _namesOnScreen = new()
    {
        [ExportFormat.Word] = "Word",
        [ExportFormat.Pdf] = "PDF",
        [ExportFormat.Markdown] = "Markdown",
    };

    public ReportLayoutTabTests(ITestOutputHelper output)
        : base(output)
    {
    }

    [Fact]
    public async Task TheTab_NamesOnlyFormatsAReportCanBeExportedTo()
    {
        IReadOnlySet<ExportFormat> exported = ReportFileFormats.ByFormat(FileFormatsUnderTest.ReportWriters).Keys.ToHashSet();
        IRenderedComponent<WorkflowDesignerPage> page = await OpenAsync<WorkflowDesignerPage>(
            WORKFLOW_TYPE_ID,
            parameters => parameters.Add(p => p.WorkflowTypeId, WORKFLOW_TYPE_ID));
        page.WaitForAssertion(() => Assert.NotNull(Tab(page)));

        await page.InvokeAsync(() => Tab(page)!.Click());

        page.WaitForAssertion(() => Assert.Contains("Page Orientation", page.Markup, StringComparison.Ordinal));
        string tabText = page.Find(".mud-tabs-panels").TextContent;
        List<ExportFormat> named = [.. Enum.GetValues<ExportFormat>().Where(format => tabText.Contains(_namesOnScreen[format], StringComparison.Ordinal))];
        Assert.NotEmpty(named);
        Assert.All(named, format => Assert.Contains(format, exported));
    }

    private static IElement? Tab(IRenderedComponent<WorkflowDesignerPage> page)
    {
        return page.FindAll(".mud-tab").FirstOrDefault(tab => tab.TextContent.Trim() == REPORT_LAYOUT);
    }
}
