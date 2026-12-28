using System;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Core.Orchestration;

/// <summary>Asks whether a task whose design has <paramref name="changes"/> changes goes on to its code; false stops it.</summary>
public delegate Task<bool> TaskSizePolicy(int changes, CancellationToken ct);

/// <summary>
/// The question after a task's design, before any code is generated: a task of many changes is hard to follow and slow to
/// apply, and Plan mode or smaller tasks serve it better.
/// </summary>
public static class TaskSizeCheck
{
    /// <summary>A design with more changes than this is asked about. The design prompt (task.planning.rules) names the same number.</summary>
    public const int AskAboveChanges = 15;

    /// <summary>The progress that ends the run when the user does not go on; null to go on.</summary>
    internal static async Task<PromptExecutionProgress?> StopAsync(TaskSizePolicy? policy, int changes, CancellationToken ct)
    {
        if (policy == null || changes <= AskAboveChanges || await policy(changes, ct)) return null;

        ct.ThrowIfCancellationRequested();
        return new PromptExecutionProgress(
            string.Empty,
            StatusMessage: $"{PromptExecutionEngine.CancelledBeforeStartPrefix} the task is too big ({changes} changes). Use Plan mode, or ask for a smaller part.",
            LogMessage: $"[{DateTime.Now:HH:mm:ss.fff}] [WARN] Cancelled by user: the design has {changes} changes (asked above {AskAboveChanges}).");
    }
}
