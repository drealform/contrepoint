using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Terminal;

/// <summary>What a key in the timeline asked for.</summary>
public enum TimelineChoice { None, Back, Open, NewSession }

/// <summary>A session's timeline as a list, oldest first: Enter opens a run, h and l go to the older and the newer session.</summary>
public sealed class TimelineView(SessionHistoryViewModel history)
{
    private int _selected;
    private int _top;
    // Until a key moves it, the selection stays on the run shown now (else the last one) while a session loads.
    private bool _hasMoved;

    public TaskTabViewModel? Selected => _selected >= 0 && _selected < history.TaskTabs.Count ? history.TaskTabs[_selected] : null;

    public void Open() => _hasMoved = false;

    public List<string> Render(int width, int height, string status, bool isError)
    {
        if (!_hasMoved) _selected = history.SelectedTaskTab is { } tab && history.TaskTabs.IndexOf(tab) is >= 0 and var shown ? shown : history.TaskTabs.Count - 1;
        _selected = Math.Clamp(_selected, 0, Math.Max(0, history.TaskTabs.Count - 1));
        var rows = new List<string>
        {
            Term.Fit($" {Term.Paint(Term.Accent + Term.Bold, Term.CleanLine(history.SelectedSession?.Title ?? "Session"))}  {Term.Paint(Term.Dim, SessionPlace())}", width),
            string.Empty,
        };
        int page = Math.Max(1, height - rows.Count - 3);
        _top = Math.Clamp(_top, Math.Max(0, _selected - page + 1), _selected);
        if (history.TaskTabs.Count == 0) rows.Add(Term.Paint(Term.Dim, "   Nothing here yet: this session has no runs."));
        for (int i = _top; i < Math.Min(history.TaskTabs.Count, _top + page); i++) rows.Add(Row(history.TaskTabs[i], i == _selected, width));
        while (rows.Count < height - 3) rows.Add(Term.Paint(Term.Dim, "~"));

        rows.Add(Term.Fit(Term.Paint(isError ? Term.Red : Term.Dim, " " + Term.CleanLine(status)), width));
        rows.Add(ChangeView.StatusLine("TIMELINE", history.WorkspaceName ?? string.Empty, $"{(history.TaskTabs.Count == 0 ? 0 : _selected + 1)}/{history.TaskTabs.Count}", width));
        rows.Add(ChangeView.HintRow([ChangeView.Hint("enter", "open"), ChangeView.Hint("h/l", "older/newer"),
            ChangeView.Hint("n", "new session"), ChangeView.Hint("j/k", "move"), ChangeView.Hint("q", "back")], width));
        return rows;
    }

    // The list has the newest session first.
    private string SessionPlace() => history.SelectedSession is { } session && history.AvailableSessions.Count > 1
        ? $"{history.AvailableSessions.Count - history.AvailableSessions.IndexOf(session)} of {history.AvailableSessions.Count}"
        : string.Empty;

    private void GoToSession(int step)
    {
        if (history.SelectedSession is not { } session || !history.CanSwitchSession) return;
        int next = history.AvailableSessions.IndexOf(session) + step;
        if (next < 0 || next >= history.AvailableSessions.Count) return;
        _hasMoved = false;
        history.SelectedSession = history.AvailableSessions[next];
    }

    private static string Row(TaskTabViewModel tab, bool isSelected, int width)
    {
        string state = $"{tab.StateBadgeText.ToLowerInvariant()}{(tab.HasMutations ? " " + tab.MutationProgressText : string.Empty)}";
        string end = $"{state,16}  {tab.StartedAtUtc.ToLocalTime():MMM d HH:mm}";
        string start = $" {(isSelected ? "❯" : " ")} {tab.PromptTypeBadge,-4}  ";
        string title = Term.Fit(Term.CleanLine(tab.Title), Math.Max(4, width - Term.Width(start) - Term.Width(end) - 3), pad: true);
        return isSelected
            ? Term.Fit(Term.Paint(Term.Accent + Term.Bold, start + title) + "  " + end, width)
            : Term.Fit(Term.Paint(Term.Dim, start) + title + "  " + Term.Paint(Term.Dim, end), width);
    }

    public TimelineChoice OnKey(TermKey key)
    {
        if (key.Key is ConsoleKey.J or ConsoleKey.K or ConsoleKey.G or ConsoleKey.DownArrow or ConsoleKey.UpArrow) _hasMoved = true;
        switch (key.Key)
        {
            case ConsoleKey.H or ConsoleKey.LeftArrow: GoToSession(1); break;
            case ConsoleKey.L or ConsoleKey.RightArrow: GoToSession(-1); break;
            case ConsoleKey.J or ConsoleKey.DownArrow: _selected++; break;
            case ConsoleKey.K or ConsoleKey.UpArrow: _selected--; break;
            case ConsoleKey.G: _selected = key.Char == 'G' ? int.MaxValue : 0; break;
            case ConsoleKey.Enter: return Selected == null ? TimelineChoice.None : TimelineChoice.Open;
            case ConsoleKey.N: return TimelineChoice.NewSession;
            case ConsoleKey.Q or ConsoleKey.Escape: return TimelineChoice.Back;
            case ConsoleKey.C when key.Ctrl: return TimelineChoice.Back;
        }
        return TimelineChoice.None;
    }
}
