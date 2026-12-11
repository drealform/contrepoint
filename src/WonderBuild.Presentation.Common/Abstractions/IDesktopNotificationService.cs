using WonderBuild.Core.Configuration;

namespace WonderBuild.Presentation.Common.Abstractions;

/// <summary>Shows a desktop notification to draw the user back; does nothing while the Brain has focus. Does not block; failures are silent.</summary>
public interface IDesktopNotificationService
{
    void NotifyIfUnfocused(string title, string message);
}

public static class DesktopNotificationExtensions
{
    /// <summary>Shows a desktop notification when a Task's Phase 2 (coding) finished, unless disabled in settings; a missing service does nothing.</summary>
    public static void NotifyTaskSynthesizedIfEnabled(
        this IDesktopNotificationService? notifications,
        UserSettings settings,
        string? taskOrPromptText,
        int changeCount = 0)
    {
        if (notifications == null || !settings.NotifyOnTaskSynthesized)
        {
            return;
        }

        string title = changeCount > 0
            ? $"Task ready ({changeCount} {(changeCount == 1 ? "change" : "changes")})"
            : "Task ready";
        notifications.NotifyIfUnfocused(title, FormatTaskSnippet(taskOrPromptText));
    }

    public static string FormatTaskSnippet(string? taskOrPromptText, int maxLength = 140)
    {
        if (string.IsNullOrWhiteSpace(taskOrPromptText))
        {
            return "Changes are ready to review.";
        }

        string[] lines = taskOrPromptText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0)
        {
            return "Changes are ready to review.";
        }

        string firstLine = lines[0].Trim();
        if (firstLine.Length == 0)
        {
            return "Changes are ready to review.";
        }

        if (maxLength <= 1 || firstLine.Length <= maxLength)
        {
            return firstLine;
        }

        return firstLine[..(maxLength - 1)].TrimEnd() + "…";
    }
}
