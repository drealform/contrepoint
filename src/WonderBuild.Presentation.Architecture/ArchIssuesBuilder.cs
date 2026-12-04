using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Runs;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// Builds the Hints list that replaces the banners (UI thread, no state of its own): git baseline and multi-root
/// notices, a Strict scope that falls back, divergences, avoid rules and flows to update, each with its actions.
/// </summary>
internal sealed class ArchIssuesBuilder
{
    private readonly IArchTabView _view;
    private readonly ArchRecordStore _store;
    private readonly ArchNavigation _navigation;
    private readonly ArchLlmActions _llm;
    private readonly Func<(int Count, int Tokens)?> _shownUpdateEstimate;
    private readonly IArchNodeActions _actions;

    /// <param name="shownUpdateEstimate">The Update estimate of the shown Level 1 flow (from the last projection).</param>
    public ArchIssuesBuilder(
        IArchTabView view,
        ArchRecordStore store,
        ArchNavigation navigation,
        ArchLlmActions llm,
        Func<(int Count, int Tokens)?> shownUpdateEstimate,
        IArchNodeActions actions)
    {
        _view = view;
        _store = store;
        _navigation = navigation;
        _llm = llm;
        _shownUpdateEstimate = shownUpdateEstimate;
        _actions = actions;
    }

    public List<ArchIssueItem> Build()
    {
        var arch = _store.Current;
        var list = new List<ArchIssueItem>();
        if (arch == null) return list;

        var report = _store.Report;
        if (_view.LlmFailure is { } failure) list.Add(FailureIssue(arch, failure, report));

        if (!string.IsNullOrWhiteSpace(report.GitBaselineNotice))
        {
            list.Add(new ArchIssueItem(ArchIssueKind.GitBaseline, report.GitBaselineNotice!, null, new[]
            {
                new ArchActionItem("Refresh", _view.RefreshCommand, "Reads the editor's files again and rebuilds the map (0 tok).")
            }));
        }

        if (!string.IsNullOrWhiteSpace(report.MultiRootNotice))
        {
            list.Add(new ArchIssueItem(ArchIssueKind.MultiRoot, report.MultiRootNotice!, null, Array.Empty<ArchActionItem>()));
        }

        if (BuildStrictDowngradeIssue(arch) is { } strict) list.Add(strict);

        foreach (var div in _view.ActiveDivergences) list.Add(DivergenceIssue(div));

        if (_view.ViewLevel is ArchViewLevel.Level0 or ArchViewLevel.Group) list.AddRange(BuildNewDependencyIssues(arch));

        if (_view.ViewLevel == ArchViewLevel.Level0)
        {
            foreach (var rule in _view.ForbiddenRules)
            {
                string key = rule.Key;
                var described = ArchForbiddenEdges.Describe(arch).FirstOrDefault(r => string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase));
                list.Add(new ArchIssueItem(
                    ArchIssueKind.ForbiddenRule,
                    $"Avoid: {described.Text ?? key}",
                    described.SourceId,
                    new[] { UnforbidAction(key) }));
            }
        }

        list.AddRange(BuildDriftIssues(arch, report));
        return list;
    }

    /// <summary>
    /// One row per dependency a refresh added (<see cref="ArchRecordStore.NewDependencies"/>): Avoid marks it as one to
    /// avoid, Dismiss drops the row. Inside an open group only the ones touching its members.
    /// </summary>
    private IEnumerable<ArchIssueItem> BuildNewDependencyIssues(WorkspaceArchitectureRecord arch)
    {
        HashSet<string>? members = _view.ViewLevel == ArchViewLevel.Group && ArchSubsystemGrouping.FindGroup(arch, _view.ActiveGroupId) is { } group
            ? new HashSet<string>(group.MemberIds, StringComparer.OrdinalIgnoreCase)
            : null;
        foreach (var dependency in _store.NewDependencies)
        {
            if (ArchForbiddenEdges.IsForbidden(arch, dependency.SourceId, dependency.TargetId)) continue;
            if (members != null && !members.Contains(dependency.SourceId) && !members.Contains(dependency.TargetId)) continue;

            string key = dependency.Key, source = dependency.SourceId, target = dependency.TargetId;
            yield return new ArchIssueItem(ArchIssueKind.NewDependency, ArchNewDependencies.Describe(arch, dependency), source, new[]
            {
                new ArchActionItem("Avoid", new RelayCommand(() =>
                {
                    _store.DismissNewDependency(key);
                    _actions.ForbidEdge(source, target);
                }), "Marks this dependency as one to avoid (a hint for plans and code generation, never a block).") { Section = ArchActionSection.Rules },
                new ArchActionItem("Dismiss", new RelayCommand(() =>
                {
                    _store.DismissNewDependency(key);
                    _view.RefreshShellState();
                }), "Hides this notice; the dependency stays allowed.")
            });
        }
    }

    public ArchActionItem UnforbidAction(string key) =>
        new("Remove rule", new RelayCommand(() => _actions.UnforbidEdge(key)), "Stops hinting against this dependency; it is allowed again.") { Section = ArchActionSection.Rules };

    private ArchIssueItem DivergenceIssue(ArchDivergenceEdge div) =>
        new(div.IsForbidden ? ArchIssueKind.ForbiddenViolation : ArchIssueKind.Divergence, div.Reason, div.SourceNodeId, DivergenceActions(div));

    /// <summary>What can be done about a divergence: Allow (Level 1), Avoid, Remove rule, Locate (the Hints row and the edge's inspector).</summary>
    public IReadOnlyList<ArchActionItem> DivergenceActions(ArchDivergenceEdge div)
    {
        var actions = new List<ArchActionItem>();
        if (div.CanAllow && !string.Equals(div.Level, "L0", StringComparison.OrdinalIgnoreCase))
        {
            actions.Add(new ArchActionItem("Allow", new RelayCommand(() => _actions.AllowDivergenceEdge(div)), "Accepts this call for the flow; it stops being hinted.") { Section = ArchActionSection.Rules });
        }
        if (div.CanForbid)
        {
            actions.Add(new ArchActionItem("Avoid", new RelayCommand(() => _actions.ForbidDivergenceEdge(div)), "Marks this dependency as one to avoid (a hint for plans and code generation, never a block).") { Section = ArchActionSection.Rules });
        }
        if (div.IsForbidden && string.Equals(div.Level, "L0", StringComparison.OrdinalIgnoreCase))
        {
            actions.Add(UnforbidAction(div.EdgeKey));
        }
        if (!string.IsNullOrWhiteSpace(div.CallerFile))
        {
            string file = div.CallerFile!;
            string symbol = div.CallerSymbol ?? string.Empty;
            actions.Add(new ArchActionItem("Open in editor", new AsyncRelayCommand(() => _actions.LocateAnchorAsync(file, symbol)), "Shows the calling code in the editor."));
        }

        return actions;
    }

    private ArchIssueItem? BuildStrictDowngradeIssue(WorkspaceArchitectureRecord arch)
    {
        if (arch.NodeScopeMode != ArchNodeScopeMode.StrictNode || arch.SelectedNodeIds is not { Count: > 0 } pins) return null;
        var scope = ArchRunScopeBuilder.Build(true, arch, _store.SymbolMap, pins, ArchNodeScopeMode.StrictNode);
        if (scope?.WasDowngradedFromStrict != true) return null;
        return new ArchIssueItem(ArchIssueKind.StrictDowngrade, $"{ArchRunScope.OnlyTheseFallbackPrefix} {scope.StrictNodeDowngradeReason}", null, new[]
        {
            new ArchActionItem("Use Look around", new RelayCommand(_actions.UseSeededScope), "The run searches the pinned projects' folders and picks the files.")
        });
    }

    /// <summary>A paid action offered again after its call failed: "Try again: Map the rest · 14 (~31k tok)".</summary>
    private static ArchActionItem Retry(ArchActionItem action) =>
        action with { Label = $"Try again: {action.Label}", ShortLabel = $"Try again: {action.Name}" };

    /// <summary>The failed paid call, first in the list: Try again (naming the call and its cost, paid) and Dismiss.</summary>
    private ArchIssueItem FailureIssue(WorkspaceArchitectureRecord arch, ArchLlmFailure failure, ArchEvaluationReport report)
    {
        var actions = new List<ArchActionItem>();
        var sub = ArchRecordQueries.FindSubsystem(arch, failure.SubsystemId);
        switch (failure.Operation)
        {
            case ArchLlmOperation.MapFlow when sub != null && _llm.EstimateMapTokens(sub) is { } tokens:
            {
                string id = sub.Id;
                actions.Add(Retry(ArchLlmActions.PaidAction(
                    ArchLlmActions.MapFlowLabel, null, tokens,
                    new AsyncRelayCommand(() => _llm.MapLevel1Async(id, System.Threading.CancellationToken.None)),
                    _llm.PaidTip("Asks the model again for this project's steps. Nothing is sent until you click.", tokens))));
                break;
            }
            case ArchLlmOperation.UpdateSteps when sub != null:
            {
                report.SubsystemResults.TryGetValue(sub.Id, out var st);
                if (_llm.EstimateUpdate(sub, st, includeEdited: true) is { } update) actions.Add(Retry(_llm.UpdateAction(sub, update)));
                break;
            }
            case ArchLlmOperation.MapRest when sub != null && _llm.MapRestAction(sub) is { } rest:
                actions.Add(Retry(rest));
                break;
            // The cheaper call is retried as itself; with no called file left it falls back to Map the rest.
            case ArchLlmOperation.MapCalled when sub != null && (_llm.MapCalledAction(sub) ?? _llm.MapRestAction(sub)) is { } retry:
                actions.Add(Retry(retry));
                break;
            // Room calls retry as themselves while their step, room or area is still there.
            // Expand with …: again with the same neighbour (none when it is gone or may no longer go in).
            case ArchLlmOperation.ExpandRoom when failure.WithTargetIds is { Count: > 0 } withIds &&
                                                 sub?.Level1Graph?.Steps.FirstOrDefault(s => string.Equals(s.Id, failure.TargetId, StringComparison.OrdinalIgnoreCase)) is { } withStep:
                if (_llm.ExpandRoomWithAction(sub, withStep, withIds[0]) is { } expandWith) actions.Add(Retry(expandWith));
                break;
            case ArchLlmOperation.ExpandRoom when sub?.Level1Graph?.Steps.FirstOrDefault(s => string.Equals(s.Id, failure.TargetId, StringComparison.OrdinalIgnoreCase)) is { } step &&
                                                 _llm.ExpandRoomAction(sub, step) is { } expand:
                actions.Add(Retry(expand));
                break;
            case ArchLlmOperation.RemapRoom when sub != null && failure.TargetId != null && _llm.RemapRoomAction(sub, failure.TargetId) is { } remapRoom:
                actions.Add(Retry(remapRoom));
                break;
            case ArchLlmOperation.MapArea when sub != null &&
                                              _llm.RoomSignalsOf(sub).Areas.FirstOrDefault(a => string.Equals(a.Id, failure.TargetId, StringComparison.OrdinalIgnoreCase)) is { } area &&
                                              _llm.MapAreaAction(sub, area) is { } mapArea:
                actions.Add(Retry(mapArea));
                break;
            case ArchLlmOperation.RefineNames when _view.CanRefineSubsystems && _llm.RefineTokens is { } refine:
                actions.Add(Retry(ArchLlmActions.PaidAction(ArchLlmActions.RefineNamesLabel, null, refine, _view.RefineSubsystemsCommand,
                    _llm.PaidTip("Asks the model again for clearer groups and project names. Nothing is sent until you click.", refine))));
                break;
        }
        actions.Add(new ArchActionItem("Dismiss", new RelayCommand(() => _view.LlmFailure = null), "Hides this message."));
        return new ArchIssueItem(ArchIssueKind.LlmFailure, failure.Text, failure.SubsystemId, actions);
    }

    private IEnumerable<ArchIssueItem> BuildDriftIssues(WorkspaceArchitectureRecord arch, ArchEvaluationReport report)
    {
        if (_view.ViewLevel == ArchViewLevel.Level1)
        {
            if (_navigation.ResolveActiveSubsystem() is { Level1Graph: not null } sub &&
                report.SubsystemResults.TryGetValue(sub.Id, out var st) && DriftText(sub, st) is { } text)
            {
                var actions = new List<ArchActionItem>();
                if (_shownUpdateEstimate() is { } update) actions.Add(_llm.UpdateAction(sub, update));
                if (ArchNotInFlow.ForSubsystem(sub.Id, st, _actions) is { } notInFlow) actions.Add(notInFlow);
                yield return new ArchIssueItem(ArchIssueKind.Drift, text, sub.Id, actions);
            }
            yield break;
        }

        if (_view.ViewLevel == ArchViewLevel.StructuralFiles) yield break;

        HashSet<string>? members = _view.ViewLevel == ArchViewLevel.Group && ArchSubsystemGrouping.FindGroup(arch, _view.ActiveGroupId) is { } group
            ? new HashSet<string>(group.MemberIds, StringComparer.OrdinalIgnoreCase)
            : null;
        foreach (var sub in arch.Subsystems)
        {
            if (sub.Level1Graph == null || (members != null && !members.Contains(sub.Id))) continue;
            if (!report.SubsystemResults.TryGetValue(sub.Id, out var st) || DriftText(sub, st) is not { } text) continue;
            string id = sub.Id;
            var levelActions = new List<ArchActionItem> { new("Open flow", new RelayCommand(() => _actions.ZoomInSubsystem(id))) };
            if (ArchNotInFlow.ForSubsystem(id, st, _actions) is { } notInFlowHere) levelActions.Add(notInFlowHere);
            yield return new ArchIssueItem(ArchIssueKind.Drift, text, id, levelActions);
        }
    }

    /// <summary>"Core: 2 stale · 1 drifted · 3 new files"; null when nothing needs an update (Edited stays quiet).</summary>
    private static string? DriftText(ArchSubsystemNode sub, ArchSubsystemStalenessResult st)
    {
        var parts = new List<string>();
        if (st.BrokenStepCount > 0) parts.Add($"{st.BrokenStepCount} stale");
        if (st.DriftedStepCount > 0) parts.Add($"{st.DriftedStepCount} drifted");
        if (st.UnmappedFiles.Count > 0) parts.Add(ArchGraphProjector.Plural(st.UnmappedFiles.Count, "new file"));
        return parts.Count == 0 ? null : $"{sub.Title}: {string.Join(" · ", parts)}";
    }
}
