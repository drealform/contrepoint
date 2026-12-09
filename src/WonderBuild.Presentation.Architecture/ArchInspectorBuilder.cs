using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Level1;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// Builds the inspector of the selected node, or the current view's overview when nothing is selected (UI thread, no
/// state of its own). The node's actions are the same list a right-click menu shows.
/// </summary>
internal sealed partial class ArchInspectorBuilder
{
    private readonly IArchTabView _view;
    private readonly ArchRecordStore _store;
    private readonly ArchNavigation _navigation;
    private readonly ArchLlmActions _llm;
    private readonly ArchIssuesBuilder _issues;
    private readonly Func<(int Count, int Tokens)?> _shownUpdateEstimate;
    private readonly IArchNodeActions _actions;
    private readonly ArchStepConnectionsBuilder _connections;

    /// <param name="shownUpdateEstimate">The Update estimate of the shown Level 1 flow (from the last projection).</param>
    public ArchInspectorBuilder(
        IArchTabView view,
        ArchRecordStore store,
        ArchNavigation navigation,
        ArchLlmActions llm,
        ArchIssuesBuilder issues,
        Func<(int Count, int Tokens)?> shownUpdateEstimate,
        IArchNodeActions actions,
        ArchStepConnectionsBuilder connections)
    {
        _connections = connections;
        _view = view;
        _store = store;
        _navigation = navigation;
        _llm = llm;
        _issues = issues;
        _shownUpdateEstimate = shownUpdateEstimate;
        _actions = actions;
    }

    /// <summary>
    /// The single action a card shows on the canvas, the one most reached for on that kind of node: Open (group),
    /// Open flow / Map flow (subsystem), Code (step: jump to its anchor),
    /// Go (portal), Open (a file card of the Files / Code view). Null when the node has none; the inspector and the
    /// right-click menu keep the full list.
    /// </summary>
    public ArchActionItem? CardActionFor(IArchPositionedVertex vertex)
    {
        if (_store.Current is not { } arch) return null;
        string id = vertex.NodeId;
        switch (vertex)
        {
            case ArchGroupVertex:
                return new ArchActionItem("Open", new RelayCommand(() => _actions.OpenGroup(id)), "Shows this group's projects.");
            case ArchSubsystemVertex:
                if (ArchRecordQueries.FindSubsystem(arch, id) is not { } sub) return null;
                if (sub.Level1Graph != null) return new ArchActionItem("Open flow", new RelayCommand(() => _actions.ZoomInSubsystem(id)), "Shows this project's mapped steps.");
                if (sub.Tier == ArchSubsystemTier.TestSuite) return null;
                return _llm.MapFlowAction(sub) is { } map ? map with { Label = "Map flow", ToolTip = $"{map.Label}. {map.ToolTip}" } : null;
            case ArchStepVertex { OpenRoomCommand: { } openRoom } roomStep:
                return new ArchActionItem(OpenRoomLabel, openRoom, roomStep.RoomToolTip);
            case ArchStepVertex step:
                var anchor = arch.Subsystems
                    .Where(s => string.Equals(s.Id, step.SubsystemId, StringComparison.OrdinalIgnoreCase))
                    .SelectMany(s => s.Level1Graph?.Steps ?? Array.Empty<ArchStepNode>())
                    .FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase))
                    ?.SafeAnchors.FirstOrDefault();
                if (anchor == null) return null;
                string file = anchor.RelativeFilePath, symbol = anchor.SymbolPath;
                return new ArchActionItem(EditorCardLabel, new AsyncRelayCommand(() => _actions.LocateAnchorAsync(file, symbol)), $"Opens {file} at {symbol} in the editor.");
            case ArchPortalVertex portal:
                return portal.NavigateCommand != null ? new ArchActionItem("Go to", portal.NavigateCommand, "Opens the project this link leads to.") : null;
            case ArchFlowCardVertex flowCard:
                return flowCard.OpenCommand != null ? new ArchActionItem("Open", flowCard.OpenCommand, $"Shows the {flowCard.Title} flow's steps.") : null;
            case ArchRoomLinkVertex { Kind: ArchRoomLinkKind.Area } areaCard:
                return AreaOf(arch, areaCard) is { } found && _llm.MapAreaAction(found.Sub, found.Area) is { } mapArea
                    // Short like the project card's "Map flow": the card is narrow; the files and cost are in the tooltip.
                    ? mapArea with { Label = "Map", ToolTip = $"{mapArea.Label}. {mapArea.ToolTip}" }
                    : null;
            case ArchRoomLinkVertex roomLink:
                return roomLink.OpenCommand != null
                    ? new ArchActionItem(roomLink.Kind switch { ArchRoomLinkKind.More => ArchNavigation.FlowsOverviewLabel, ArchRoomLinkKind.Jump => ArchNavigation.ShowLabel, ArchRoomLinkKind.Ghost => "Go to", _ => OpenRoomLabel }, roomLink.OpenCommand, roomLink.ToolTip)
                    : null;
            case ArchGhostVertex ghost:
                return ghost.TaskNumbers.Count == 1 ? ShowTaskAction(ghost.TaskNumbers[0], "Show task") : null;
            case ArchStructuralFileVertex fileCard:
                // Short: the label sits in the card's footer beside the type count.
                return fileCard.LocateFileCommand != null
                    ? new ArchActionItem(EditorCardLabel, fileCard.LocateFileCommand, $"Opens {fileCard.RelativeFilePath} in the editor.")
                    : null;
            default:
                return null;
        }
    }

    /// <summary>The inspector of <paramref name="nodeId"/> (the overview when null), its Map heading naming the model.</summary>
    public ArchInspectorModel Build(string? nodeId) => WithMapHeading(BuildCore(nodeId));

    private ArchInspectorModel WithMapHeading(ArchInspectorModel model)
    {
        model.MapSectionTitle = $"Map with {_llm.PaidModelName}";
        return model;
    }

    private ArchInspectorModel BuildCore(string? nodeId)
    {
        var arch = _store.Current;
        if (arch == null) return BuildOverview(null);
        if (string.IsNullOrWhiteSpace(nodeId)) return BuildOverview(arch);

        _navigation.ShownVertices.TryGetValue(nodeId, out var shown);
        if (shown is ArchPortalVertex portal) return BuildPortalInspector(portal);
        if (shown is ArchStructuralFileVertex file) return BuildFileInspector(file);
        if (shown is ArchGhostVertex ghost) return BuildGhostInspector(ghost);
        if (shown is ArchRoomLinkVertex roomLink) return BuildRoomLinkInspector(arch, roomLink);
        if (ArchSubsystemGrouping.FindGroup(arch, nodeId) is { } group) return BuildGroupInspector(arch, group, shown as ArchGroupVertex);
        if (ArchRecordQueries.FindSubsystem(arch, nodeId) is { } sub) return BuildSubsystemInspector(arch, sub, shown as ArchSubsystemVertex);
        if (ArchRecordQueries.FindStep(arch, nodeId) is { } found) return BuildStepInspector(found.Parent, found.Step, shown as ArchStepVertex);
        return BuildOverview(arch);
    }

    private ArchInspectorModel BuildOverview(WorkspaceArchitectureRecord? arch)
    {
        if (arch == null)
        {
            return new ArchInspectorModel
            {
                Title = "Workspace",
                Details = new[] { "Next: open this tab to build the map (0 LLM tokens)." }
            };
        }

        var details = new List<string>();
        var actions = new List<ArchActionItem>();
        switch (_view.ViewLevel)
        {
            case ArchViewLevel.Group:
                if (ArchSubsystemGrouping.FindGroup(arch, _view.ActiveGroupId) is { } group)
                {
                    details.Add($"{ArchGraphProjector.Plural(group.MemberIds.Count, "project")} in this group");
                    if (!string.IsNullOrWhiteSpace(group.Summary)) details.Add(group.Summary!);
                    // The shown group's own actions (they were in ⋯, which keeps only actions on the view as drawn).
                    string shownGroupId = group.Id;
                    actions.Add(new ArchActionItem("Rename group…", new RelayCommand(() => _actions.RequestEdit(shownGroupId))) { Section = ArchActionSection.Edit });
                    actions.Add(new ArchActionItem("Ungroup", new RelayCommand(() => _actions.Ungroup(shownGroupId)), "Shows its projects as standalone cards again.", IsDestructive: true));
                }
                break;
            case ArchViewLevel.Level1:
                if (_navigation.ResolveActiveSubsystem() is { Level1Graph: { } l1 } flowSub)
                {
                    int anchored = l1.Steps.Count(s => s.SafeAnchors.Count > 0);
                    details.Add($"{ArchGraphProjector.Plural(l1.Steps.Count, "step")} · {anchored} anchored in code");
                    if (_store.Report.SubsystemResults.TryGetValue(flowSub.Id, out var flowSt) && flowSt.OwnedFileCount > 0)
                    {
                        details.Add($"Steps anchor {flowSt.CoveredFileCount} of {flowSt.OwnedFileCount} files");
                    }
                    // The open flow's own actions, so they need no trip back to the top level.
                    if (ArchStillCorrect.ForSubsystem(flowSub.Id, flowSt, _actions) is { } stillCorrect) actions.Add(stillCorrect);
                    if (_llm.MapCalledAction(flowSub) is { } called) actions.Add(called);
                    if (_llm.MapRestAction(flowSub) is { } rest) actions.Add(rest);
                    actions.AddRange(AreaActions(flowSub));
                    // A room shown: pin it as a run's scope, and its own focus text (Remap this room sends it).
                    if (ArchRoomTree.From(l1)?.Find(_navigation.ActiveFlowId) is { } shownRoom)
                    {
                        if (_llm.RemapRoomAction(flowSub, shownRoom.FlowId) is { } remapRoom) actions.Add(remapRoom);
                        actions.Add(PinRoomAction(arch, flowSub.Id, shownRoom));
                        if (ArchRoomActions.Remove(_actions, flowSub.Id, shownRoom) is { } removeRoom) actions.Add(removeRoom);
                        string? roomFocus = l1.SafeFlows.FirstOrDefault(f => string.Equals(f.Id, shownRoom.FlowId, StringComparison.OrdinalIgnoreCase))?.MapFocus;
                        if (!string.IsNullOrWhiteSpace(roomFocus)) details.Add($"Room focus: {roomFocus}");
                        actions.Add(MapFocusAction(flowSub.Id, shownRoom.FlowId, roomFocus));
                    }
                    if (!string.IsNullOrWhiteSpace(flowSub.MapFocus)) details.Add($"Map focus: {flowSub.MapFocus}");
                    actions.Add(MapFocusAction(flowSub.Id, null, flowSub.MapFocus));
                    if (_llm.RemapFlowAction(flowSub) is { } remapFlow) actions.Add(remapFlow);
                    if (ArchRoomActions.RemoveFlowMap(_actions, flowSub) is { } removeFlow) actions.Add(removeFlow);
                }
                break;
            case ArchViewLevel.StructuralFiles:
                details.Add(_view.ViewCaptionText);
                break;
            default:
            {
                // The top level's grouping (Auto-group when it is not already the primary action) and Refine names.
                if (_view.PrimaryAction == null) actions.Add(ArchShellStateBuilder.AutoGroupAction(_view));
                if (_llm.RefineNamesAction() is { } refine) actions.Add(refine);
                int primary = arch.Subsystems.Count(s => s.Tier == ArchSubsystemTier.Primary);
                int foundations = arch.Subsystems.Count(s => s.Tier == ArchSubsystemTier.SharedFoundation);
                int tests = arch.Subsystems.Count(s => s.Tier == ArchSubsystemTier.TestSuite);
                int groups = ArchSubsystemGrouping.EffectiveGroups(arch).Count;
                string line = $"{ArchGraphProjector.Plural(primary, "project")} · {ArchGraphProjector.Plural(foundations, "foundation")} · {ArchGraphProjector.Plural(tests, "test suite")}";
                details.Add(groups > 0 ? $"{line} · {ArchGraphProjector.Plural(groups, "group")}" : line);
                break;
            }
        }

        details.Add(IssueSummary());
        details.Add(NextStepHint(arch));

        var primaryAction = _view.PrimaryAction;
        return new ArchInspectorModel
        {
            KindLabel = "Overview",
            Title = _view.Breadcrumb.LastOrDefault()?.Label ?? "Workspace",
            Subtitle = _view.ViewCaptionText,
            Details = details,
            Actions = primaryAction != null ? actions.Prepend(primaryAction).ToList() : actions
        };
    }

    private string IssueSummary()
    {
        var issues = _view.Issues;
        if (issues.Count == 0) return "No hints";
        var byKind = issues
            .GroupBy(i => i.Kind)
            .Select(g => g.Key switch
            {
                ArchIssueKind.Divergence => ArchGraphProjector.Plural(g.Count(), "call not in the flow", "calls not in the flow"),
                ArchIssueKind.ForbiddenViolation => ArchGraphProjector.Plural(g.Count(), "dependency to avoid", "dependencies to avoid"),
                ArchIssueKind.ForbiddenRule => ArchGraphProjector.Plural(g.Count(), "avoid rule"),
                ArchIssueKind.NewDependency => ArchGraphProjector.Plural(g.Count(), "new dependency", "new dependencies"),
                ArchIssueKind.Drift => ArchGraphProjector.Plural(g.Count(), "flow") + " to update",
                ArchIssueKind.GitBaseline => "git baseline moved",
                ArchIssueKind.MultiRoot => "files in several roots",
                _ => "strict scope falls back"
            });
        return $"{_view.IssuesChipText}: {string.Join(", ", byKind)}";
    }

    private string NextStepHint(WorkspaceArchitectureRecord arch)
    {
        if (_view.PrimaryAction is { } primaryAction) return $"Next: {primaryAction.Label}.";
        if (_view.Issues.Any(i => i.Kind is ArchIssueKind.Divergence or ArchIssueKind.ForbiddenViolation or ArchIssueKind.Drift or ArchIssueKind.GitBaseline))
        {
            return "Next: look at the hints when you have a moment.";
        }
        return _view.ViewLevel switch
        {
            ArchViewLevel.Group => "Next: double-click a project to see its flow or files.",
            ArchViewLevel.Level1 => "Next: select a step to see its code anchors; double-click to open it in the editor.",
            ArchViewLevel.StructuralFiles => "Next: double-click a file to open it in the editor.",
            _ => ArchSubsystemGrouping.EffectiveGroups(arch).Count > 0
                ? "Next: double-click a group or project to look inside."
                : "Next: double-click a project to see its flow or files."
        };
    }

    private ArchInspectorModel BuildGroupInspector(WorkspaceArchitectureRecord arch, ArchSubsystemGroup group, ArchGroupVertex? card)
    {
        string groupId = group.Id;
        var pins = new HashSet<string>(arch.SelectedNodeIds ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        bool allPinned = group.MemberIds.Count > 0 && group.MemberIds.All(pins.Contains);

        var details = new List<string>();
        if (!string.IsNullOrWhiteSpace(group.Summary)) details.Add(group.Summary!);
        if (card != null)
        {
            if (card.HasStalenessWarning) details.Add($"Flows: {card.StalenessPillText}");
            if (card.HasScopeBadge) details.Add(card.ScopeBadgeText!);
            if (card.HasStagedBadge) details.Add(card.StagedBadgeText!);
            if (card.HasPlannedBadge) details.Add(card.PlannedBadgeText!);
        }

        var members = new List<ArchInspectorLink>();
        foreach (var memberId in group.MemberIds)
        {
            if (ArchRecordQueries.FindSubsystem(arch, memberId) is not { } member) continue;
            string id = member.Id;
            members.Add(new ArchInspectorLink(member.Title, ArchGraphProjector.SubsystemMetaText(member), new RelayCommand(() => _actions.OpenNode(id))));
        }

        var memberSet = new HashSet<string>(group.MemberIds, StringComparer.OrdinalIgnoreCase);
        var staged = StagedParts(groupId);
        return new ArchInspectorModel
        {
            NodeId = groupId,
            KindLabel = "Group",
            Title = group.Title,
            Subtitle = $"{ArchGraphProjector.Plural(group.MemberIds.Count, "project")} · " +
                       (group.IsUserEdited ? "edited by you" : string.Equals(group.Source, ArchSubsystemGroup.LlmSource, StringComparison.OrdinalIgnoreCase) ? "refined" : "auto-grouped"),
            Details = details,
            Sections = staged.Sections,
            Actions = WithStagedFirst(staged.Action, new[]
            {
                new ArchActionItem("Open group", new RelayCommand(() => _actions.OpenGroup(groupId))),
                new ArchActionItem(allPinned ? "Unpin scope" : "Pin as scope", new RelayCommand(() => _actions.TogglePinGroup(groupId)),
                    "Pins every project of the group into the next run's scope.") { Section = ArchActionSection.NextRun },
                new ArchActionItem("Rename / edit note…", new RelayCommand(() => _actions.RequestEdit(groupId))) { Section = ArchActionSection.Edit },
                new ArchActionItem("Ungroup", new RelayCommand(() => _actions.Ungroup(groupId)), "Shows its projects as standalone cards again.", IsDestructive: true) { Section = ArchActionSection.Edit }
            }),
            Rules = RulesTouching(arch, memberSet),
            Members = members
        };
    }

    private ArchInspectorModel BuildSubsystemInspector(WorkspaceArchitectureRecord arch, ArchSubsystemNode sub, ArchSubsystemVertex? card)
    {
        string id = sub.Id;
        _store.Report.SubsystemResults.TryGetValue(sub.Id, out var st);
        bool pinned = (arch.SelectedNodeIds ?? Array.Empty<string>()).Contains(sub.Id, StringComparer.OrdinalIgnoreCase);
        bool onMap = _view.ViewLevel is ArchViewLevel.Level0 or ArchViewLevel.Group;

        string tier = sub.Tier switch
        {
            ArchSubsystemTier.SharedFoundation => "Foundation",
            ArchSubsystemTier.TestSuite => "Test suite",
            _ => "Project"
        };
        // The counts are said once: a mapped project's on its Flow line, an unmapped one's here.
        string subtitle = sub.Level1Graph != null ? tier : $"{tier} · {ArchGraphProjector.SubsystemMetaText(sub)}";
        if (ArchRecordQueries.GroupIdOf(arch, sub.Id) is { } groupId && ArchSubsystemGrouping.FindGroup(arch, groupId) is { } group) subtitle += $" · in {group.Title}";

        var details = new List<string>();
        if (WithoutFileCount(sub.Summary) is { Length: > 0 } summary) details.Add(summary);
        if (!string.IsNullOrWhiteSpace(sub.InvariantNote)) details.Add($"Invariant: {sub.InvariantNote}");
        if (!string.IsNullOrWhiteSpace(sub.MapFocus)) details.Add($"Map focus: {sub.MapFocus}");
        details.Add(sub.Level1Graph != null
            ? $"Flow: {ArchGraphProjector.Plural(sub.Level1Graph.Steps.Count, "step")}{ArchCardDetails.CoverageSuffix(st?.CoveredFileCount ?? 0, st?.OwnedFileCount ?? 0)}"
            : "Flow: not mapped yet");
        var chips = new List<ArchInspectorChip>();
        if (st != null)
        {
            if (st.BrokenStepCount > 0) chips.Add(new($"{st.BrokenStepCount} stale", $"{ArchGraphProjector.Plural(st.BrokenStepCount, "step")}: the anchored code is gone."));
            if (st.DriftedStepCount > 0) chips.Add(new($"{st.DriftedStepCount} drifted", $"{ArchGraphProjector.Plural(st.DriftedStepCount, "step")}: an anchored signature changed."));
            int inProgress = st.UnsavedStepCount + st.UncommittedStepCount;
            if (st.EditedStepCount > 0)
            {
                chips.Add(new($"{st.EditedStepCount} edited",
                    $"{ArchGraphProjector.Plural(st.EditedStepCount, "step")}: an anchored body changed" + (inProgress > 0 ? $" ({inProgress} not committed yet)." : ".")));
            }
            if (st.UnmappedFiles.Count > 0) chips.Add(new($"{st.UnmappedFiles.Count} new", $"{ArchGraphProjector.Plural(st.UnmappedFiles.Count, "new file")} not in the flow yet."));
            // The toolbar banner already says when the baseline moved (branch or history); said here only without it.
            if (string.IsNullOrWhiteSpace(_view.GitBaselineNotice))
            {
                if (st.IsHistoryRewritten) details.Add("Mapped on a commit that is no longer in the history.");
                else if (st.IsBranchMismatch && !string.IsNullOrWhiteSpace(st.SyncedBranch)) details.Add($"Mapped on branch '{st.SyncedBranch}'.");
            }
        }
        if (card != null)
        {
            if (card.HasScopeBadge) details.Add(card.ScopeBadgeText!);
            if (card.HasStagedBadge) details.Add(card.StagedBadgeText!);
            if (card.HasPlannedBadge) details.Add(card.PlannedBadgeText!);
            if (card.IsBlastRadius) details.Add("Blast radius: touched outside the pinned scope.");
        }

        var actions = new List<ArchActionItem>();
        if (sub.Level1Graph != null) actions.Add(new ArchActionItem("Open flow", new RelayCommand(() => _actions.ZoomInSubsystem(id))));
        actions.Add(new ArchActionItem("Open files", new RelayCommand(() => _actions.OpenStructuralView(id))));
        if (_llm.MapFlowAction(sub) is { } map) actions.Add(map);
        if (sub.Level1Graph != null)
        {
            var update = _view.ViewLevel == ArchViewLevel.Level1 && string.Equals(_view.ActiveSubsystemId, sub.Id, StringComparison.OrdinalIgnoreCase)
                ? _shownUpdateEstimate()
                : _llm.EstimateUpdate(sub, st);
            if (update is { } u) actions.Add(_llm.UpdateAction(sub, u));
            if (ArchStillCorrect.ForSubsystem(sub.Id, st, _actions) is { } stillCorrect) actions.Add(stillCorrect);
            if (ArchNotInFlow.ForSubsystem(sub.Id, st, _actions) is { } notInFlow) actions.Add(notInFlow);
            if (_llm.MapCalledAction(sub) is { } called) actions.Add(called);
            if (_llm.MapRestAction(sub) is { } rest) actions.Add(rest);
            // Each area's Map is drawn on its row in Coverage; the right-click menu keeps them here.
            actions.AddRange(AreaActions(sub).Select(a => a with { IsInRow = true }));
            // Last: a full paid redo, for a flow mapped badly or by an older version, even when nothing drifted.
            if (_llm.RemapFlowAction(sub) is { } remap) actions.Add(remap);
        }
        actions.Add(new ArchActionItem(pinned ? "Unpin scope" : "Pin as scope", new RelayCommand(() => _actions.TogglePinScope(id)),
            "Pins this project into the next run's scope.") { Section = ArchActionSection.NextRun });
        AddFocusActions(actions, arch, id);
        actions.Add(new ArchActionItem("Ask about it", new RelayCommand(() => _actions.RequestQuickAsk(id))) { Section = ArchActionSection.NextRun });
        actions.Add(new ArchActionItem("Edit note…", new RelayCommand(() => _actions.RequestEdit(id))) { Section = ArchActionSection.Edit });
        if (sub.Tier != ArchSubsystemTier.TestSuite) actions.Add(MapFocusAction(id, null, sub.MapFocus));
        // Shown once, in the Rules section (the right-click menu adds it to the list).
        ArchActionItem? addRule = onMap
            ? new ArchActionItem("Avoid…", new RelayCommand(() => _actions.BeginForbid(id)), "Pick a project this one should not depend on (a hint, never a block).") { Section = ArchActionSection.Rules }
            : null;
        if (onMap && ArchSubsystemGrouping.IsGroupable(sub))
        {
            actions.Add(new ArchActionItem("Group with…", new RelayCommand(() => _actions.BeginGroupWith(id)),
                "Pick a project to group with, or a group to add this one to.") { Section = ArchActionSection.Edit });
            if (ArchSubsystemGrouping.GroupContaining(arch, id) is { } ownGroup)
            {
                actions.Add(new ArchActionItem("Remove from group", new RelayCommand(() => _actions.RemoveFromGroup(id)),
                    $"Shows this project as its own card, outside '{ownGroup.Title}'.") { Section = ArchActionSection.Edit });
            }
        }
        if (sub.Tier != ArchSubsystemTier.TestSuite)
        {
            actions.Add(new ArchActionItem(
                sub.Tier == ArchSubsystemTier.SharedFoundation ? "Back to the map" : "Move to Foundations",
                new RelayCommand(() => _actions.ToggleFoundationTier(id))) { Section = ArchActionSection.Edit });
        }
        // Destructive, last.
        if (ArchRoomActions.RemoveFlowMap(_actions, sub) is { } removeFlow) actions.Add(removeFlow);

        var staged = StagedParts(id);
        return new ArchInspectorModel
        {
            NodeId = id,
            KindLabel = "Project",
            Title = sub.Title,
            Subtitle = subtitle,
            Details = details,
            Chips = chips,
            Actions = WithStagedFirst(staged.Action, actions),
            Rules = RulesTouching(arch, new HashSet<string>(new[] { id }, StringComparer.OrdinalIgnoreCase)),
            AddRuleAction = addRule,
            Sections = WithStagedFirst(staged.Sections, CoverageSection(sub, st))
        };
    }

    /// <summary>
    /// A project summary without its "N files" part ("Domain &amp; runtime subsystem · 43 files · 95 types" keeps the role
    /// and the types): the file count is on the subtitle or the Flow line already.
    /// </summary>
    internal static string? WithoutFileCount(string? summary)
    {
        if (string.IsNullOrWhiteSpace(summary)) return summary;
        var parts = summary.Split(" · ").Where(p => !System.Text.RegularExpressions.Regex.IsMatch(p.Trim(), @"^\d+ files?$"));
        return string.Join(" · ", parts);
    }

    /// <summary>The most staged files the "Staged" section lists; the rest are counted.</summary>
    private const int MaxStagedShown = 12;

    /// <summary>
    /// For a node the staged change set touches: "Show in Staging Area" (first in the actions) and a "Staged" section
    /// listing the files, each finding its card in the Staging Area. Nothing when no staged change lands on the node.
    /// </summary>
    private (ArchActionItem? Action, IReadOnlyList<ArchInspectorSection> Sections) StagedParts(string nodeId)
    {
        var files = _actions.StagedFilesOf(nodeId);
        if (files.Count == 0) return (null, Array.Empty<ArchInspectorSection>());

        var action = new ArchActionItem(
            "Show in Staging Area",
            new RelayCommand(() => _actions.LocateInStaging(nodeId)),
            $"Opens the Staging Area on {ArchGraphProjector.Plural(files.Count, "staged file")} of this node, outlined for a few seconds.");
        var links = files
            .Take(MaxStagedShown)
            .Select(file =>
            {
                string folder = Path.GetDirectoryName(file)?.Replace('\\', '/') ?? string.Empty;
                return new ArchInspectorLink(Path.GetFileName(file), folder, new RelayCommand(() => _actions.LocateStagedFile(file)));
            })
            .ToList();
        string note = "Generated but not applied yet; click a file to find it in the Staging Area.";
        if (files.Count > MaxStagedShown) note += $" +{files.Count - MaxStagedShown} more.";
        return (action, new[] { new ArchInspectorSection("Staged", links, note) });
    }

    private static IReadOnlyList<ArchActionItem> WithStagedFirst(ArchActionItem? staged, IReadOnlyList<ArchActionItem> actions) =>
        staged == null ? actions : new[] { staged }.Concat(actions).ToList();

    private static IReadOnlyList<ArchInspectorSection> WithStagedFirst(IReadOnlyList<ArchInspectorSection> staged, IReadOnlyList<ArchInspectorSection> sections) =>
        staged.Count == 0 ? sections : staged.Concat(sections).ToList();

    /// <summary>A step's kind as the inspector words it, in a step's own inspector and in a room's step list.</summary>
    private static string StepKindName(ArchStepKind kind) => kind switch
    {
        ArchStepKind.Decision => "Decision",
        ArchStepKind.Boundary => "Boundary",
        ArchStepKind.ErrorHandler => "Error handler",
        _ => "Step"
    };

    private ArchInspectorModel BuildStepInspector(ArchSubsystemNode parent, ArchStepNode step, ArchStepVertex? card)
    {
        string id = step.Id;
        var arch = _store.Current!;
        ArchSubsystemStalenessResult? st = null;
        ArchStepStalenessResult? stepSt = null;
        if (_store.Report.SubsystemResults.TryGetValue(parent.Id, out st)) st.StepResults.TryGetValue(step.Id, out stepSt);
        bool pinned = (arch.SelectedNodeIds ?? Array.Empty<string>()).Contains(step.Id, StringComparer.OrdinalIgnoreCase);

        string kind = StepKindName(step.Kind);

        var details = new List<string>();
        if (!string.IsNullOrWhiteSpace(step.BehaviorSummary)) details.Add(step.BehaviorSummary);
        if (!string.IsNullOrWhiteSpace(step.InvariantNote)) details.Add($"Invariant: {step.InvariantNote}");
        if (ArchGraphProjector.FlowTitleOf(parent.Level1Graph, step) is { } flowTitle) details.Add($"Flow: {flowTitle}");
        string? roomPin = pinned ? null : (arch.SelectedNodeIds ?? Array.Empty<string>()).Where(ArchRoomPins.IsRoomPin)
            .FirstOrDefault(p => ArchRoomPins.StepIdsOf(arch, p).Contains(step.Id, StringComparer.OrdinalIgnoreCase));
        if (roomPin != null) details.Add($"Pinned through its room: {ArchRoomPins.Label(arch, roomPin)}.");
        var signal = _llm.RoomSignalsOf(parent).For(step.Id);
        // The step's own code: what its anchors point at.
        if (signal?.Weight is { Anchors: > 0 } weight)
        {
            details.Add($"Size: {ArchViewProjector.WeightSizeText(weight)}");
        }
        // What lies behind the step: the code no step covers that its code reaches, and the model's reason.
        if (signal is { } behind && (behind.Files.Count > 0 || behind.Hint != null))
        {
            string reach = behind.Files.Count > 0
                ? $"Behind it: {ArchGraphProjector.Plural(behind.Files.Count, "file")} no step covers, {ArchViewProjector.FormatLines(behind.Lines)}" +
                  (behind.Weight.Anchors > 0 && !behind.Weight.IsCodeGone ? $" ({ArchViewProjector.FormatLines(behind.Weight.Lines + behind.Lines)} with its own)" : string.Empty)
                : "Behind it: no uncovered code found";
            if (behind.Hint != null) reach += $" · model: {behind.Hint}";
            details.Add(behind.IsSuggested ? $"{reach} (worth a room)" : reach);
        }
        var staleness = stepSt?.Staleness ?? ArchNodeStaleness.Clean;
        switch (staleness)
        {
            case ArchNodeStaleness.Broken: details.Add("Stale: an anchored file or symbol is gone."); break;
            case ArchNodeStaleness.Drifted: details.Add("Drifted: an anchored signature changed."); break;
            case ArchNodeStaleness.Edited:
                details.Add(stepSt!.IsUnsaved ? "Edited in unsaved editor buffers."
                    : stepSt.IsUncommitted ? "Edited in uncommitted changes."
                    : "Edited: an anchored body changed (committed since the sync).");
                break;
        }
        if (card != null)
        {
            if (card.HasSplitScopeWarning) details.Add(card.SplitScopeWarningText!);
            if (card.HasScopeBadge) details.Add(card.ScopeBadgeText!);
            if (card.HasStagedBadge) details.Add(card.StagedBadgeText!);
            if (card.HasPlannedBadge) details.Add(card.PlannedBadgeText!);
        }

        var anchorSt = (stepSt?.Anchors ?? Array.Empty<ArchAnchorStalenessResult>())
            .GroupBy(a => $"{a.Anchor.RelativeFilePath}::{a.Anchor.SymbolPath}", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Staleness, StringComparer.OrdinalIgnoreCase);
        var members = step.SafeAnchors.Select(a =>
        {
            string file = a.RelativeFilePath;
            string symbol = a.SymbolPath;
            anchorSt.TryGetValue($"{file}::{symbol}", out var aSt);
            return new ArchInspectorLink(
                $"{System.IO.Path.GetFileName(file)} : {symbol}",
                aSt == ArchNodeStaleness.Clean ? file : $"{file} · {ArchStepVertex.StalenessName(aSt)}",
                new AsyncRelayCommand(() => _actions.LocateAnchorAsync(file, symbol)));
        }).ToList();

        var actions = new List<ArchActionItem>();
        if (step.SafeAnchors.FirstOrDefault() is { } first)
        {
            actions.Add(new ArchActionItem("Open in editor", new AsyncRelayCommand(() => _actions.LocateAnchorAsync(first.RelativeFilePath, first.SymbolPath))));
        }
        // A step pinned through its room is unpinned with its room (pinning the step alone would be refused).
        actions.Add(roomPin != null && ArchRoomPins.Resolve(arch, roomPin) is { } pinnedRoom
            ? PinRoomAction(arch, pinnedRoom.Subsystem.Id, pinnedRoom.Room)
            : new ArchActionItem(pinned ? "Unpin scope" : "Pin as scope", new RelayCommand(() => _actions.TogglePinScope(id)),
                "Pins this step's code into the next run's scope.") { Section = ArchActionSection.NextRun });
        AddFocusActions(actions, arch, id);
        if (staleness is (ArchNodeStaleness.Broken or ArchNodeStaleness.Drifted or ArchNodeStaleness.Edited) &&
            _llm.EstimateUpdate(parent, st, includeEdited: true) is { } update)
        {
            actions.Add(_llm.UpdateAction(parent, update));
        }
        if (ArchStillCorrect.ForStep(parent.Id, stepSt, _actions) is { } stillCorrect) actions.Add(stillCorrect);
        if (_llm.ExpandRoomAction(parent, step) is { } expand) actions.Add(expand);
        // One step is rarely big enough for a room: offer it with a neighbour, which goes into the room too.
        actions.AddRange(_llm.ExpandRoomWithActions(parent, step));
        // Expanded into a room: going in comes first; the step stands for the room, so the room's own controls and status
        // are here too (Pin room, its steps, what needs an update there).
        ArchInspectorSection? roomSteps = null;
        if (parent.Level1Graph?.SafeFlows.FirstOrDefault(f => string.Equals(f.ParentStepId, step.Id, StringComparison.OrdinalIgnoreCase)) is { } stepRoom)
        {
            string roomFlowId = stepRoom.Id;
            actions.Insert(0, new ArchActionItem(OpenRoomLabel, new RelayCommand(() => _actions.OpenRoom(roomFlowId, null)),
                $"Opens the room {stepRoom.Title}: what happens inside this step."));
            if (ArchRoomTree.From(parent.Level1Graph)?.Find(roomFlowId) is { } hostedRoom)
            {
                bool pinActionIsThisRoom = roomPin != null && ArchRoomPins.Resolve(arch, roomPin) is { } viaRoom &&
                                           string.Equals(viaRoom.Room.FlowId, roomFlowId, StringComparison.OrdinalIgnoreCase);
                if (!pinActionIsThisRoom) actions.Add(PinRoomAction(arch, parent.Id, hostedRoom));
                if (ArchRoomActions.Remove(_actions, parent.Id, hostedRoom) is { } removeRoom) actions.Add(removeRoom);
                roomSteps = RoomStepsSection(parent, roomFlowId, hostedRoom.StepCount);
            }
            if (card is { RoomDirtyStepCount: > 0 } dirtyRoom) details.Add($"{ArchGraphProjector.Plural(dirtyRoom.RoomDirtyStepCount, "step")} in its room need an update.");
            if (card is { RoomPlannedText: { } plannedRoom }) details.Add($"{plannedRoom}: the active plan changes code in its room.");
            if (card is { RoomIsHere: true }) details.Add("The file open in the editor is in its room.");
        }
        if (step.SafeAnchors.Count > 0)
        {
            actions.Add(new ArchActionItem("Open its files", new RelayCommand(() => _actions.OpenStepFiles(id)),
                roomSteps != null || card is { HasRoom: true }
                    ? "Shows this step's files and the files they use or are used by (double-clicking the step goes into its room)."
                    : "Shows this step's files and the files they use or are used by (double-clicking the step does the same)."));
        }
        actions.Add(new ArchActionItem("Ask about it", new RelayCommand(() => _actions.RequestQuickAsk(id))) { Section = ArchActionSection.NextRun });
        actions.Add(new ArchActionItem("Edit note…", new RelayCommand(() => _actions.RequestEdit(id))) { Section = ArchActionSection.Edit });

        var staged = StagedParts(id);
        return new ArchInspectorModel
        {
            NodeId = id,
            KindLabel = "Step",
            Title = step.Title,
            Subtitle = $"{kind} · {parent.Title}",
            Details = details,
            Actions = WithStagedFirst(staged.Action, actions),
            Members = members,
            Sections = WithStagedFirst(staged.Sections, _connections.Build(parent, step)
                .Concat(roomSteps != null ? new[] { roomSteps } : Array.Empty<ArchInspectorSection>())
                .Concat(TraceSection(arch, parent, step)).ToList())
        };
    }

    /// <summary>Plan here… / Task here… on a real project or step (the same list feeds the right-click menu).</summary>
    private void AddFocusActions(List<ArchActionItem> actions, WorkspaceArchitectureRecord arch, string id)
    {
        if (!ArchEditActions.CanFocusOn(arch, id)) return;
        actions.Add(new ArchActionItem(PlanHereLabel, new RelayCommand(() => _actions.FocusNextRunOn(id, asTask: false)),
            "Switches to Plan mode with the next plan focused on this code; type the request.") { Section = ArchActionSection.NextRun });
        actions.Add(new ArchActionItem(TaskHereLabel, new RelayCommand(() => _actions.FocusNextRunOn(id, asTask: true)),
            "Switches to Task mode with the next task focused on this code; type the request.") { Section = ArchActionSection.NextRun });
    }

    public const string PlanHereLabel = "Plan here…";

    /// <summary>Enters a room (its card, its step, a door).</summary>
    public const string OpenRoomLabel = "Open room";

    /// <summary>Opens code in the editor from a card's footer (short; the inspector says "Open in editor").</summary>
    public const string EditorCardLabel = "Editor ↗";
    public const string TaskHereLabel = "Task here…";

    private static ArchInspectorModel BuildPortalInspector(ArchPortalVertex portal)
    {
        var actions = new List<ArchActionItem>();
        if (portal.NavigateCommand != null) actions.Add(new ArchActionItem("Go to", portal.NavigateCommand));
        if (portal.AddToScopeCommand != null) actions.Add(new ArchActionItem("Add to scope", portal.AddToScopeCommand) { Section = ArchActionSection.NextRun });
        return new ArchInspectorModel
        {
            NodeId = portal.NodeId,
            KindLabel = "Link",
            Title = portal.Label,
            Subtitle = portal.IsIncoming ? "Comes in from outside this view" : "Leads outside this view",
            Actions = actions
        };
    }

    /// <summary>The most new files a ghost's inspector lists; the rest are counted.</summary>
    private const int MaxGhostFilesShown = 12;

    /// <summary>
    /// A ghost card (a project the plan creates): its new files and one Show task per task number. Nothing to bind, pin
    /// or plan here: the plan owns it, and the real card replaces it once the code exists.
    /// </summary>
    private ArchInspectorModel BuildGhostInspector(ArchGhostVertex ghost)
    {
        var links = ghost.NewFiles
            .Take(MaxGhostFilesShown)
            .Select(f =>
            {
                string folder = Path.GetDirectoryName(f)?.Replace('\\', '/') ?? string.Empty;
                return new ArchInspectorLink(Path.GetFileName(f), folder, new RelayCommand(() => _actions.LocateStagedFile(f)));
            })
            .ToList();
        string note = "Planned, not written yet; a staged file opens in the Staging Area.";
        if (ghost.NewFiles.Count > MaxGhostFilesShown) note += $" +{ghost.NewFiles.Count - MaxGhostFilesShown} more.";

        return new ArchInspectorModel
        {
            NodeId = ghost.NodeId,
            KindLabel = "Planned project",
            Title = ghost.Title,
            Subtitle = ghost.StatusBadgeText ?? string.Empty,
            Details = new[]
            {
                ghost.HasProjectMarker ? "The plan creates this project." : "The plan creates these files where no project owns code yet.",
                "Once the code exists, the next refresh draws the real project here and this card goes."
            },
            Actions = ghost.TaskNumbers.Select(n => ShowTaskAction(n, $"Show task #{n}")).ToList(),
            Sections = new[] { new ArchInspectorSection("New files", links, note) }
        };
    }

    private ArchActionItem ShowTaskAction(int taskNumber, string label) =>
        new(label, new RelayCommand(() => _actions.ShowPlanTask(taskNumber)),
            $"Shows task #{taskNumber} in the Staging Area and lights its footprint on the map.");

    private static ArchInspectorModel BuildFileInspector(ArchStructuralFileVertex file) => new()
    {
        NodeId = file.NodeId,
        KindLabel = "File",
        Title = file.FileName,
        Subtitle = file.RelativeFilePath,
        Details = new[] { file.SymbolsSummary },
        Actions = file.LocateFileCommand != null
            ? new[] { new ArchActionItem("Open in editor", file.LocateFileCommand) }
            : Array.Empty<ArchActionItem>()
    };

    private IReadOnlyList<ArchInspectorRule> RulesTouching(WorkspaceArchitectureRecord arch, HashSet<string> nodeIds) =>
        ArchForbiddenEdges.Describe(arch)
            .Where(r => nodeIds.Contains(r.SourceId) || nodeIds.Contains(r.TargetId))
            .Select(r => new ArchInspectorRule(r.Key, r.Text, _issues.UnforbidAction(r.Key)))
            .ToList();
}
