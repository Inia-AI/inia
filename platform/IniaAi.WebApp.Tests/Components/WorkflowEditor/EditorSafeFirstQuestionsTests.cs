using Bunit;
using IniaAi.Domain.Entities.Workflows;
using IniaAi.Domain.Serialization;
using IniaAi.Infrastructure.Persistence.Core.Contexts;
using IniaAi.WebApp.Components.Components;
using IniaAi.WebApp.Components.WorkflowEditor.Pages;
using IniaAi.WebApp.Tests.Components.Shared;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace IniaAi.WebApp.Tests.Components.WorkflowEditor;

/// <summary>
/// The editor's questions that replace its content or export a bundle while it holds unsaved
/// changes open with focus on the answer that changes nothing: one Enter keeps the content on screen,
/// and on the export question one Enter exports the last saved version without saving. Its Save, then
/// export saves through the database's transactions, which this fixture's in-memory store refuses,
/// so the browser proof covers that answer.
/// </summary>
public class EditorSafeFirstQuestionsTests : DesignerPageOpeningTest
{
    private const string WORKFLOW_TYPE_ID = "QA-questions";
    private const string WORKFLOW_FILE_ACCEPT = ".sequence, .workflow";
    private const string REPLACE = "Replace the editor content";
    private const string EXPORT_BUNDLE = "Export bundle";
    private const string EXPORT_LAST_SAVED = "Export last saved";
    private const string SAVE_THEN_EXPORT = "Save, then export";
    private const string UPLOAD_CANCELLED = "Upload cancelled — this workflow is unchanged.";
    private const string DOWNLOAD = "downloadFile";
    private const string UPLOADED_SECTION = "QA uploaded section";
    private const string UPLOADED = "Workflow uploaded successfully";

    public EditorSafeFirstQuestionsTests(ITestOutputHelper output)
        : base(output)
    {
    }

    [Fact]
    public async Task ReplaceTheEditorContent_OpensOnCancel_AndNeitherEnterNorEscapeReplacesIt()
    {
        IRenderedComponent<MudDialogProvider> dialogs = Render<MudDialogProvider>();
        IRenderedComponent<WorkflowDesignerPage> page = await OpenEditorAsync();

        Task upload = UploadAsync(page, dialogs);
        await SafeFirstPrompt.PressEnterAsync(dialogs, "Cancel");
        await upload;
        upload = UploadAsync(page, dialogs);
        await SafeFirstPrompt.CloseWithoutAChoiceAsync(dialogs);
        await upload;

        Assert.Contains(UPLOAD_CANCELLED, Messages(Severity.Info));
        Assert.DoesNotContain(UPLOADED_SECTION, page.Markup, StringComparison.Ordinal);

        upload = UploadAsync(page, dialogs);
        await dialogs.PressAsync(() => Button(dialogs, REPLACE));
        await upload;

        page.WaitForAssertion(() => Assert.Contains(UPLOADED_SECTION, page.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExportWithUnsavedChanges_OpensOnExportLastSaved_WhichExportsWithoutSaving_AndCancelDoesNothing()
    {
        IRenderedComponent<MudDialogProvider> dialogs = Render<MudDialogProvider>();
        IRenderedComponent<WorkflowDesignerPage> page = await OpenEditorAsync();
        Task upload = UploadAsync(page, dialogs);
        await dialogs.PressAsync(() => Button(dialogs, REPLACE));
        await upload;
        page.WaitForAssertion(() => Assert.Contains(UPLOADED, Messages(Severity.Success)));

        await page.PressAsync(() => Button(page, EXPORT_BUNDLE));
        await SafeFirstPrompt.PressEnterAsync(dialogs, EXPORT_LAST_SAVED);

        page.WaitForAssertion(() => Assert.Equal(1, Downloads()));
        Assert.Equal(1, SavedVersions());

        await page.PressAsync(() => Button(page, EXPORT_BUNDLE));
        await SafeFirstPrompt.CloseWithoutAChoiceAsync(dialogs);

        Assert.Equal(1, Downloads());
        Assert.Equal(1, SavedVersions());

        await page.PressAsync(() => Button(page, EXPORT_BUNDLE));
        dialogs.WaitForAssertion(() => Assert.NotNull(Button(dialogs, SAVE_THEN_EXPORT)));
        await dialogs.PressAsync(() => Button(dialogs, SafeFirstQuestion.CANCEL));
        dialogs.WaitForAssertion(() => Assert.Empty(dialogs.FindAll(".mud-message-box")));

        Assert.Equal(1, Downloads());
        Assert.Equal(1, SavedVersions());
    }

    private async Task<IRenderedComponent<WorkflowDesignerPage>> OpenEditorAsync()
    {
        IRenderedComponent<WorkflowDesignerPage> page = await OpenAsync<WorkflowDesignerPage>(
            WORKFLOW_TYPE_ID,
            parameters => parameters.Add(p => p.WorkflowTypeId, WORKFLOW_TYPE_ID),
            SeedSavedVersionAsync);
        page.WaitForAssertion(() => Assert.Contains("Last saved", page.Markup, StringComparison.Ordinal));

        return page;
    }

    // The upload waits for the answer to the question it opens, so it runs beside the test, which
    // answers the question and then awaits the upload. MudFileUpload adds a fresh input after each
    // upload, and the newest one takes the next file.
    private static Task UploadAsync(IRenderedComponent<WorkflowDesignerPage> page, IRenderedComponent<MudDialogProvider> dialogs)
    {
        Workflow uploaded = new("Uploaded") { Title = "Uploaded", WorkflowTypeId = WORKFLOW_TYPE_ID };
        _ = new Section(UPLOADED_SECTION, uploaded) { Title = UPLOADED_SECTION };
        IRenderedComponent<InputFile> input = page.FindComponents<InputFile>()
            .Last(candidate => candidate.Instance.AdditionalAttributes?.TryGetValue("accept", out object? accept) == true
                && Equals(accept, WORKFLOW_FILE_ACCEPT));

        Task upload = Task.Run(() => input.UploadFiles(InputFileContent.CreateFromText(uploaded.ToExportJson(), "uploaded.workflow")));
        dialogs.WaitForAssertion(() => Assert.NotEmpty(dialogs.FindAll(".mud-message-box")));

        return upload;
    }

    private int Downloads()
    {
        return JSInterop.Invocations.Count(invocation => invocation.Identifier == DOWNLOAD);
    }

    private List<string> Messages(Severity severity)
    {
        return [.. Services.GetRequiredService<ISnackbar>().ShownSnackbars
            .Where(snackbar => snackbar.Severity == severity)
            .Select(snackbar => snackbar.Message ?? string.Empty)];
    }

    private int SavedVersions()
    {
        using IServiceScope scope = Services.GetRequiredService<IServiceScopeFactory>().CreateScope();
        CoreDbContext core = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

        return core.Set<WorkflowVersion>().Count(version => version.WorkflowTypeId == WORKFLOW_TYPE_ID);
    }

    private async Task SeedSavedVersionAsync()
    {
        Workflow content = new(WORKFLOW_TYPE_ID) { WorkflowTypeId = WORKFLOW_TYPE_ID };
        using IServiceScope scope = Services.GetRequiredService<IServiceScopeFactory>().CreateScope();
        CoreDbContext core = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        WorkflowCanonicalizer canonicalizer = new();
        _ = core.Add(new WorkflowVersion
        {
            WorkflowTypeId = WORKFLOW_TYPE_ID,
            ContentHash = canonicalizer.ComputeContentHash(content),
            CreatedByUserId = "system",
            CreatedAt = DateTime.UtcNow.AddMinutes(-5),
            WorkflowJson = canonicalizer.ToCanonicalJson(content),
        });
        _ = await core.SaveChangesAsync(Xunit.TestContext.Current.CancellationToken);
    }
}
