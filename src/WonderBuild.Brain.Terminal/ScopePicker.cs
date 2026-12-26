using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Terminal;

/// <summary>
/// /scope: what the next runs may search. The whole workspace, the workspace's folder scopes and what is pinned on the
/// Architecture map, in the prompt's place as /model is. Each tick holds at once and is saved with the workspace, for the
/// other apps too.
/// </summary>
public sealed class ScopePicker(AgentConfigViewModel config)
{
    private sealed record Row(string Name, string What, bool IsTicked, Action Toggle);

    // The pins as the picker opened, so one taken away here can be put back: only the map can pin anew.
    private IReadOnlyList<ArchPinnedScopeItem> _pins = [];
    private string? _pinsWorkspace;
    private int _selected;

    public bool IsOpen { get; private set; }

    /// <summary>The scope in the status line; null when a run searches everything as usual.</summary>
    public static string? StatusOf(AgentConfigViewModel config)
    {
        string scope = config.ScopeChipText;
        string? narrowed = scope == "Scope: ALL" ? null : scope;
        return config.IsQuickMode ? AgentConfigViewModel.QuickChipLead + scope : narrowed;
    }

    public void Open()
    {
        _pins = config.ArchScope.PinnedItems.ToList();
        _pinsWorkspace = config.ArchScope.MapWorkspaceKey;
        _selected = 0;
        IsOpen = true;
    }

    public (List<string> Rows, int CursorRow, int CursorColumn) Render(int width, int height)
    {
        var choices = Choices();
        _selected = Math.Clamp(_selected, 0, choices.Count - 1);
        var rows = new List<string>
        {
            Term.Paint(Term.Dim, new string('─', width)),
            Term.Fit($" {Term.Bold}Scope{Term.Reset}  {Term.Paint(Term.Dim, "what the next runs search")}", width),
        };
        bool isEmpty = choices.Count == 1;
        int page = Math.Max(1, height - rows.Count - (isEmpty ? 3 : 2));
        int top = Math.Clamp(_selected - page + 1, 0, Math.Max(0, choices.Count - page));
        int names = Math.Min(28, choices.Max(choice => Term.Width(choice.Name)));
        for (int i = top; i < Math.Min(choices.Count, top + page); i++)
        {
            string name = $"{(choices[i].IsTicked ? "[x]" : "[ ]")} {Term.Fit(choices[i].Name, names, pad: true)}";
            rows.Add(Term.Fit((i == _selected ? $" {Term.Accent}❯ {name}{Term.Reset}" : $"   {name}") + "  " + Term.Paint(Term.Dim, choices[i].What), width));
        }
        if (isEmpty) rows.Add(Term.Fit(Term.Paint(Term.Dim, "   This workspace has no scopes: make them in Settings › Workspace in the WPF or Godot app."), width));
        rows.Add(Term.Fit($" {ChangeView.Hint("space", "tick")}   {ChangeView.Hint("enter", "close")}", width));
        return (rows, rows.Count - 1, 0);
    }

    public void OnKey(TermKey key)
    {
        if (key.IsPasted) return;
        switch (key.Key)
        {
            case ConsoleKey.UpArrow or ConsoleKey.K: _selected = Math.Max(0, _selected - 1); break;
            case ConsoleKey.DownArrow or ConsoleKey.J: _selected++; break;
            case ConsoleKey.Spacebar:
                var choices = Choices();
                choices[Math.Clamp(_selected, 0, choices.Count - 1)].Toggle();
                break;
            case ConsoleKey.Enter or ConsoleKey.Escape or ConsoleKey.Q: IsOpen = false; break;
            case ConsoleKey.C when key.Ctrl: IsOpen = false; break;
        }
    }

    // Read anew each time: the workspace's scopes can be loaded again while the picker is open.
    private List<Row> Choices()
    {
        var pinned = config.ArchScope.PinnedItems;
        // The editor can switch the workspace while the list is open: the pins of the one before are not this one's.
        bool isSameMap = string.Equals(_pinsWorkspace, config.ArchScope.MapWorkspaceKey, StringComparison.OrdinalIgnoreCase);
        var pins = (isSameMap ? _pins : []).Concat(pinned).DistinctBy(pin => pin.NodeId).ToList();
        var rows = new List<Row>
        {
            new("All", "the whole workspace", pinned.Count == 0 && !config.AvailableScopes.Any(scope => scope.IsSelected), ChooseAll),
        };
        rows.AddRange(pins.Select(pin =>
        {
            bool isPinned = pinned.Any(p => p.NodeId == pin.NodeId);
            return new Row(Term.CleanLine(pin.Label), $"pinned on the map ({pin.Kind})", isPinned, () =>
            {
                if (isPinned) config.ArchScope.Unpin(pin.NodeId);
                else config.ArchScope.Pin(pin.NodeId);
            });
        }));
        rows.AddRange(config.AvailableScopes.Select(scope =>
            new Row(Term.CleanLine(scope.Name), Term.CleanLine(string.Join(", ", scope.FolderPatterns)), scope.IsSelected, () => Toggle(scope))));
        return rows;
    }

    private void ChooseAll()
    {
        config.ClearAllScopes();
        if (config.ArchScope.HasPinnedArchNodes) config.ArchScope.ClearPinnedArchNodes();
    }

    /// <summary>
    /// The first folder scope ticked here takes the place of what the map has pinned; a pin can be ticked again beside it,
    /// and then stays when more folder scopes are ticked.
    /// </summary>
    private void Toggle(ScopeSelectionItemViewModel scope)
    {
        bool isFirst = !config.AvailableScopes.Any(other => other.IsSelected);
        if (isFirst && config.ArchScope.HasPinnedArchNodes) config.ArchScope.ClearPinnedArchNodes();
        scope.IsSelected = !scope.IsSelected;
    }
}
