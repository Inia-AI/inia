using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using IniaAi.Testing;
using IniaAi.WebApp.Components.WorkflowEditor.Pages;

namespace IniaAi.WebApp.Tests.Components.WorkflowEditor;

/// <summary>
/// The editor's floating save, export and download buttons never move. The map and the editor that
/// scroll beneath them keep room below their last item, measured from where the buttons sit, so the
/// last section or block can scroll clear of them.
/// </summary>
public partial class FloatingButtonClearanceTests : DesignerPageOpeningTest
{
    private const string WORKFLOW_TYPE_ID = "Corp";
    private const string APP_CSS = "IniaAi.WebApp/wwwroot/app.css";
    private const string CLEARANCE = "padding-bottom: var(--editor-fab-clearance)";
    private const string CLEARANCE_FROM_THE_BUTTONS = "--editor-fab-clearance: calc(var(--editor-fab-bottom) + var(--editor-fab-size))";
    private const string BUTTON_OFFSET = "bottom: var(--editor-fab-bottom)";
    private const string MAP_CONTENT = ".mud-card.workflow-map-sticky > .mud-card-content";
    private const string EDITOR_ROOT = ".workflow-editor-root";

    public FloatingButtonClearanceTests(ITestOutputHelper output)
        : base(output)
    {
    }

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex CssComment();

    [GeneratedRegex(@"(?<selectors>[^{}]+)\{(?<declarations>[^{}]*)\}")]
    private static partial Regex CssRule();

    [Theory]
    [InlineData(MAP_CONTENT)]
    [InlineData(EDITOR_ROOT)]
    public async Task WhatScrollsUnderTheFloatingButtons_KeepsRoomBelowItsLastItem(string selector)
    {
        string css = CssComment().Replace(File.ReadAllText(Path.Combine(RepositoryRoot.Find(), APP_CSS)), string.Empty);

        IRenderedComponent<WorkflowDesignerPage> page = await OpenAsync<WorkflowDesignerPage>(WORKFLOW_TYPE_ID, parameters => parameters
            .Add(p => p.WorkflowTypeId, WORKFLOW_TYPE_ID));
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(SAVE_BUTTON)));

        Assert.Contains(CLEARANCE, Declarations(css, selector), StringComparison.Ordinal);
        Assert.NotEmpty(page.FindAll(selector));
        Assert.Contains(CLEARANCE_FROM_THE_BUTTONS, css, StringComparison.Ordinal);
        Assert.Contains(page.FindAll("style"), ButtonStyleSitsAtTheClearanceOffset);
    }

    private static string Declarations(string css, string selector)
    {
        return string.Concat(CssRule().Matches(css)
            .Where(rule => rule.Groups["selectors"].Value.Split(',').Any(part => part.Trim() == selector))
            .Select(rule => rule.Groups["declarations"].Value));
    }

    private static bool ButtonStyleSitsAtTheClearanceOffset(IElement style)
    {
        return style.TextContent.Contains(SAVE_BUTTON, StringComparison.Ordinal)
            && style.TextContent.Contains(BUTTON_OFFSET, StringComparison.Ordinal);
    }
}
