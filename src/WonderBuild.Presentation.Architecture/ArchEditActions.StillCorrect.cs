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
        if (!_view.IsArchitectureDagEnabled || _store.Current is not { } started || _store.SymbolMap == null || stepIds.Count == 0) return;
        string workspace = started.WorkspaceKey;
        var marked = new HashSet<string>(stepIds, StringComparer.OrdinalIgnoreCase);
        var files = (ArchRecordQueries.FindSubsystem(started, subsystemId)?.Level1Graph?.Steps ?? Array.Empty<ArchStepNode>())
            .Where(s => marked.Contains(s.Id))
            .SelectMany(s => s.SafeAnchors)
            .Select(a => a.RelativeFilePath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        PendingReevaluation = _refresh.RunGuardedAsync("still correct", async token =>
        {
            // The baseline is taken from the editor's files as they are now, not as the last refresh read them: the
            // held outline's line spans may be older than the file text the hashes are read from.
            await _refresh.RefreshBeforeStampingAsync(files, token).ConfigureAwait(false);
            int marked = await _dispatcher.InvokeAsync(() => RebaselineStillEdited(workspace, subsystemId, stepIds)).ConfigureAwait(false);
            if (marked == 0) return;
            await _refresh.EvaluateAndApplyReportAsync(workspaceRoot: null, token).ConfigureAwait(false);
            await _dispatcher.InvokeAsync(_view.RequestReproject).ConfigureAwait(false);
        }, CancellationToken.None);
    }

    /// <summary>
    /// Re-baselines the steps of <paramref name="stepIds"/> the report still shows Edited on disk (UI thread) and says
    /// what happened; returns how many. A step the fresh files show Drifted or Stale is Update's, as in the menu.
    /// </summary>
    private int RebaselineStillEdited(string workspace, string subsystemId, IReadOnlyList<string> stepIds)
    {
        if (_store.Current is not { } now || _store.SymbolMap is not { } map ||
            !string.Equals(now.WorkspaceKey, workspace, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        _store.Report.SubsystemResults.TryGetValue(subsystemId, out var st);
        var edited = new HashSet<string>(ArchStillCorrect.EditedStepIds(st), StringComparer.OrdinalIgnoreCase);
        var stillEdited = stepIds.Where(edited.Contains).ToList();
        if (stillEdited.Count == 0)
        {
            _view.StatusMessage = "Nothing to mark: with the editor's files read again, the step is not only edited any more.";
            _view.RequestReproject();
            return 0;
        }

        string? headSha = _store.HeadSha;
        int marked = 0;
        _store.Commit(current =>
        {
            if (current == null) return null;
            var (next, steps) = ArchStepRebaseliner.Rebaseline(current, subsystemId, stillEdited, map, headSha);
            marked = steps;
            return next;
        }, reproject: false);

        _view.StatusMessage = marked switch
        {
            0 => "Nothing to mark: the step's code could not be read, or it is already up to date.",
            1 => "Marked the step still correct: its code is the new baseline.",
            _ => $"Marked {marked} steps still correct: their code is the new baseline."
        };
        return marked;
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
            await _refresh.ReevaluateOnFreshFilesAsync(token).ConfigureAwait(false);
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
