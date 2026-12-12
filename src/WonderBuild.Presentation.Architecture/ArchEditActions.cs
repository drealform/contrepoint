using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Level1;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Common.Abstractions;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// The free (0 tok) edits of the Architecture record: pins, Plan here / Task here, node notes, card positions and
/// layout, grouping, and (in the Picks part) the Avoid / Group with pick mode and forbidden rules. Every edit goes
/// through the store's commit funnel.
/// </summary>
internal sealed partial class ArchEditActions
{
    /// <summary>The tab's navigation, the only way an edit changes the shown view (set by the tab once it exists).</summary>
    internal IArchViewNavigator? Navigator { get; set; }

    private readonly IUiDispatcher _dispatcher;
    private readonly IArchTabView _view;
    private readonly ArchRecordStore _store;
    private readonly ArchRefreshCoordinator _refresh;
    private readonly IArchHostBridge _hostBridge;

    public ArchEditActions(
        IUiDispatcher dispatcher,
        IArchTabView view,
        ArchRecordStore store,
        ArchRefreshCoordinator refresh,
        IArchHostBridge hostBridge)
    {
        _dispatcher = dispatcher;
        _view = view;
        _store = store;
        _refresh = refresh;
        _hostBridge = hostBridge;
    }

    /// <summary>The re-evaluation the last edit that needs one started (tests await it).</summary>
    public System.Threading.Tasks.Task PendingReevaluation { get; private set; } = System.Threading.Tasks.Task.CompletedTask;

    /// <summary>
    /// Plan here / Task here: focuses the next Plan (or Task) run on a real project or step, like a pin for that one run
    /// (never written to the record), switches the prompt bar to that mode and jumps to the staging view with the prompt
    /// box focused. Not offered on foundations or test suites.
    /// </summary>
    public void FocusNextRunOn(string nodeId, bool asTask)
    {
        var arch = _store.Current;
        if (!_view.IsArchitectureDagEnabled || arch == null || !CanFocusOn(arch, nodeId)) return;

        string label = FocusLabelOf(arch, nodeId);
        _hostBridge.FocusNextRun(asTask ? PromptType.Task : PromptType.Plan, new[] { nodeId });
        _view.StatusMessage = $"{(asTask ? "Task" : "Plan")} focused on {label} · type the request";
        _view.RaiseJumpToStaging();
    }

    /// <summary>Plan here / Task here apply to real projects (not foundations or test suites) and real steps.</summary>
    public static bool CanFocusOn(WorkspaceArchitectureRecord arch, string nodeId)
    {
        if (ArchRecordQueries.FindSubsystem(arch, nodeId) is { } sub) return sub.Tier == ArchSubsystemTier.Primary;
        return ArchRecordQueries.FindStep(arch, nodeId) != null;
    }

    /// <summary>"Core" for a project, "Core ▸ Engine" for a step.</summary>
    private static string FocusLabelOf(WorkspaceArchitectureRecord arch, string nodeId) =>
        ArchRecordQueries.FindSubsystem(arch, nodeId) is { } sub ? sub.Title
        : ArchRecordQueries.FindStep(arch, nodeId) is { } found ? $"{found.Parent.Title} ▸ {found.Step.Title}"
        : nodeId;

    public void TogglePinScope(string nodeId)
    {
        if (!_view.IsArchitectureDagEnabled || _store.Current is not { } arch) return;
        // A step pinned only through its room: unpinning it alone would mean nothing, the room still covers it.
        var pins = arch.SelectedNodeIds ?? Array.Empty<string>();
        if (!pins.Contains(nodeId, StringComparer.OrdinalIgnoreCase) &&
            pins.Where(ArchRoomPins.IsRoomPin).FirstOrDefault(p => ArchRoomPins.StepIdsOf(arch, p).Contains(nodeId, StringComparer.OrdinalIgnoreCase)) is { } roomPin)
        {
            _view.StatusMessage = $"This step is pinned through its room ({ArchRoomPins.Label(arch, roomPin)}): Unpin room takes it out.";
            return;
        }
        _store.Commit(current =>
        {
            if (current == null) return null;
            var pins = (current.SelectedNodeIds ?? Array.Empty<string>()).ToList();
            int idx = pins.FindIndex(id => string.Equals(id, nodeId, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) pins.RemoveAt(idx);
            else pins.Add(nodeId);
            return current with { SelectedNodeIds = pins, UpdatedAtUtc = DateTime.UtcNow };
        });
    }

    /// <summary>
    /// Add to Scope on a portal: pins <paramref name="nodeIds"/> (one node, or every member a hidden group's portal
    /// stands for) in one commit; ids already pinned stay as they are.
    /// </summary>
    public void AddPortalToScope(IReadOnlyList<string> nodeIds)
    {
        if (!_view.IsArchitectureDagEnabled || _store.Current == null || nodeIds.Count == 0) return;
        _store.Commit(current =>
        {
            if (current == null) return null;
            var pins = (current.SelectedNodeIds ?? Array.Empty<string>()).ToList();
            int before = pins.Count;
            foreach (string nodeId in nodeIds)
            {
                if (!pins.Contains(nodeId, StringComparer.OrdinalIgnoreCase)) pins.Add(nodeId);
            }
            return pins.Count == before ? current : current with { SelectedNodeIds = pins, UpdatedAtUtc = DateTime.UtcNow };
        });
    }

    public void UseSeededScope() =>
        _store.Commit(current => current == null || current.NodeScopeMode == ArchNodeScopeMode.Seeded
            ? current
            : current with { NodeScopeMode = ArchNodeScopeMode.Seeded, UpdatedAtUtc = DateTime.UtcNow });

    public void SaveNodePosition(string nodeId, double topLeftX, double topLeftY)
    {
        if (string.IsNullOrWhiteSpace(nodeId)) return;
        SaveNodePositions(new Dictionary<string, (double X, double Y)>(StringComparer.OrdinalIgnoreCase) { [nodeId] = (topLeftX, topLeftY) }, reproject: false);
    }

    /// <summary>
    /// Saves several cards' positions (groups, projects, steps) in one commit; <paramref name="reproject"/> redraws, so
    /// the shells move the cards (a drag already moved its card, so it does not redraw).
    /// </summary>
    public void SaveNodePositions(IReadOnlyDictionary<string, (double X, double Y)> topLeftByNodeId, bool reproject)
    {
        if (!_view.IsArchitectureDagEnabled || _store.Current == null || topLeftByNodeId.Count == 0) return;
        var byId = new Dictionary<string, (double X, double Y)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, p) in topLeftByNodeId) byId[id] = (Math.Round(p.X, 1), Math.Round(p.Y, 1));

        // An opened group's outside cards are saved on the group: their ids are only meaningful there.
        var outside = new Dictionary<string, (double X, double Y)>(StringComparer.OrdinalIgnoreCase);
        string? openGroupId = _view.ViewLevel == ArchViewLevel.Group ? _view.ActiveGroupId : null;
        if (openGroupId != null)
        {
            foreach (var id in byId.Keys.Where(IsOutsideCardId).ToList())
            {
                outside[id] = byId[id];
                byId.Remove(id);
            }
        }
        var shownOutside = outside.Count == 0 ? Array.Empty<string>()
            : (_view.ArchitectureGraph?.Vertices.OfType<ArchPortalVertex>().Select(v => v.NodeId).ToArray() ?? outside.Keys.ToArray());

        _store.Commit(current =>
        {
            if (current == null) return null;
            var next = current;
            if (openGroupId != null && outside.Count > 0)
            {
                next = ArchSubsystemGrouping.SaveOutsidePositions(next, openGroupId, outside, shownOutside);
            }
            foreach (var group in current.SubsystemGroups ?? Array.Empty<ArchSubsystemGroup>())
            {
                if (byId.TryGetValue(group.Id, out var g)) next = ArchSubsystemGrouping.SavePosition(next, group.Id, g.X, g.Y);
            }

            bool changed = false;
            var updatedSubs = next.Subsystems.Select(sub =>
            {
                var cur = sub;
                if (byId.TryGetValue(cur.Id, out var p))
                {
                    changed = true;
                    cur = cur with { SavedX = p.X, SavedY = p.Y };
                }

                if (cur.Level1Graph != null && cur.Level1Graph.Steps.Any(s => byId.ContainsKey(s.Id)))
                {
                    changed = true;
                    var updatedSteps = cur.Level1Graph.Steps.Select(s =>
                        byId.TryGetValue(s.Id, out var sp) ? s with { SavedX = sp.X, SavedY = sp.Y } : s).ToList();
                    cur = cur with { Level1Graph = cur.Level1Graph with { Steps = updatedSteps } };
                }

                return cur;
            }).ToList();

            return changed ? next with { Subsystems = updatedSubs, UpdatedAtUtc = DateTime.UtcNow } : next;
        }, reproject: reproject);
    }

    /// <summary>An opened group's outside card (<c>portal:in:…</c> / <c>portal:out:…</c>, see ArchGraphProjector.ProjectGroup).</summary>
    internal static bool IsOutsideCardId(string nodeId) => nodeId.StartsWith("portal:", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Saves a whole Level 1 flow's calculated positions, replacing saved ones, and stamps the current layout version so
    /// the flow is not laid out again on its next showing (drags after this are kept as usual).
    /// </summary>
    public void SaveLevel1Layout(string subsystemId, IReadOnlyDictionary<string, (double X, double Y)> topLeftByStepId)
    {
        if (!_view.IsArchitectureDagEnabled || _store.Current == null) return;

        _store.Commit(current =>
        {
            if (current == null || ArchRecordQueries.FindSubsystem(current, subsystemId) is not { Level1Graph: { } l1 } sub) return current;

            var steps = l1.Steps.Select(s => topLeftByStepId.TryGetValue(s.Id, out var p)
                ? s with { SavedX = Math.Round(p.X, 1), SavedY = Math.Round(p.Y, 1) }
                : s).ToList();
            return ArchRecordQueries.WithLevel1Graph(current, sub.Id, l1 with { Steps = steps, LayoutVersion = ArchLevel1Layout.Version });
        }, reproject: false);
    }

    public void SaveInitialPositions(IReadOnlyDictionary<string, (double X, double Y)> topLeftByNodeId)
    {
        if (!_view.IsArchitectureDagEnabled || _store.Current == null || topLeftByNodeId.Count == 0) return;

        _store.Commit(current =>
        {
            if (current == null) return null;

            bool changed = false;
            var updatedSubs = current.Subsystems.Select(sub =>
            {
                var cur = sub;
                if (!cur.SavedX.HasValue && topLeftByNodeId.TryGetValue(cur.Id, out var pos))
                {
                    cur = cur with { SavedX = Math.Round(pos.X, 1), SavedY = Math.Round(pos.Y, 1) };
                    changed = true;
                }

                if (cur.Level1Graph != null)
                {
                    bool l1Changed = false;
                    var updatedSteps = cur.Level1Graph.Steps.Select(s =>
                    {
                        if (!s.SavedX.HasValue && topLeftByNodeId.TryGetValue(s.Id, out var sPos))
                        {
                            l1Changed = true;
                            return s with { SavedX = Math.Round(sPos.X, 1), SavedY = Math.Round(sPos.Y, 1) };
                        }
                        return s;
                    }).ToList();

                    if (l1Changed)
                    {
                        changed = true;
                        cur = cur with { Level1Graph = cur.Level1Graph with { Steps = updatedSteps } };
                    }
                }

                return cur;
            }).ToList();

            var groups = current.SubsystemGroups;
            if (groups != null && groups.Any(g => !g.SavedX.HasValue && topLeftByNodeId.ContainsKey(g.Id)))
            {
                changed = true;
                groups = groups.Select(g => !g.SavedX.HasValue && topLeftByNodeId.TryGetValue(g.Id, out var gPos)
                    ? g with { SavedX = Math.Round(gPos.X, 1), SavedY = Math.Round(gPos.Y, 1) }
                    : g).ToList();
            }

            return changed ? current with { Subsystems = updatedSubs, SubsystemGroups = groups, UpdatedAtUtc = DateTime.UtcNow } : current;
        }, reproject: false);
    }

    public void ResetLayout()
    {
        if (!_view.IsArchitectureDagEnabled || _store.Current == null) return;

        // The Files view saves no positions (it is laid out on every draw): lay it out again, and leave Level 0 alone.
        if (_view.ViewLevel == ArchViewLevel.StructuralFiles)
        {
            _view.RequestReproject();
            return;
        }

        _store.Commit(current =>
        {
            if (current == null) return null;

            if (_view.ViewLevel == ArchViewLevel.Level1 && ArchRecordQueries.FindSubsystem(current, _view.ActiveSubsystemId) is { Level1Graph: { } l1 } sub)
            {
                var cleared = l1 with { Steps = l1.Steps.Select(s => s with { SavedX = null, SavedY = null }).ToList() };
                return ArchRecordQueries.WithLevel1Graph(current, sub.Id, cleared);
            }

            if (_view.ViewLevel == ArchViewLevel.Group && ArchSubsystemGrouping.FindGroup(current, _view.ActiveGroupId) is { } openGroup)
            {
                var members = new HashSet<string>(openGroup.MemberIds, StringComparer.OrdinalIgnoreCase);
                var memberSubs = current.Subsystems.Select(s => members.Contains(s.Id) ? s with { SavedX = null, SavedY = null } : s).ToList();
                var groupsNow = current.SubsystemGroups?.Select(g => ReferenceEquals(g, openGroup) ? g with { OutsidePositions = null } : g).ToList();
                return current with { Subsystems = memberSubs, SubsystemGroups = groupsNow, UpdatedAtUtc = DateTime.UtcNow };
            }

            var subs = current.Subsystems.Select(s => s with { SavedX = null, SavedY = null }).ToList();
            var clearedGroups = current.SubsystemGroups?.Select(g => g with { SavedX = null, SavedY = null, OutsidePositions = null }).ToList();
            return current with { Subsystems = subs, SubsystemGroups = clearedGroups, UpdatedAtUtc = DateTime.UtcNow };
        });
    }

    /// <summary>Inline note edit of a subsystem or step: its title and invariant note (blank keeps the title).</summary>
    public void UpdateNodeMetadata(string nodeId, string? title, string? invariantNote)
    {
        if (!_view.IsArchitectureDagEnabled || _store.Current == null || string.IsNullOrWhiteSpace(nodeId)) return;

        // Not reprojected: the card being edited stays as it is while the user types.
        _store.Commit(current =>
        {
            if (current == null) return null;

            bool changed = false;
            var updatedSubs = current.Subsystems.Select(sub =>
            {
                if (string.Equals(sub.Id, nodeId, StringComparison.OrdinalIgnoreCase))
                {
                    string nextTitle = string.IsNullOrWhiteSpace(title) ? sub.Title : title.Trim();
                    string? nextNote = string.IsNullOrWhiteSpace(invariantNote) ? null : invariantNote.Trim();
                    if (!string.Equals(sub.Title, nextTitle, StringComparison.Ordinal) ||
                        !string.Equals(sub.InvariantNote, nextNote, StringComparison.Ordinal))
                    {
                        changed = true;
                        return sub with { Title = nextTitle, InvariantNote = nextNote, IsUserPinned = true };
                    }
                }

                if (sub.Level1Graph != null && sub.Level1Graph.Steps.Any(s => string.Equals(s.Id, nodeId, StringComparison.OrdinalIgnoreCase)))
                {
                    bool l1Changed = false;
                    var updatedSteps = sub.Level1Graph.Steps.Select(step =>
                    {
                        if (!string.Equals(step.Id, nodeId, StringComparison.OrdinalIgnoreCase)) return step;
                        string nextTitle = string.IsNullOrWhiteSpace(title) ? step.Title : title.Trim();
                        string? nextNote = string.IsNullOrWhiteSpace(invariantNote) ? null : invariantNote.Trim();
                        if (!string.Equals(step.Title, nextTitle, StringComparison.Ordinal) ||
                            !string.Equals(step.InvariantNote, nextNote, StringComparison.Ordinal))
                        {
                            l1Changed = true;
                            return step with { Title = nextTitle, InvariantNote = nextNote, IsUserPinned = true };
                        }
                        return step;
                    }).ToList();

                    if (l1Changed)
                    {
                        changed = true;
                        return sub with { Level1Graph = sub.Level1Graph with { Steps = updatedSteps } };
                    }
                }

                return sub;
            }).ToList();

            return changed ? current with { Subsystems = updatedSubs, UpdatedAtUtc = DateTime.UtcNow } : current;
        }, reproject: false);
    }

    public void ToggleFoundationTier(string subsystemId)
    {
        if (!_view.IsArchitectureDagEnabled || _store.Current == null) return;

        _store.Commit(current =>
        {
            if (current == null) return null;
            var updatedSubs = current.Subsystems.Select(sub =>
            {
                if (!string.Equals(sub.Id, subsystemId, StringComparison.OrdinalIgnoreCase)) return sub;
                var nextTier = sub.Tier == ArchSubsystemTier.SharedFoundation
                    ? ArchSubsystemTier.Primary
                    : ArchSubsystemTier.SharedFoundation;
                return sub with { Tier = nextTier, IsUserPinned = true };
            }).ToList();

            return current with { Subsystems = updatedSubs, UpdatedAtUtc = DateTime.UtcNow };
        });
    }
}
