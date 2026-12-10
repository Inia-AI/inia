using IniaAi.Domain.Entities.UserManagement;
using MudBlazor;
using System.Security.Claims;

namespace IniaAi.WebApp.Components.WorkflowEditor.Common;

/// <summary>
/// The roles that open each workflow's designer page, and the icon of its tile. Every workflow
/// opens in the generic designer page for the editor roles, unless a module adds a page of its own
/// for the type. The pages gate on these roles and the Workflow Editors list checks the same ones,
/// so the list shows a tile only when its page opens.
/// </summary>
public sealed class DesignerPages
{
    public const string GENERIC_ROLES = Roles.EDITOR_ROLES;

    /// <summary>The place at the top of a designer page where the editor names the workflow it edits.</summary>
    public const string HEADING_SECTION = "designer-page-heading";

    public const string GENERIC_PAGE_NAME = "Workflow Editor";

    private const string PRODUCT_NAME = "Inia AI";

    private readonly Dictionary<string, ModuleDesignerPage> _modulePages;

    public DesignerPages(IEnumerable<ModuleDesignerPage> modulePages)
    {
        _modulePages = modulePages.ToDictionary(page => page.WorkflowTypeId, StringComparer.Ordinal);
    }

    public string RolesFor(string workflowTypeId)
    {
        return _modulePages.TryGetValue(workflowTypeId, out ModuleDesignerPage? page) ? page.Roles : GENERIC_ROLES;
    }

    public string IconFor(string workflowTypeId)
    {
        return _modulePages.TryGetValue(workflowTypeId, out ModuleDesignerPage? page) ? page.Icon : Icons.Material.Outlined.Description;
    }

    public bool CanOpen(ClaimsPrincipal user, string workflowTypeId)
    {
        return Roles.HeldBy(user, RolesFor(workflowTypeId));
    }

    /// <summary>
    /// A designer page's browser title. The workflow's name leads once it has loaded, so editor tabs
    /// tell apart by their first words; until then the page's own name leads.
    /// </summary>
    public static string Title(string pageName, string? workflowName = null)
    {
        return workflowName is null ? $"{pageName} - {PRODUCT_NAME}" : $"{workflowName} - {pageName} - {PRODUCT_NAME}";
    }
}
