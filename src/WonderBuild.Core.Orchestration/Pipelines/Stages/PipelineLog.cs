using System;
using System.Collections.Generic;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.Orchestration.Pipelines.Stages;

/// <summary>Builds the pipeline's progress messages: timestamped, tagged diagnostics lines and status updates.</summary>
internal static class PipelineLog
{
    public static string Timestamp() => DateTime.Now.ToString("HH:mm:ss.fff");

    /// <summary>One diagnostics line, e.g. "[12:00:00.000] [PHASE 2 START] ...".</summary>
    public static string Line(string tag, string message) => $"[{Timestamp()}] [{tag}] {message}";

    /// <summary>A diagnostics line with no status change.</summary>
    public static PromptExecutionProgress Log(string tag, string message) =>
        new(string.Empty, LogMessage: Line(tag, message));

    /// <summary>A status update shown to the user, with its diagnostics line.</summary>
    public static PromptExecutionProgress Status(string status, string profileName, bool isFallback, string tag, string message) =>
        new(string.Empty, status, isFallback, profileName, LogMessage: Line(tag, message));

    /// <summary>
    /// The message for a phase that asked for files the workspace does not have; the pipeline stops rather than let the
    /// model guess at them.
    /// </summary>
    public static (PromptExecutionProgress Progress, InvalidOperationException Error) FailFast(string phase, IReadOnlyList<string> unmatched)
    {
        string message = $"[Pipeline Fail-Fast] {phase} requested {unmatched.Count} missing file(s) that do not exist in the workspace: [{string.Join(", ", unmatched)}]. Pipeline halted to prevent hallucination.";
        return (new PromptExecutionProgress(string.Empty, StatusMessage: message, LogMessage: Line("FAIL-FAST", message)),
            new InvalidOperationException(message));
    }
}
