using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level1;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.Architecture;

/// <summary>"Still correct" (0 tok): an Edited step's description still holds, so its code's fingerprints are taken again.</summary>
internal sealed partial class ArchEditActions
{
    /// <summary>
    /// Re-baselines <paramref name="stepIds"/> of <paramref name="subsystemId"/> through <see cref="ArchStepRebaseliner"/>
    /// (from the code on disk now), then re-evaluates so the steps show clean at once.
    /// </summary>
    public void MarkStepsStillCorrect(string subsystemId, IReadOnlyList<string> stepIds)
    {
        if (!_view.IsArchitectureDagEnabled || _store.Current == null || _store.SymbolMap is not { } map || stepIds.Count == 0) return;
        string? headSha = _store.HeadSha;

        int marked = 0;
        _store.Commit(current =>
        {
            if (current == null) return null;
            var (next, steps) = ArchStepRebaseliner.Rebaseline(current, subsystemId, stepIds, map, headSha);
            marked = steps;
            return next;
        }, reproject: false);

        if (marked == 0)
        {
            _view.StatusMessage = "Nothing to mark: the step's code could not be read, or it is already up to date.";
            return;
        }

        _view.StatusMessage = marked == 1
            ? "Marked the step still correct: its code is the new baseline."
            : $"Marked {marked} steps still correct: their code is the new baseline.";
        PendingReevaluation = _refresh.RunGuardedAsync("still correct", async token =>
        {
            await _refresh.EvaluateAndApplyReportAsync(workspaceRoot: null, token).ConfigureAwait(false);
            await _dispatcher.InvokeAsync(_view.RequestReproject).ConfigureAwait(false);
        }, CancellationToken.None);
    }
}

/// <summary>"Not part of the flow" (0 tok): the project's new files are taken as seen, so they stop asking for an Update.</summary>
internal sealed partial class ArchEditActions
{
    /// <summary>
    /// Adds <paramref name="files"/> to the project's mapped files (<see cref="ArchMappedFiles"/>), then re-evaluates so
    /// the project stops showing them as new at once.
    /// </summary>
    public void MarkFilesNotInFlow(string subsystemId, IReadOnlyList<string> files)
    {
        if (!_view.IsArchitectureDagEnabled || _store.Current == null || files.Count == 0) return;

        int added = 0;
        _store.Commit(current =>
        {
            if (current == null) return null;
            var (next, count) = ArchMappedFiles.MarkNotInFlow(current, subsystemId, files);
            added = count;
            return next;
        }, reproject: false);

        if (added == 0)
        {
            _view.StatusMessage = "Nothing to mark: the flow has already seen these files.";
            return;
        }

        _view.StatusMessage = added == 1
            ? "Marked the new file as not part of the flow."
            : $"Marked {added} new files as not part of the flow.";
        PendingReevaluation = _refresh.RunGuardedAsync("not part of the flow", async token =>
        {
            await _refresh.EvaluateAndApplyReportAsync(workspaceRoot: null, token).ConfigureAwait(false);
            await _dispatcher.InvokeAsync(_view.RequestReproject).ConfigureAwait(false);
        }, CancellationToken.None);
    }
}

/// <summary>The "Not part of the flow" entry: every new (unmapped) file of a mapped project.</summary>
internal static class ArchNotInFlow
{
    public const string ToolTip =
        "The flow has not seen these files. When they hold no step of the flow (a helper, a model, a test aid), this " +
        "marks them as seen, so the project stops asking for an Update (0 tok; steps and edges stay as they are). If a " +
        "step later moves into one of them, the usual checks still catch it. Unsure? Use Update steps instead.";

    public static ArchActionItem? ForSubsystem(string subsystemId, ArchSubsystemStalenessResult? st, IArchNodeActions actions)
    {
        if (st is not { UnmappedFiles: { Count: > 0 } files }) return null;
        var list = files.ToList();
        string label = list.Count == 1
            ? "Mark new file as seen"
            : $"Mark {list.Count} new files as seen";
        string names = string.Join("\n", list.Take(8).Select(f => "• " + f)) + (list.Count > 8 ? $"\n• and {list.Count - 8} more" : string.Empty);
        return new ArchActionItem(label, new RelayCommand(() => actions.MarkFilesNotInFlow(subsystemId, list)), $"{ToolTip}\n\n{names}") { Section = ArchActionSection.Fix };
    }
}

/// <summary>The "Still correct" menu entries: one step, or every Edited step of a project.</summary>
internal static class ArchStillCorrect
{
    public const string ToolTip =
        "The code under this step changed, but the step's description still holds: takes the code as it is now as the " +
        "new baseline, so the step shows clean (0 tok, nothing else changes). Unsure? Use Update steps instead.";

    /// <summary>The project's steps that are Edited on disk (not only in unsaved editor buffers).</summary>
    public static IReadOnlyList<string> EditedStepIds(ArchSubsystemStalenessResult? st) =>
        st == null
            ? Array.Empty<string>()
            : st.StepResults.Values
                .Where(s => s.Staleness == ArchNodeStaleness.Edited && !s.IsUnsaved)
                .Select(s => s.StepId)
                .ToList();

    public const string StillCorrectLabel = "Still correct";

    public static ArchActionItem? ForStep(string subsystemId, ArchStepStalenessResult? stepSt, IArchNodeActions actions) =>
        stepSt is { Staleness: ArchNodeStaleness.Edited, IsUnsaved: false }
            ? new ArchActionItem(StillCorrectLabel,
                new RelayCommand(() => actions.MarkStepsStillCorrect(subsystemId, new[] { stepSt.StepId })), ToolTip) { Section = ArchActionSection.Fix }
            : null;

    public static ArchActionItem? ForSubsystem(string subsystemId, ArchSubsystemStalenessResult? st, IArchNodeActions actions)
    {
        var edited = EditedStepIds(st);
        if (edited.Count == 0) return null;
        return new ArchActionItem($"{StillCorrectLabel} · {edited.Count}", new RelayCommand(() => actions.MarkStepsStillCorrect(subsystemId, edited)),
            "Every Edited step of this project: " + ToolTip + " Drifted and Stale steps are left for Update steps.") { Section = ArchActionSection.Fix };
    }
}
