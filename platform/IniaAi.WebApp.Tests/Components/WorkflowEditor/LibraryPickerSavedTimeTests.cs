using Bunit;
using IniaAi.Domain.Entities.SharedComponents;
using IniaAi.Domain.Entities.SharedComponents.Enums;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Infrastructure.Persistence.Core.Contexts;
using IniaAi.WebApp.Components.WorkflowEditor.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using ContractsKind = IniaAi.WebApi.Contracts.Enums.SharedComponentKind;

namespace IniaAi.WebApp.Tests.Components.WorkflowEditor;

/// <summary>
/// The From Library… picker says when each component was last saved in the one style the admin app
/// prints a saved time in, the style of the Component Library's Updated column.
/// </summary>
public class LibraryPickerSavedTimeTests : SignedInRenderTest
{
    private const string COMPONENT_NAME = "Net asset value reader";

    [Fact]
    public async Task EachComponent_ShowsWhenItWasLastSaved_InTheOneSavedTimeStyle()
    {
        _ = await SignInAsync("editor@inia.ai", Roles.USER, Roles.WORKFLOW_EDITOR);
        using (IServiceScope scope = Services.GetRequiredService<IServiceScopeFactory>().CreateScope())
        {
            CoreDbContext core = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
            var component = new SharedComponent { Kind = SharedComponentKind.Block, Name = COMPONENT_NAME };
            _ = core.Add(component);
            _ = core.Add(new SharedComponentVersion
            {
                SharedComponentId = component.Id,
                SequenceNumber = 1,
                ContentHash = new string('a', 64),
                CreatedByUserId = "user-1",
            });
            _ = await core.SaveChangesAsync(Xunit.TestContext.Current.CancellationToken);
        }

        IRenderedComponent<MudDialogProvider> dialogs = Render<MudDialogProvider>();
        IDialogService service = Services.GetRequiredService<IDialogService>();
        var parameters = new DialogParameters<LibraryPickerDialog> { { dialog => dialog.Kind, ContractsKind.Block } };
        _ = await dialogs.InvokeAsync(() => service.ShowAsync<LibraryPickerDialog>("Insert a Library block", parameters));

        dialogs.WaitForAssertion(() => Assert.Contains(COMPONENT_NAME, dialogs.Markup, StringComparison.Ordinal));
        Assert.Contains(
            dialogs.FindAll(".mud-typography-caption"),
            caption => System.Text.RegularExpressions.Regex.IsMatch(caption.TextContent.Trim(), SavedTimeStyle.PATTERN));
    }
}
