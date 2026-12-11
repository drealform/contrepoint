using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Core.Orchestration.Pipelines.Phases;

/// <summary>
/// Usages a task asked for that the editor could not look up: projects it has not loaded, or a lookup that failed.
/// Not a gap: a task that asked for nothing, a symbol not found in a complete index, or an editor without the lookup.
/// </summary>
/// <param name="Symbols">The symbols whose usages were asked for.</param>
/// <param name="Reason">Why they could not be looked up, as a phrase ("the editor has not loaded 3 of 24 C# projects").</param>
/// <param name="UnloadedProjects">The projects the editor has not loaded; empty when the lookup itself failed.</param>
public sealed record UsageGap(IReadOnlyList<string> Symbols, string Reason, IReadOnlyList<string> UnloadedProjects);

/// <summary>What a task does about a <see cref="UsageGap"/>.</summary>
public enum UsageGapChoice
{
    /// <summary>Look the usages up again (the editor may have loaded the projects since).</summary>
    Retry,

    /// <summary>Go on without them; the model is told which projects are missing.</summary>
    ContinueWithout,

    /// <summary>Stop the task before planning.</summary>
    Cancel
}

/// <summary>Asks what to do about a <see cref="UsageGap"/>; the UI asks the user. Called on a thread-pool thread.</summary>
public delegate Task<UsageGapChoice> UsageGapPolicy(UsageGap gap, CancellationToken ct);
