using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// Architecture → Staging Area: "Show in Staging Area" on a node (its Staged badge, its inspector) opens the staging
/// tab with the node's staged file cards outlined, the other file cards faded and the view brought to them; after a
/// few seconds every card looks as before. UI thread.
/// </summary>
internal sealed class ArchStagingLocator
{
    /// <summary>How long the located cards stay outlined (and the others faded).</summary>
    internal static readonly TimeSpan HighlightDuration = TimeSpan.FromSeconds(4);

    private readonly IArchTabView _view;
    private readonly ArchRecordStore _store;
    private readonly IArchHostBridge _hostBridge;
    private readonly IStagingAreaCoordinator _staging;
    private readonly IUiDispatcher _dispatcher;
    private readonly Func<IReadOnlyDictionary<string, ArchLiveContextOverlay>> _overlays;

    private int _generation;
    private List<FileGroupVertex> _touched = new();

    public ArchStagingLocator(
        IArchTabView view,
        ArchRecordStore store,
        IArchHostBridge hostBridge,
        IStagingAreaCoordinator staging,
        IUiDispatcher dispatcher,
        Func<IReadOnlyDictionary<string, ArchLiveContextOverlay>> overlays)
    {
        _view = view;
        _store = store;
        _hostBridge = hostBridge;
        _staging = staging;
        _dispatcher = dispatcher;
        _overlays = overlays;
    }

    /// <summary>The staged files that land on <paramref name="nodeId"/> (a group: on any of its members), sorted.</summary>
    public IReadOnlyList<string> StagedFilesOf(string nodeId)
    {
        var overlays = _overlays();
        var ids = new List<string> { nodeId };
        if (_store.Current is { } arch && ArchSubsystemGrouping.FindGroup(arch, nodeId) is { } group) ids.AddRange(group.MemberIds);
        return ids
            .SelectMany(id => overlays.TryGetValue(id, out var o) ? o.StagedFileList : Array.Empty<string>())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Shows the staged files of <paramref name="nodeId"/> in the Staging Area.</summary>
    public void LocateNode(string nodeId) => Locate(StagedFilesOf(nodeId), TitleOf(nodeId));

    /// <summary>Shows one staged file (workspace-relative) in the Staging Area.</summary>
    public void LocateFile(string relativeFile) => Locate(new[] { relativeFile }, System.IO.Path.GetFileName(relativeFile));

    /// <summary>Brings the active plan's task card <paramref name="taskNumber"/> into view in the Staging Area.</summary>
    public void LocatePlanTask(int taskNumber)
    {
        var graph = _staging.StagingGraph as StagingGraph;
        var card = graph?.Vertices.OfType<PlanTaskVertex>().FirstOrDefault(v => v.Task.Number == taskNumber);
        _view.RaiseJumpToStaging();
        if (card == null)
        {
            _view.StatusMessage = $"The Staging Area does not show task #{taskNumber} right now.";
            return;
        }
        _view.StatusMessage = $"Showing task #{taskNumber} in the Staging Area.";
        graph!.RequestLocate(new IStagingVertex[] { card });
    }

    private void Locate(IReadOnlyList<string> files, string what)
    {
        var wanted = new HashSet<string>(files.Select(f => ArchSymbolUtilities.NormalizeRelativePath(f)), StringComparer.OrdinalIgnoreCase);
        var graph = _staging.StagingGraph as StagingGraph;
        var cards = graph?.Vertices.OfType<FileGroupVertex>().ToList() ?? new List<FileGroupVertex>();
        string? wsRoot = _store.Current?.WorkspaceRoot ?? _hostBridge.WorkspaceRootPath;
        var roots = string.IsNullOrWhiteSpace(wsRoot) ? Array.Empty<string>() : new[] { wsRoot };
        var located = cards.Where(c => wanted.Contains(ArchSymbolUtilities.NormalizeRelativePath(c.FilePath, roots))).ToList();

        ClearHighlight();
        _view.RaiseJumpToStaging();
        if (located.Count == 0)
        {
            _view.StatusMessage = wanted.Count == 0
                ? $"Nothing staged for {what}."
                : $"The Staging Area does not show the staged {(wanted.Count == 1 ? "file" : "files")} of {what} right now.";
            return;
        }

        foreach (var card in cards)
        {
            bool hit = located.Contains(card);
            card.IsArchLocated = hit;
            card.IsArchDimmed = !hit;
        }
        _touched = cards;
        _view.StatusMessage = $"Showing {ArchGraphProjector.Plural(located.Count, "staged file")} of {what} in the Staging Area.";
        graph!.RequestLocate(located);

        int generation = ++_generation;
        _ = Task.Delay(HighlightDuration).ContinueWith(
            _ => _dispatcher.InvokeAsync(() => { if (generation == _generation) ClearHighlight(); }),
            TaskScheduler.Default);
    }

    private void ClearHighlight()
    {
        foreach (var card in _touched)
        {
            card.IsArchLocated = false;
            card.IsArchDimmed = false;
        }
        _touched = new List<FileGroupVertex>();
    }

    private string TitleOf(string nodeId)
    {
        if (_store.Current is not { } arch) return nodeId;
        if (ArchSubsystemGrouping.FindGroup(arch, nodeId) is { } group) return group.Title;
        if (ArchRecordQueries.FindSubsystem(arch, nodeId) is { } sub) return sub.Title;
        if (ArchRecordQueries.FindStep(arch, nodeId) is { } found) return found.Step.Title;
        return nodeId;
    }
}
