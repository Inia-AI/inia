using AngleSharp.Dom;
using Bunit;
using IniaAi.Testing;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using MudBlazor.Services;

namespace IniaAi.WebApp.Tests.Components;

/// <summary>
/// MudBlazor names a data grid's header buttons "Sort" and "Column options" in every column, and
/// wwwroot/js/data-grid-accessibility.js puts the column's title into each name. The script finds the
/// buttons by MudBlazor's markup, so a MudBlazor update that moves them fails here rather than
/// silently in the browser. Each accessibility script also has to be loaded by the app.
/// </summary>
public class DataGridHeaderNameTests : BunitContext
{
    private const string WEB_APP_DIRECTORY = "IniaAi.WebApp";
    private const string SCRIPT_DIRECTORY = "wwwroot/js";
    private const string ACCESSIBILITY_SCRIPTS = "*-accessibility.js";
    private const string APP_RAZOR = "Components/App.razor";
    private const string COLUMN_HEADER = ".column-header";
    private const string OPTIONS = ".column-options";
    private const string SORT_BUTTON = ".column-header > .column-options button.sort-direction-icon";
    private const string COLUMN_OPTIONS_BUTTON = ".column-header > .column-options .mud-menu button";

    private sealed record Row(string Name, int Count);

    public DataGridHeaderNameTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _ = Services.AddMudServices();
    }

    [Fact]
    public void ASortableColumnHeader_HoldsTheButtonsTheScriptNames_BesideItsTitle()
    {
        _ = Render<MudPopoverProvider>();
        IRenderedComponent<MudDataGrid<Row>> grid = Render<MudDataGrid<Row>>(parameters => parameters
            .Add(p => p.Items, [new Row("Fund A", 1)])
            .Add(p => p.Columns, (RenderFragment)(builder =>
            {
                builder.OpenComponent<PropertyColumn<Row, string>>(0);
                builder.AddAttribute(1, nameof(PropertyColumn<Row, string>.Property), (System.Linq.Expressions.Expression<Func<Row, string>>)(row => row.Name));
                builder.AddAttribute(2, nameof(PropertyColumn<Row, string>.Title), "Name");
                builder.CloseComponent();
            })));

        IElement header = grid.Find(COLUMN_HEADER);
        Assert.Single(grid.FindAll(SORT_BUTTON));
        Assert.Single(grid.FindAll(COLUMN_OPTIONS_BUTTON));
        Assert.Equal("Name", TitleOf(header));
    }

    [Fact]
    public void EveryAccessibilityScript_IsLoadedByTheApp()
    {
        string webApp = Path.Combine(RepositoryRoot.Find(), WEB_APP_DIRECTORY);
        string app = File.ReadAllText(Path.Combine(webApp, APP_RAZOR));

        List<string> unloaded = [.. Directory
            .EnumerateFiles(Path.Combine(webApp, SCRIPT_DIRECTORY), ACCESSIBILITY_SCRIPTS)
            .Select(Path.GetFileName)
            .Where(script => !app.Contains($"@Assets[\"js/{script}\"]", StringComparison.Ordinal))
            .Select(script => script!)];

        Assert.True(unloaded.Count == 0, $"Accessibility scripts App.razor does not load:\n{string.Join('\n', unloaded)}");
    }

    private static string TitleOf(IElement columnHeader)
    {
        IElement copy = (IElement)columnHeader.Clone();
        foreach (IElement options in copy.QuerySelectorAll(OPTIONS).ToList())
        {
            options.Remove();
        }

        return copy.TextContent.Trim();
    }
}
