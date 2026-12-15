using IniaAi.Testing;
using System.Text.RegularExpressions;

namespace IniaAi.WebApp.Tests.Components;

/// <summary>
/// A label names its field only when its for= matches the field's id. Without the id a screen reader
/// names the field by its placeholder, and a click on the label does not reach the field, as the
/// Account pages did.
/// </summary>
public partial class LabelTargetTests
{
    private const string WEB_APP_DIRECTORY = "IniaAi.WebApp";

    [GeneratedRegex("""<label\b[^>]*?\bfor="(?<target>[^"@]+)"[^>]*>""")]
    private static partial Regex LabelFor();

    [GeneratedRegex("""\bid="(?<id>[^"]+)""")]
    private static partial Regex Id();

    [Fact]
    public void EveryLabelFor_NamesAFieldOnTheSamePage()
    {
        string webApp = Path.Combine(RepositoryRoot.Find(), WEB_APP_DIRECTORY);

        List<string> unmatched = [.. Directory
            .EnumerateFiles(webApp, "*.razor", SearchOption.AllDirectories)
            .SelectMany(path => UnmatchedTargets(File.ReadAllText(path))
                .Select(target => $"{Path.GetRelativePath(webApp, path)}: <label for=\"{target}\"> has no element with id=\"{target}\""))];

        Assert.True(unmatched.Count == 0, $"Labels that name no field:\n{string.Join('\n', unmatched)}");
    }

    [Fact]
    public void TheScan_PairsALabelWithTheFieldThatCarriesItsId()
    {
        const string MARKUP = """
            <InputText id="phone-number" @bind-Value="Input.PhoneNumber" />
            <label for="phone-number" class="form-label">Phone number</label>
            <input type="text" disabled />
            <label class="form-label" for="username">Username</label>
            <label for="@FieldId">Dynamic</label>
            """;

        Assert.Equal(["username"], UnmatchedTargets(MARKUP));
    }

    private static IEnumerable<string> UnmatchedTargets(string markup)
    {
        HashSet<string> ids = [.. Id().Matches(markup).Select(match => match.Groups["id"].Value)];

        return LabelFor().Matches(markup)
            .Select(match => match.Groups["target"].Value)
            .Where(target => !ids.Contains(target));
    }
}
