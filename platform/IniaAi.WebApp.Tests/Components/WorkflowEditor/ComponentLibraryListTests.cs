using AngleSharp.Dom;
using Bunit;
using IniaAi.Domain.Entities.SharedComponents;
using IniaAi.Domain.Entities.SharedComponents.Enums;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Infrastructure.Persistence.Core.Contexts;
using IniaAi.WebApp.Components.Components;
using IniaAi.WebApp.Components.WorkflowEditor.Pages;
using Microsoft.Extensions.DependencyInjection;

namespace IniaAi.WebApp.Tests.Components.WorkflowEditor;

public class ComponentLibraryListTests : SignedInRenderTest
{
    private const string EDITOR = "editor@inia.ai";
    private const string COMPONENT_NAME = "Net asset value reader";
    private const string RETIRED_COMPONENT_NAME = "Old net asset value reader";
    private const string EMPTY_CATEGORY = "Extraction";
    private const string USED_CATEGORY = "Utilities";
    private const string CLEAR_FILTERS = "Clear filters";

    [Fact]
    public async Task AnEmptyCategory_CountsTheOneComponentInTheSingular_AndOffersToClearIt()
    {
        IRenderedComponent<ComponentLibrary> library = await OpenLibraryAsync();

        await library.PressAsync(() => CategoryOption(library, EMPTY_CATEGORY));

        library.WaitForAssertion(() => Assert.Contains(
            "No components match the current filters. Clear them to see all 1 component.",
            Squash(library.Find("[role=status]").TextContent),
            StringComparison.Ordinal));

        await library.PressAsync(() => Button(library, CLEAR_FILTERS));

        library.WaitForAssertion(() => Assert.Equal([COMPONENT_NAME], ComponentLinks(library).Select(link => link.TextContent.Trim())));
        Assert.Equal("true", CategoryOption(library, "All components").GetAttribute("aria-selected"));
    }

    [Fact]
    public async Task TheSelectedCategory_ShowsAmongTheActiveFilters_AndItsChipClearsIt()
    {
        IRenderedComponent<ComponentLibrary> library = await OpenLibraryAsync();

        await library.PressAsync(() => CategoryOption(library, EMPTY_CATEGORY));

        IElement chip = library.WaitForElement(".library-active-filters .mud-chip");
        Assert.Contains($"Category: {EMPTY_CATEGORY}", chip.TextContent, StringComparison.Ordinal);

        await library.PressAsync(() => library.Find(".library-active-filters .mud-chip-close-button"));

        library.WaitForAssertion(() => Assert.Single(ComponentLinks(library)));
        Assert.Empty(library.FindAll(".library-active-filters"));
    }

    [Fact]
    public async Task AnActiveFilterChip_HasARemoveButtonInTheTabOrder_ThatNamesTheFilterAndClearsIt()
    {
        IRenderedComponent<ComponentLibrary> library = await OpenLibraryAsync();

        await library.PressAsync(() => CategoryOption(library, USED_CATEGORY));

        IElement remove = library.WaitForElement(".library-active-filters button");
        Assert.All(library.FindAll(".library-active-filters button"), control =>
            Assert.NotEqual("-1", control.GetAttribute("tabindex")));
        Assert.Equal($"Remove filter: Category: {USED_CATEGORY}", remove.GetAttribute("aria-label"));

        await library.PressAsync(() => library.Find(".library-active-filters button"));

        library.WaitForAssertion(() => Assert.Empty(library.FindAll(".library-active-filters")));
        Assert.Equal("true", CategoryOption(library, "All components").GetAttribute("aria-selected"));
        Assert.Single(ComponentLinks(library));
        JSRuntimeInvocation handOff = Assert.Single(JSInterop.Invocations, invocation => invocation.Identifier == RemovableChip.FOCUS_AFTER_REMOVAL_JS);
        Assert.Equal("Filters", library.Find((string)handOff.Arguments[1]!).TextContent.Trim());
    }

    [Fact]
    public async Task EachCategory_IsAnOptionThatSaysWhetherItIsChosen()
    {
        IRenderedComponent<ComponentLibrary> library = await OpenLibraryAsync();

        await library.PressAsync(() => CategoryOption(library, EMPTY_CATEGORY));
        library.WaitForAssertion(() => Assert.Empty(ComponentLinks(library)));

        await library.PressAsync(() => CategoryOption(library, USED_CATEGORY));

        library.WaitForAssertion(() => Assert.Single(ComponentLinks(library)));
        Assert.Equal("true", CategoryOption(library, USED_CATEGORY).GetAttribute("aria-selected"));
        Assert.Equal("false", CategoryOption(library, EMPTY_CATEGORY).GetAttribute("aria-selected"));
    }

    [Fact]
    public async Task TheKindChips_SayWhichIsChosen_AndTheToggles_SayWhetherTheirPanelIsOpen()
    {
        IRenderedComponent<ComponentLibrary> library = await OpenLibraryAsync();

        await library.PressAsync(() => Button(library, "Blocks"));
        await library.PressAsync(() => Button(library, "Filters"));

        library.WaitForAssertion(() => Assert.Equal("true", Button(library, "Blocks").GetAttribute("aria-pressed")));
        Assert.Equal("false", Button(library, "All").GetAttribute("aria-pressed"));
        Assert.Equal("true", Button(library, "Filters").GetAttribute("aria-expanded"));
        Assert.Equal("false", Button(library, "Suggestions").GetAttribute("aria-expanded"));
    }

    [Fact]
    public async Task ACategoryCount_IsTheNumberOfComponentsItOpens_SoARetiredOneCountsOnlyWhileShown()
    {
        IRenderedComponent<ComponentLibrary> library = await OpenLibraryAsync(withRetiredComponent: true);

        Assert.Equal("1", CountOf(library, "All components"));
        Assert.Equal("1", CountOf(library, USED_CATEGORY));

        await library.PressAsync(() => Button(library, "Filters"));
        library.FindAll("label").Single(label => label.TextContent.Contains("Show retired", StringComparison.Ordinal))
            .QuerySelector("input")!.Change(true);

        library.WaitForAssertion(() => Assert.Equal("2", CountOf(library, "All components")));
        Assert.Equal("2", CountOf(library, USED_CATEGORY));
        Assert.Equal(2, ComponentLinks(library).Count);
    }

    [Fact]
    public async Task TheUpdatedCell_ReadsInTheOneSavedTimeStyle()
    {
        IRenderedComponent<ComponentLibrary> library = await OpenLibraryAsync();

        string updated = library.Find("td[data-label='Updated']").TextContent.Trim();

        Assert.Matches(SavedTimeStyle.PATTERN, updated);
    }

    [Fact]
    public async Task EachComponentRow_HoldsALinkToTheComponentsPage()
    {
        IRenderedComponent<ComponentLibrary> library = await OpenLibraryAsync();

        IElement link = Assert.Single(ComponentLinks(library));

        Assert.Equal(COMPONENT_NAME, link.TextContent.Trim());
        Assert.StartsWith("/library/", link.GetAttribute("href"), StringComparison.Ordinal);
    }

    private async Task<IRenderedComponent<ComponentLibrary>> OpenLibraryAsync(bool withRetiredComponent = false)
    {
        _ = await SignInAsync(EDITOR, Roles.USER, Roles.WORKFLOW_EDITOR);
        using (IServiceScope scope = Services.GetRequiredService<IServiceScopeFactory>().CreateScope())
        {
            CoreDbContext core = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
            var used = new SharedComponentCategory { Name = USED_CATEGORY, DisplayOrder = 2 };
            _ = core.Add(new SharedComponentCategory { Name = EMPTY_CATEGORY, DisplayOrder = 1 });
            _ = core.Add(used);
            var component = new SharedComponent { Kind = SharedComponentKind.Block, Name = COMPONENT_NAME, CategoryId = used.Id };
            _ = core.Add(component);
            _ = core.Add(new SharedComponentVersion
            {
                SharedComponentId = component.Id,
                SequenceNumber = 1,
                ContentHash = new string('a', 64),
                CreatedByUserId = "user-1",
            });
            if (withRetiredComponent)
            {
                _ = core.Add(new SharedComponent
                {
                    Kind = SharedComponentKind.Block,
                    Name = RETIRED_COMPONENT_NAME,
                    CategoryId = used.Id,
                    State = SharedComponentState.Retired,
                });
            }

            _ = await core.SaveChangesAsync();
        }

        IRenderedComponent<ComponentLibrary> library = RenderInApp<ComponentLibrary>();
        library.WaitForAssertion(() => Assert.NotEmpty(library.FindAll("[role=option]")));

        return library;
    }

    private static IElement CategoryOption(IRenderedComponent<ComponentLibrary> library, string name)
    {
        return library.FindAll("[role=option]").Single(option => option.QuerySelector("span")?.TextContent.Trim() == name);
    }

    private static string CountOf(IRenderedComponent<ComponentLibrary> library, string category)
    {
        return CategoryOption(library, category).QuerySelectorAll("span")[1].TextContent.Trim();
    }

    private static string Squash(string text)
    {
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static IReadOnlyList<IElement> ComponentLinks(IRenderedComponent<ComponentLibrary> library)
    {
        return library.FindAll("td a[href^='/library/']");
    }
}
