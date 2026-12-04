using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Presentation.Services;

/// <summary>Builds the follow-up task prompt that asks the pipeline to fix errors a previous task introduced.</summary>
public static class CorrectionPromptComposer
{
    public const int MaxListedErrors = 20;

    /// <param name="promptSet">The original run's prompt set: a Bug run's adds its correction prompt after the intro.</param>
    public static string Compose(IPromptCatalog prompts, string previousPrompt, IReadOnlyList<WorkspaceDiagnostic> errors, TaskPromptSet? promptSet = null)
    {
        ArgumentNullException.ThrowIfNull(prompts);
        ArgumentException.ThrowIfNullOrWhiteSpace(previousPrompt);
        ArgumentNullException.ThrowIfNull(errors);
        if (errors.Count == 0) throw new ArgumentException("A correction needs at least one error.", nameof(errors));

        var sb = new StringBuilder();
        AppendLines(sb, prompts.Get(PromptIds.TaskCorrectionIntro));
        if (promptSet?.CorrectionExtraId is { } extraId) AppendLines(sb, prompts.Get(extraId));
        sb.AppendLine();
        AppendLines(sb, prompts.Get(PromptIds.TaskCorrectionPrevious));
        sb.AppendLine(previousPrompt.Trim());
        sb.AppendLine();
        AppendLines(sb, prompts.Get(PromptIds.TaskCorrectionErrors));
        foreach (var e in errors.Take(MaxListedErrors))
        {
            sb.AppendLine($"- {e.FilePath}:{e.Line} {e.Code} {e.Message}".Replace("  ", " "));
        }
        if (errors.Count > MaxListedErrors) sb.AppendLine($"- (+{errors.Count - MaxListedErrors} more)");
        return sb.ToString().TrimEnd();
    }

    // Each line of a (possibly multi-line) prompt is its own line, as when the text lived in code.
    private static void AppendLines(StringBuilder sb, string text)
    {
        foreach (string line in text.Split('\n')) sb.AppendLine(line);
    }
}
