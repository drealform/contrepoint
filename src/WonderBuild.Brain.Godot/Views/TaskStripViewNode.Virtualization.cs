using System;
using System.Collections.Generic;
using Godot;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

public partial class TaskStripViewNode
{
    private const float TaskItemWidth = 160;
    private const float PlanGroupGap = 6;
    private const float EndSpacerWidth = 32;
    private const float Overscan = TaskItemWidth;

    private readonly List<TimelineSlot> _timelineSlots = new();
    private readonly List<TaskTabViewModel> _watchedCommits = new();
    private readonly Dictionary<TaskTabViewModel, float> _taskPositions = new();
    private readonly Dictionary<int, RealizedTimelineItem> _realizedItems = new();
    private readonly List<int> _itemsToRelease = new();
    private bool _rebuildQueued;
    private bool _realizationQueued;
    private bool _scrollQueued;
    private Callable _realizeVisibleItems;
    private ScrollIntent _pendingScroll;

    private readonly record struct TimelineSlot(
        float Left, float Width, TaskTabViewModel? Task, CommitMarkerViewModel? Commit, bool BridgesPlanGroup)
    {
        public float Right => Left + Width;
    }

    private readonly record struct RealizedTimelineItem(Control Node, Action DetachHandlers);

    private void QueueTimelineRebuild()
    {
        if (_rebuildQueued || !IsInsideTree()) return;
        _rebuildQueued = true;
        Callable.From(RebuildTaskItems).CallDeferred();
    }

    private void RebuildTaskItems()
    {
        using var probe = WonderBuild.Brain.Godot.Common.SaveTimingProbe.Measure("task strip rebuild"); // TEMP [SaveTiming]
        _rebuildQueued = false;
        if (!IsInstanceValid(this) || !IsInsideTree() || _viewModel is not { } vm) return;

        ResetTimeline(releaseViews: true);
        float left = AppendCommitSlots(vm.LeadingCommits, 0, bridgesPlanGroup: false);
        foreach (var tab in vm.TaskTabs)
        {
            _taskPositions.Add(tab, left);
            _timelineSlots.Add(new TimelineSlot(left, TaskItemWidth, tab, null, false));
            left += TaskItemWidth + PlanGroupGap;
            left = AppendCommitSlots(tab.CommitsAfter, left, tab.IsInPlan && !tab.EndsPlanGroup);
            tab.CommitsAfter.CollectionChanged += OnCommitMarkersCollectionChanged;
            _watchedCommits.Add(tab);
        }

        _timelineRow.CustomMinimumSize = new Vector2(left + EndSpacerWidth, _timelineRow.CustomMinimumSize.Y);
        QueueRealization();
    }

    private float AppendCommitSlots(IReadOnlyList<CommitMarkerViewModel> markers, float left, bool bridgesPlanGroup)
    {
        for (int i = 0; i < markers.Count; i++)
        {
            _timelineSlots.Add(new TimelineSlot(left, CommitMarkerWidth, null, markers[i], bridgesPlanGroup));
            left += CommitMarkerWidth + PlanGroupGap;
        }
        return left;
    }

    private void ResetTimeline(bool releaseViews)
    {
        foreach (var tab in _watchedCommits) tab.CommitsAfter.CollectionChanged -= OnCommitMarkersCollectionChanged;
        _watchedCommits.Clear();
        foreach (var item in _realizedItems.Values)
        {
            item.DetachHandlers();
            if (releaseViews) ReleaseNode(item.Node);
        }
        _realizedItems.Clear();
        _timelineSlots.Clear();
        _taskPositions.Clear();
    }

    private void OnTimelineScrolled(double _) => QueueRealization();

    private void OnTimelineRangeChanged()
    {
        QueueRealization();
        QueuePendingScroll();
    }

    private void QueueRealization()
    {
        if (_realizationQueued || !IsInsideTree()) return;
        _realizationQueued = true;
        _realizeVisibleItems.CallDeferred();
    }

    private void RealizeVisibleItems()
    {
        _realizationQueued = false;
        if (!IsInstanceValid(this) || !IsInsideTree() || _viewModel is not { } vm) return;
        if (_timelineScroll.Size.X <= 0) return;

        float scroll = _timelineScroll.ScrollHorizontal;
        float left = scroll - Overscan;
        float right = scroll + _timelineScroll.Size.X + Overscan;
        int first = FindFirstVisibleSlot(left);
        int end = first;
        while (end < _timelineSlots.Count && _timelineSlots[end].Left < right) end++;

        ReleaseItemsOutside(first, end);
        for (int i = first; i < end; i++)
        {
            if (!_realizedItems.ContainsKey(i)) MountItem(i, vm.IsTimelineCollapsed);
        }
    }

    private int FindFirstVisibleSlot(float left)
    {
        int first = 0;
        int end = _timelineSlots.Count;
        while (first < end)
        {
            int middle = first + (end - first) / 2;
            if (_timelineSlots[middle].Right <= left) first = middle + 1;
            else end = middle;
        }
        return first;
    }

    private void ReleaseItemsOutside(int first, int end)
    {
        _itemsToRelease.Clear();
        foreach (int index in _realizedItems.Keys)
        {
            if (index < first || index >= end) _itemsToRelease.Add(index);
        }
        foreach (int index in _itemsToRelease)
        {
            var item = _realizedItems[index];
            item.DetachHandlers();
            ReleaseNode(item.Node);
            _realizedItems.Remove(index);
        }
    }

    private void ReleaseNode(Control node)
    {
        _timelineRow.RemoveChild(node);
        node.QueueFree();
    }

    private void MountItem(int index, bool collapsed)
    {
        var slot = _timelineSlots[index];
        var item = slot.Task is { } task
            ? CreateTaskItem(task, collapsed)
            : CreateCommitMarker(slot.Commit ?? throw new InvalidOperationException("A timeline slot has no item."), collapsed, slot.BridgesPlanGroup);
        item.Node.Position = new Vector2(slot.Left, 0);
        item.Node.Size = new Vector2(slot.Width, collapsed ? CollapsedViewportHeight : ExpandedViewportHeight);
        _timelineRow.AddChild(item.Node);
        _realizedItems.Add(index, item);
    }

    private void QueueScroll(ScrollIntent intent)
    {
        if (intent == ScrollIntent.None || !IsInsideTree()) return;
        _pendingScroll = intent;
        QueuePendingScroll();
    }

    private void QueuePendingScroll()
    {
        if (_pendingScroll == ScrollIntent.None || _scrollQueued) return;
        _scrollQueued = true;
        Callable.From(ApplyPendingScroll).CallDeferred();
    }

    private void ApplyPendingScroll()
    {
        _scrollQueued = false;
        if (_pendingScroll == ScrollIntent.None || !IsInstanceValid(this) || !IsInsideTree() || _viewModel is not { } vm) return;

        var bar = _timelineScroll.GetHScrollBar();
        // ScrollContainer updates the scrollbar range after the row's minimum size changes.
        if (bar.MaxValue < _timelineRow.CustomMinimumSize.X) return;

        var intent = _pendingScroll;
        _pendingScroll = ScrollIntent.None;
        float viewportWidth = (float)bar.Page;
        int maxScroll = (int)Math.Max(0, bar.MaxValue - viewportWidth);
        var selected = vm.SelectedTaskTab;
        if (intent == ScrollIntent.End || selected == null || !_taskPositions.TryGetValue(selected, out float left))
        {
            _timelineScroll.ScrollHorizontal = maxScroll;
            return;
        }

        float scroll = _timelineScroll.ScrollHorizontal;
        if (left - scroll < EnsureVisibleMargin)
            _timelineScroll.ScrollHorizontal = (int)Math.Max(0, left - EnsureVisibleMargin);
        else if (left + TaskItemWidth - scroll > viewportWidth - EnsureVisibleMargin)
            _timelineScroll.ScrollHorizontal = (int)Math.Min(maxScroll, left + TaskItemWidth - viewportWidth + EnsureVisibleMargin);
    }
}
