using IniaAi.Domain.Entities.Workflows;
using Block = IniaAi.Domain.Entities.Workflows.Blocks.Block;

namespace IniaAi.WebApp.Components.WorkflowEditor.Common;

/// <summary>
/// The accessible name of an action on a section or block card: its visible label, then the card
/// it acts on, so a screen-reader user who lists a page's buttons can tell which card each one targets.
/// The insert controls between the cards name their place by the same card names.
/// </summary>
public static class ActionName
{
    private const string AT_THE_START = "at the start";

    public static string For(string action, string subject)
    {
        return $"{action}: {subject}";
    }

    public static string For(string action, Block block)
    {
        return For(action, SubjectOf(block));
    }

    public static string SubjectOf(Section section)
    {
        if (section.IsSeparator)
        {
            return $"separator {section.Order}";
        }

        return string.IsNullOrWhiteSpace(section.Title) ? $"section {section.Order}" : section.Title;
    }

    public static string SubjectOf(Block block)
    {
        return string.IsNullOrWhiteSpace(block.Name) ? $"block {block.Order}" : block.Name;
    }

    /// <summary>The place of the insert controls above the first card, or of the only ones when there is no card.</summary>
    public static string InsertBefore(string? firstSubject)
    {
        return firstSubject is null ? AT_THE_START : $"before {firstSubject}";
    }

    public static string InsertAfter(string subject)
    {
        return $"after {subject}";
    }
}
