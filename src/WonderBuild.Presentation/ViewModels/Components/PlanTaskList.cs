using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace WonderBuild.Presentation.ViewModels.Components;

/// <summary>
/// A plan's task rows in run order. Keeps the one rule of a plan's order: <c>needs</c> point backwards. It numbers
/// the rows, offers each row the rows above it as possible needs, and only moves a row where that rule still holds.
/// </summary>
internal sealed class PlanTaskList
{
    private readonly Action<PlanTaskItemViewModel> _onNeedsChanged;

    public PlanTaskList(ObservableCollection<PlanTaskItemViewModel> items, Action<PlanTaskItemViewModel> onNeedsChanged)
    {
        Items = items ?? throw new ArgumentNullException(nameof(items));
        _onNeedsChanged = onNeedsChanged ?? throw new ArgumentNullException(nameof(onNeedsChanged));
    }

    public ObservableCollection<PlanTaskItemViewModel> Items { get; }

    /// <summary>Replaces the rows; <paramref name="needs"/> holds each row's selected earlier tasks.</summary>
    public void Reset(IEnumerable<PlanTaskItemViewModel> rows, IReadOnlyDictionary<Guid, IReadOnlyCollection<Guid>> needs)
    {
        Items.Clear();
        foreach (var row in rows) Items.Add(row);
        Rebuild(needs);
    }

    public void Add(PlanTaskItemViewModel row)
    {
        var needs = CurrentNeeds();
        Items.Add(row);
        Rebuild(needs);
    }

    /// <summary>Removes the row and drops it from the needs of the rows after it.</summary>
    public bool Remove(PlanTaskItemViewModel row)
    {
        if (!Items.Contains(row)) return false;
        var needs = CurrentNeeds();
        Items.Remove(row);
        Rebuild(needs.Where(kv => kv.Key != row.Id)
            .ToDictionary(kv => kv.Key, kv => (IReadOnlyCollection<Guid>)kv.Value.Where(id => id != row.Id).ToList()));
        return true;
    }

    /// <summary>A row cannot move past a row it needs, or past one that needs it.</summary>
    public bool CanMove(PlanTaskItemViewModel row, int offset) => Items.Contains(row) && WhyCannotMove(row, offset) == null;

    /// <summary>
    /// Why <paramref name="row"/> cannot move by <paramref name="offset"/> ("Task 2 depends on this task", "It is the first
    /// task"), for the move buttons' tooltips; null when it can.
    /// </summary>
    public string? WhyCannotMove(PlanTaskItemViewModel row, int offset)
    {
        int index = Items.IndexOf(row);
        if (index < 0) return null;
        int target = index + offset;
        if (target < 0) return "It is the first task";
        if (target >= Items.Count) return "It is the last task";

        var neighbour = Items[target];
        if (offset < 0 && row.SelectedNeeds.Contains(neighbour.Id)) return $"It depends on task {neighbour.Number}";
        if (offset > 0 && neighbour.SelectedNeeds.Contains(row.Id)) return $"Task {neighbour.Number} depends on this task";
        return null;
    }

    public bool Move(PlanTaskItemViewModel row, int offset)
    {
        if (!CanMove(row, offset)) return false;
        var needs = CurrentNeeds();
        int index = Items.IndexOf(row);
        Items.Move(index, index + offset);
        Rebuild(needs);
        return true;
    }

    /// <summary>The need options that name <paramref name="row"/> follow its title.</summary>
    public void RefreshLabelsOf(PlanTaskItemViewModel row)
    {
        foreach (var option in Items.SelectMany(t => t.Needs).Where(o => o.TaskId == row.Id))
        {
            option.Label = Label(row);
        }
    }

    private Dictionary<Guid, IReadOnlyCollection<Guid>> CurrentNeeds() =>
        Items.ToDictionary(t => t.Id, t => (IReadOnlyCollection<Guid>)t.SelectedNeeds);

    private void Rebuild(IReadOnlyDictionary<Guid, IReadOnlyCollection<Guid>> needs)
    {
        for (int i = 0; i < Items.Count; i++)
        {
            var row = Items[i];
            row.Number = i + 1;
            var selected = needs.TryGetValue(row.Id, out var ids) ? ids : Array.Empty<Guid>();

            row.Needs.Clear();
            for (int j = 0; j < i; j++)
            {
                var earlier = Items[j];
                row.Needs.Add(new PlanNeedOptionViewModel(earlier.Id, earlier.Number, Label(earlier), selected.Contains(earlier.Id), () => OnNeedToggled(row)));
            }
        }

        foreach (var row in Items)
        {
            row.NotifyNeedsChanged();
            row.RefreshCommands();
        }
    }

    /// <summary>A need was ticked or cleared: which rows can move (and why not) changes with it.</summary>
    private void OnNeedToggled(PlanTaskItemViewModel row)
    {
        _onNeedsChanged(row);
        foreach (var item in Items) item.RefreshCommands();
    }

    private static string Label(PlanTaskItemViewModel row) => $"{row.Number}. {row.Title}";
}
