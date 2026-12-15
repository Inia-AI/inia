using AngleSharp.Dom;
using Bunit;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Domain.Entities.Workflows;
using IniaAi.Infrastructure.Persistence.Core.Contexts;
using IniaAi.WebApp.Components.Admin.Dialogs;
using IniaAi.WebApp.Components.Components;
using IniaAi.WebApp.Components.WorkflowTypes.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace IniaAi.WebApp.Tests.Components.WorkflowTypes;

/// <summary>
/// A dialog that refuses Create while required fields are empty says so under every empty field at
/// once: each reads as invalid and points at its own message. Focus then moves to the first of them;
/// bUnit cannot observe a MudInput taking focus, so the browser proof covers that step.
/// </summary>
public class RequiredDialogFieldsTests : SignedInRenderTest
{
    [Fact]
    public async Task AddWorkflowType_RefusesCreate_NamingEveryEmptyRequiredField()
    {
        IRenderedComponent<MudDialogProvider> dialogs = await OpenAsync<WorkflowTypeInfoDialog>(
            "Add Workflow Type",
            new DialogParameters<WorkflowTypeInfoDialog> { { d => d.WorkflowType, new WorkflowType() }, { d => d.IsNew, true } });

        await PressAsync(dialogs, "Create");

        AssertRefused(dialogs, ("ID", RequiredFields.ENTER_AN_ID), ("Name", RequiredFields.ENTER_A_NAME));
        Assert.Empty(Core().Set<WorkflowType>());
    }

    [Fact]
    public async Task AddWorkflowType_AnnouncesARefusalFromTheServer()
    {
        using (IServiceScope scope = Services.GetRequiredService<IServiceScopeFactory>().CreateScope())
        {
            CoreDbContext core = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
            _ = core.Add(new WorkflowType { Id = "Taken", Name = "Taken" });
            _ = await core.SaveChangesAsync(Xunit.TestContext.Current.CancellationToken);
        }

        IRenderedComponent<MudDialogProvider> dialogs = await OpenAsync<WorkflowTypeInfoDialog>(
            "Add Workflow Type",
            new DialogParameters<WorkflowTypeInfoDialog> { { d => d.WorkflowType, new WorkflowType() }, { d => d.IsNew, true } });
        await dialogs.InvokeAsync(() => Field(dialogs, "ID").Input("Taken"));
        await dialogs.InvokeAsync(() => Field(dialogs, "Name").Input("Another"));

        await PressAsync(dialogs, "Create");

        dialogs.WaitForAssertion(() => Assert.False(string.IsNullOrWhiteSpace(dialogs.Find(".mud-dialog [role=alert]").TextContent)));
    }

    [Fact]
    public async Task AddCategory_RefusesCreate_NamingEveryEmptyRequiredField()
    {
        IRenderedComponent<MudDialogProvider> dialogs = await OpenAsync<WorkflowTypeCategoryInfoDialog>(
            "Add Category",
            new DialogParameters<WorkflowTypeCategoryInfoDialog> { { d => d.Category, new WorkflowTypeCategory() }, { d => d.IsNew, true } });

        await PressAsync(dialogs, "Create");

        AssertRefused(dialogs, ("ID", RequiredFields.ENTER_AN_ID), ("Name", RequiredFields.ENTER_A_NAME));
    }

    [Fact]
    public async Task CreateTenant_RefusesCreate_NamingEveryEmptyRequiredField()
    {
        IRenderedComponent<MudDialogProvider> dialogs = await OpenAsync<TenantInfoDialog>(
            "Create Tenant",
            new DialogParameters<TenantInfoDialog> { { d => d.Organization, new Organization() }, { d => d.IsNew, true } });

        await PressAsync(dialogs, "Create");

        AssertRefused(dialogs, ("ID", RequiredFields.ENTER_AN_ID), ("Name", RequiredFields.ENTER_A_NAME));
    }

    [Fact]
    public async Task DuplicateWorkflowType_RefusesCreate_NamingEveryEmptyRequiredField()
    {
        IRenderedComponent<MudDialogProvider> dialogs = await OpenAsync<DuplicateWorkflowTypeDialog>(
            "Duplicate Workflow Type",
            new DialogParameters<DuplicateWorkflowTypeDialog> { { d => d.Source, new WorkflowType { Id = "Source", Name = "Source" } } });
        await dialogs.InvokeAsync(() => Field(dialogs, "New ID").Input(string.Empty));
        await dialogs.InvokeAsync(() => Field(dialogs, "Name").Input(string.Empty));

        await PressAsync(dialogs, "Duplicate");

        AssertRefused(dialogs, ("New ID", RequiredFields.ENTER_AN_ID), ("Name", RequiredFields.ENTER_A_NAME));
    }

    private async Task<IRenderedComponent<MudDialogProvider>> OpenAsync<TDialog>(string title, DialogParameters<TDialog> parameters)
        where TDialog : Microsoft.AspNetCore.Components.IComponent
    {
        _ = await SignInAsync("editor@inia.ai", Roles.USER, Roles.WORKFLOW_EDITOR, Roles.SUPER_ADMIN);
        IRenderedComponent<MudDialogProvider> dialogs = Render<MudDialogProvider>();
        IDialogService dialogService = Services.GetRequiredService<IDialogService>();
        await dialogs.InvokeAsync(() => dialogService.ShowAsync<TDialog>(title, parameters));
        dialogs.WaitForAssertion(() => Assert.NotEmpty(dialogs.FindAll(".mud-dialog input")));

        return dialogs;
    }

    private static async Task PressAsync(IRenderedComponent<MudDialogProvider> dialogs, string button)
    {
        await dialogs.PressAsync(() => dialogs.FindAll(".mud-dialog-actions button").Single(candidate => candidate.TextContent.Trim() == button));
    }

    private static void AssertRefused(IRenderedComponent<MudDialogProvider> dialogs, params (string Label, string Message)[] fields)
    {
        dialogs.WaitForAssertion(() =>
        {
            foreach ((string label, string message) in fields)
            {
                IElement input = Field(dialogs, label);
                Assert.Equal("true", input.GetAttribute("aria-invalid"));
                string describedBy = input.GetAttribute("aria-describedby") ?? string.Empty;
                Assert.Equal(message, string.Join(' ', describedBy.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(id => dialogs.Find($"[id='{id}']").TextContent.Trim())));
            }
        });
        Assert.NotEmpty(dialogs.FindAll(".mud-dialog"));
    }

    private static IElement Field(IRenderedComponent<MudDialogProvider> dialogs, string label)
    {
        return dialogs.FindAll(".mud-dialog .mud-input-control")
            .Single(control => control.QuerySelector("label")?.TextContent.Trim().TrimEnd('*') == label)
            .QuerySelector("input")!;
    }

    private CoreDbContext Core()
    {
        return Services.GetRequiredService<IServiceScopeFactory>().CreateScope().ServiceProvider.GetRequiredService<CoreDbContext>();
    }
}
