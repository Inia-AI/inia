using IniaAi.Testing;
using System.Text.RegularExpressions;

namespace IniaAi.WebApp.Tests.Components;

/// <summary>
/// MudBlazor's message box puts keyboard focus on its Yes button when it opens, so one Enter presses
/// whatever answer sits there. A question that offers a choice therefore asks through
/// SafeFirstQuestion, which puts the answer that changes nothing on that button, or through
/// ConfirmationDialog, which focuses its Cancel. A notice with a single answer may call the message
/// box directly. Every project that references MudBlazor is scanned.
/// </summary>
public partial class SafeFirstQuestionGuardTests
{
    private const string HELPER_FILE = "IniaAi.WebApp/Components/Components/SafeFirstQuestion.cs";
    private const string MUDBLAZOR_PACKAGE = "Include=\"MudBlazor\"";
    private const int FIRST_ANSWER_POSITION_AFTER_YES = 4;

    private static readonly string[] _sourceExtensions = [".razor", ".cs"];
    private static readonly string[] _skippedDirectories = ["/bin/", "/obj/", "/artifacts/", "/node_modules/"];
    private static readonly string[] _secondAnswers = ["NoText", "CancelText"];

    [GeneratedRegex(@"\bShowMessageBoxAsync\s*\(")]
    private static partial Regex ShowMessageBoxCall();

    [GeneratedRegex(@"\bMessageBoxOptions\b")]
    private static partial Regex MessageBoxOptions();

    [GeneratedRegex(@"\.\s*(?:NoText|CancelText)\s*=(?!=)")]
    private static partial Regex SecondAnswerAssignment();

    [GeneratedRegex(@"\bMudMessageBox\b")]
    private static partial Regex MudMessageBox();

    [GeneratedRegex(@"\bDefaultFocus\.LastChild\b")]
    private static partial Regex FocusOnTheLastButton();

    [GeneratedRegex(@"^\s*@?[A-Za-z_]\w*\s*:(?!:)")]
    private static partial Regex NamedArgument();

    [Fact]
    public void EveryQuestionThatOffersAChoice_OpensWithFocusOnTheAnswerThatChangesNothing()
    {
        string root = RepositoryRoot.Find();

        List<string> choices = [.. MudBlazorProjectDirectories(root)
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            .Where(path => _sourceExtensions.Contains(Path.GetExtension(path), StringComparer.Ordinal))
            .Select(path => (Path: path, Relative: Path.GetRelativePath(root, path).Replace('\\', '/')))
            .Where(file => !_skippedDirectories.Any(directory => $"/{file.Relative}".Contains(directory, StringComparison.Ordinal)))
            .Where(file => file.Relative != HELPER_FILE)
            .SelectMany(file => ChoiceLines(File.ReadAllText(file.Path)).Select(found => $"{file.Relative}:{found.Line}: {found.Shape}"))];

        Assert.True(
            choices.Count == 0,
            "These questions offer a choice but can open with focus on the answer that acts. Ask through "
            + "SafeFirstQuestion.ConfirmsAsync or SafeFirstQuestion.AskAsync (IniaAi.WebApp/Components/Components/SafeFirstQuestion.cs), "
            + "or through ConfirmationDialog, so the answer that changes nothing holds focus:\n"
            + string.Join('\n', choices));
    }

    [Fact]
    public void TheScan_FindsEveryWayToOfferASecondAnswer_AndLetsANoticeThrough()
    {
        const string SOURCE = """
            await DialogService.ShowMessageBoxAsync("Job is running", "Wait for the job to finish.");
            bool? a = await DialogService.ShowMessageBoxAsync (
                $"Delete {name}?",
                Describe(name, (x) => x > 1),
                yesText: "Delete",
                cancelText: "Cancel");
            var notice = new MessageBoxOptions { Title = "Saved", YesText = "OK" };
            var replace = new MessageBoxOptions
            {
                Title = "Replace?",
                YesText = "Replace",
                CancelText = "Cancel",
            };
            MessageBoxOptions targetTyped = new() { YesText = "Go", NoText = "Stay" };
            bool? positional = await DialogService.ShowMessageBoxAsync("Title", "Message", "Yes", "No");
            await DialogService.ShowMessageBoxAsync(notice, options: _small);
            notice.CancelText = "Cancel";
            bool same = notice.NoText == "No";
            <MudMessageBox @ref="_box" Title="Delete?" CancelText="Cancel" YesText="Delete" />
            await DialogService.ShowAsync<MudMessageBox>("Delete?", parameters);
            <MudDialog DefaultFocus="DefaultFocus.LastChild">
            <MudDialog DefaultFocus="DefaultFocus.FirstChild">
            """;

        Assert.Equal(
            [(2, "a message box with a second answer"),
             (8, "message box options with a second answer"),
             (14, "message box options with a second answer"),
             (15, "a message box with a second answer"),
             (17, "a second answer set on message box options"),
             (19, "a MudMessageBox"),
             (20, "a MudMessageBox"),
             (21, "a dialog that focuses its last button")],
            ChoiceLines(SOURCE));
    }

    private static IEnumerable<string> MudBlazorProjectDirectories(string root)
    {
        return Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories)
            .Where(project => !_skippedDirectories.Any(directory => project.Replace('\\', '/').Contains(directory, StringComparison.Ordinal)))
            .Where(project => File.ReadAllText(project).Contains(MUDBLAZOR_PACKAGE, StringComparison.Ordinal))
            .Select(project => Path.GetDirectoryName(project)!);
    }

    private static List<(int Line, string Shape)> ChoiceLines(string source)
    {
        List<(int Line, string Shape)> found = [];

        foreach (Match call in ShowMessageBoxCall().Matches(source))
        {
            string arguments = TextBetweenBrackets(source, call.Index + call.Length - 1, '(', ')');
            if (NamesASecondAnswer(arguments) || PositionalArguments(arguments) >= FIRST_ANSWER_POSITION_AFTER_YES)
            {
                found.Add((LineOf(source, call.Index), "a message box with a second answer"));
            }
        }

        foreach (Match options in MessageBoxOptions().Matches(source))
        {
            int brace = source.IndexOf('{', options.Index);
            int statementEnd = source.IndexOf(';', options.Index);
            if (brace >= 0 && (statementEnd < 0 || brace < statementEnd) && NamesASecondAnswer(TextBetweenBrackets(source, brace, '{', '}')))
            {
                found.Add((LineOf(source, options.Index), "message box options with a second answer"));
            }
        }

        found.AddRange(SecondAnswerAssignment().Matches(source).Select(match => (LineOf(source, match.Index), "a second answer set on message box options")));
        found.AddRange(MudMessageBox().Matches(source).Select(match => (LineOf(source, match.Index), "a MudMessageBox")));
        found.AddRange(FocusOnTheLastButton().Matches(source).Select(match => (LineOf(source, match.Index), "a dialog that focuses its last button")));

        return [.. found.Distinct().OrderBy(item => item.Line)];
    }

    private static bool NamesASecondAnswer(string code)
    {
        return _secondAnswers.Any(answer => code.Contains(answer, StringComparison.OrdinalIgnoreCase));
    }

    private static string TextBetweenBrackets(string source, int open, char opening, char closing)
    {
        bool inQuotes = false;
        int depth = 0;
        for (int index = open; index < source.Length; index++)
        {
            char current = source[index];
            if (current == '"' && source[index - 1] != '\\')
            {
                inQuotes = !inQuotes;
            }
            else if (!inQuotes && current == opening)
            {
                depth++;
            }
            else if (!inQuotes && current == closing && --depth == 0)
            {
                return source[(open + 1)..index];
            }
        }

        return source[(open + 1)..];
    }

    private static int PositionalArguments(string arguments)
    {
        return TopLevelArguments(arguments).TakeWhile(argument => !NamedArgument().IsMatch(argument)).Count();
    }

    private static IEnumerable<string> TopLevelArguments(string arguments)
    {
        bool inQuotes = false;
        int depth = 0;
        int start = 0;
        for (int index = 0; index < arguments.Length; index++)
        {
            char current = arguments[index];
            if (current == '"' && (index == 0 || arguments[index - 1] != '\\'))
            {
                inQuotes = !inQuotes;
            }
            else if (!inQuotes && current is '(' or '{' or '[')
            {
                depth++;
            }
            else if (!inQuotes && current is ')' or '}' or ']')
            {
                depth--;
            }
            else if (!inQuotes && depth == 0 && current == ',')
            {
                yield return arguments[start..index];
                start = index + 1;
            }
        }

        if (!string.IsNullOrWhiteSpace(arguments[start..]))
        {
            yield return arguments[start..];
        }
    }

    private static int LineOf(string source, int offset)
    {
        return source.AsSpan(0, offset).Count('\n') + 1;
    }
}
