using AngleSharp.Dom;
using Bunit;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Domain.Entities.Workflows;
using IniaAi.WebApi.Contracts.Responses.WorkflowVersions;
using IniaAi.WebApp.Components.WorkflowEditor.Pages;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using System.Text.Json;

namespace IniaAi.WebApp.Tests.Components.WorkflowEditor;

/// <summary>
/// The Compare deployments page takes deployment reports from its button or dropped anywhere from the
/// buttons down, names a file that is not a report or is already loaded, and compares only once two
/// deployments' reports are in.
/// </summary>
public class CrossInstanceCompareTests : SignedInRenderTest
{
    private const string WORKFLOW_FILE = "HedgeFundsMonitoring-workflow.workflow";
    private const string EMPTY_STATE = "No deployment reports loaded yet.";
    private const string DROP_HERE = "Drop or add this deployment's report and at least one other to start comparing.";
    private const string ONE_MORE = "Drop or add the report of one more deployment to compare.";
    private const string DROP_AREA = ".compare-drop-area";
    private const string DROP_TARGET = ".compare-drop-target";
    private const string FILE_INPUT = "input[type=file]";

    [Fact]
    public async Task AWorkflowFile_IsNamedAndLeftOut_AndTheReportsAfterItStillCompare()
    {
        _ = await SignInAsync("editor@example.test", Roles.USER, Roles.WORKFLOW_EDITOR);
        IRenderedComponent<CrossInstanceCompare> page = RenderInApp<CrossInstanceCompare>();
        string workflowFile = new Workflow("Hedge Funds Monitoring") { Title = "Hedge Funds Monitoring" }.ToExportJson();

        Upload(page, InputFileContent.CreateFromText(workflowFile, WORKFLOW_FILE));

        page.WaitForAssertion(() => Assert.Contains(Warnings(), message => message.Contains(WORKFLOW_FILE, StringComparison.Ordinal)));
        Assert.Contains(EMPTY_STATE, page.Markup);

        Upload(
            page,
            InputFileContent.CreateFromText(Report("this-deploy"), "this.json"),
            InputFileContent.CreateFromText(Report("other-deploy"), "other.json"));

        page.WaitForAssertion(() => Assert.Contains("Comparing 2 deployment(s) across 1 workflow(s)", page.Markup));
    }

    [Fact]
    public async Task AReportDraggedOverThePage_IsTakenByTheFileInput_SpreadOverTheArea()
    {
        _ = await SignInAsync("editor@example.test", Roles.USER, Roles.WORKFLOW_EDITOR);
        IRenderedComponent<CrossInstanceCompare> page = RenderInApp<CrossInstanceCompare>();
        Assert.Contains(DROP_HERE, page.Markup, StringComparison.Ordinal);
        Assert.True(page.Find(FILE_INPUT).HasAttribute("hidden"));

        await page.InvokeAsync(() => page.Find(DROP_TARGET).DragEnter());

        IElement input = page.Find(FILE_INPUT);
        Assert.False(input.HasAttribute("hidden"));
        Assert.Contains("mud-file-upload-dragover", input.ClassList);
        Assert.NotNull(input.Closest(DROP_AREA)?.QuerySelector(DROP_TARGET));

        Upload(
            page,
            InputFileContent.CreateFromText(Report("this-deploy"), "this.json"),
            InputFileContent.CreateFromText(Report("other-deploy"), "other.json"));

        page.WaitForAssertion(() => Assert.Contains("Comparing 2 deployment(s) across 1 workflow(s)", page.Markup));
        Assert.True(page.Find(FILE_INPUT).HasAttribute("hidden"));
    }

    [Fact]
    public async Task ADragThatLeavesWithoutADrop_HidesTheFileInputAtTheNextPointerMove()
    {
        _ = await SignInAsync("editor@example.test", Roles.USER, Roles.WORKFLOW_EDITOR);
        IRenderedComponent<CrossInstanceCompare> page = RenderInApp<CrossInstanceCompare>();
        await page.InvokeAsync(() => page.Find(DROP_TARGET).DragEnter());
        Assert.False(page.Find(FILE_INPUT).HasAttribute("hidden"));

        await page.InvokeAsync(() => page.Find(FILE_INPUT).PointerOver());

        Assert.True(page.Find(FILE_INPUT).HasAttribute("hidden"));
    }

    [Fact]
    public async Task OneReport_AsksForASecond_AndShowsNoComparison()
    {
        _ = await SignInAsync("editor@example.test", Roles.USER, Roles.WORKFLOW_EDITOR);
        IRenderedComponent<CrossInstanceCompare> page = RenderInApp<CrossInstanceCompare>();

        Upload(page, InputFileContent.CreateFromText(Report("this-deploy"), "this.json"));

        page.WaitForAssertion(() => Assert.Contains("The report from this-deploy is loaded.", page.Markup, StringComparison.Ordinal));
        Assert.Contains(ONE_MORE, page.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Comparing 1 deployment(s)", page.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Up to date", page.Markup, StringComparison.Ordinal);
        Assert.Empty(page.FindAll("table"));

        Upload(page, InputFileContent.CreateFromText(Report("other-deploy"), "other.json"));

        page.WaitForAssertion(() => Assert.Contains("Comparing 2 deployment(s) across 1 workflow(s)", page.Markup));
        Assert.Equal(2, page.FindAll("tbody td").Count(cell => cell.TextContent.Contains("Up to date", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task AReportAddedAgain_IsNamedAsAlreadyInTheComparison_AndTheComparisonStaysAsItWas()
    {
        _ = await SignInAsync("editor@example.test", Roles.USER, Roles.WORKFLOW_EDITOR);
        IRenderedComponent<CrossInstanceCompare> page = RenderInApp<CrossInstanceCompare>();
        Upload(
            page,
            InputFileContent.CreateFromText(Report("this-deploy"), "this.json"),
            InputFileContent.CreateFromText(Report("other-deploy"), "other.json"));
        page.WaitForAssertion(() => Assert.Contains("Comparing 2 deployment(s) across 1 workflow(s)", page.Markup));

        Upload(page, InputFileContent.CreateFromText(Report("this-deploy"), "this-again.json"));

        page.WaitForAssertion(() => Assert.Contains(
            "this-again.json is already in the comparison, so nothing changed.",
            Messages(Severity.Info)));
        Assert.Contains("Comparing 2 deployment(s) across 1 workflow(s)", page.Markup);
        Assert.Empty(Warnings());
    }

    [Fact]
    public async Task ASecondDeploymentWithTheSameName_IsStillShownUnderADistinctName_AndItsReAddIsADuplicate()
    {
        _ = await SignInAsync("editor@example.test", Roles.USER, Roles.WORKFLOW_EDITOR);
        IRenderedComponent<CrossInstanceCompare> page = RenderInApp<CrossInstanceCompare>();
        string later = Report("shared-host", new DateTime(2026, 10, 20, 12, 0, 0, DateTimeKind.Utc));
        Upload(page, InputFileContent.CreateFromText(Report("shared-host"), "first.json"), InputFileContent.CreateFromText(later, "second.json"));
        page.WaitForAssertion(() => Assert.Contains("Comparing 2 deployment(s) across 1 workflow(s)", page.Markup));
        Assert.Contains(Warnings(), message => message.Contains("'shared-host (2)'", StringComparison.Ordinal));

        Upload(page, InputFileContent.CreateFromText(later, "second-again.json"));

        page.WaitForAssertion(() => Assert.Contains("second-again.json is already in the comparison, so nothing changed.", Messages(Severity.Info)));
        Assert.Contains("Comparing 2 deployment(s) across 1 workflow(s)", page.Markup);
    }

    private static void Upload(IRenderedComponent<CrossInstanceCompare> page, params InputFileContent[] files)
    {
        page.FindComponent<InputFile>().UploadFiles(files);
    }

    private IEnumerable<string> Warnings()
    {
        return Messages(Severity.Warning);
    }

    private List<string> Messages(Severity severity)
    {
        return [.. Services.GetRequiredService<ISnackbar>().ShownSnackbars
            .Where(snackbar => snackbar.Severity == severity)
            .Select(snackbar => snackbar.Message ?? string.Empty)];
    }

    private static string Report(string instanceName, DateTime? generatedUtc = null)
    {
        return JsonSerializer.Serialize(new CurrencyCardDto(
            instanceName,
            generatedUtc ?? new DateTime(2026, 10, 19, 12, 0, 0, DateTimeKind.Utc),
            [new CurrencyCardEntryDto("HedgeFundsMonitoring", "v1", "hash-1", "abc123", new DateTime(2026, 10, 18, 12, 0, 0, DateTimeKind.Utc), "user-1", "Editor", ["hash-1"])]));
    }
}
