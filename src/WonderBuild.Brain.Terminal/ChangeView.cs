using System.Windows.Input;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Brain.Terminal;

/// <summary>
/// One change at a time, full screen: Inspection Focus in the terminal. It shows the shared view model's current change
/// and runs its commands, so what is offered, what happens and what comes next are the apps' own.
/// </summary>
public sealed class ChangeView(IInspectionFocusModal focus, ICodeHighlightingService highlighter, TerminalHost host)
{
    /// <summary>A key held down must not apply the change that comes up after the one it was pressed for.</summary>
    private static readonly TimeSpan HeldKey = TimeSpan.FromMilliseconds(700);

    private (object Change, string? Code, object? Steps, SideBySideDiff? Diff, string? Error, string? Warning, string? Need, int Width) _bodyOf;
    private List<string> _body = new();
    private int _top;
    private int _page = 1;
    private DateTime _lastApplyKey;
    private readonly ArmMessage _message = new();

    private InspectionFocusViewModel? Shown => focus.InspectionFocusMutation as InspectionFocusViewModel;

    /// <summary>The app's status as the change on the screen shows it: without what an arm that is over said.</summary>
    public string MessageOf(string status) => Shown is { } change ? _message.Of(status, change.Vertex, change.IsArmed) : status;

    public List<string> Render(int width, int height, string status, bool isError)
    {
        if (Shown is not { } change) return new List<string> { string.Empty };
        BuildBody(change, width);

        var rows = new List<string>
        {
            Term.Fit($" {Term.Paint(Term.Accent + Term.Bold, Term.CleanLine(change.TargetSymbol))}  {Term.Paint(Term.Dim, change.ScopeBadgeText)}", width),
            Term.Fit($" {Term.Paint(Term.Dim, Term.CleanLine(change.FilePath))}", width),
            string.Empty,
        };
        _page = Math.Max(1, height - rows.Count - 3);
        _top = Math.Clamp(_top, 0, Math.Max(0, _body.Count - _page));
        for (int i = 0; i < _page; i++) rows.Add(_top + i < _body.Count ? _body[_top + i] : Term.Paint(Term.Dim, "~"));

        rows.Add(Term.Fit(Term.Paint(isError ? Term.Red : Term.Dim, " " + Term.CleanLine(status)), width));
        string position = change.HasPosition ? Term.CleanLine(change.PositionText) : "Change";
        string scroll = _body.Count <= _page ? "All" : _top == 0 ? "Top" : _top >= _body.Count - _page ? "Bot" : $"{100 * _top / (_body.Count - _page)}%";
        rows.Add(StatusLine("CHANGE", $"{position} │ {change.StateText}", scroll, width));
        rows.Add(Hints(change, width));
        return rows;
    }

    /// <summary>The Neovim-like bar both full-screen views end with: a mode, the middle, and something at the right.</summary>
    public static string StatusLine(string mode, string text, string right, int width)
    {
        string left = Term.Mode + $" {mode} " + Term.Reset + Term.Bar + " ";
        int room = width - mode.Length - 3 - right.Length - 2;
        return left + Term.Fit(Term.CleanLine(text), room, pad: true) + Term.Bar + $" {right} " + Term.Reset;
    }

    public static string Hint(string key, string what) => $"{Term.Bold}{key}{Term.Reset} {Term.Dim}{what}{Term.Reset}";

    /// <summary>One row of hints. On a narrow window the least needed (last) ones go, never the first two or the way back.</summary>
    public static string HintRow(List<string> hints, int width)
    {
        while (hints.Count > 3 && Term.Width(string.Join("   ", hints)) > width - 2) hints.RemoveAt(hints.Count - 2);
        return Term.Fit(" " + string.Join("   ", hints), width);
    }

    private string Hints(InspectionFocusViewModel change, int width)
    {
        var hints = new List<string>();
        void Add(ICommand command, string key, string what)
        {
            if (command.CanExecute(null)) hints.Add(Hint(key, what));
        }

        if (change.IsArmed) Add(focus.LocateAgainCommand, "space", "locate again");
        else if (focus.LocateAndCopyCommand.CanExecute(null)) hints.Add(Hint("space", "arm & locate"));
        else Add(focus.ReArmCommand, "space", "arm again");
        if (focus.DirectApplyCommand.CanExecute(null)) hints.Add(Hint("enter", "apply"));
        else Add(focus.ReDirectApplyCommand, "enter", "apply again");
        if (focus.CanNavigatePrevious || focus.CanNavigateNext) hints.Add(Hint("h/l", "prev/next"));
        Add(focus.DisarmCommand, "d", "disarm");
        Add(focus.MarkDoneCommand, "m", "done");
        if (change.Steps is { Lines.Count: > 0 } steps && focus.ToggleResumeStepCommand.CanExecute(1))
        {
            hints.Add(Hint($"1-{Math.Min(9, steps.Lines.Count)}", "continue from"));
        }
        Add(focus.DiscardCommand, "x", change.IsRejected ? "restore" : "reject");
        Add(focus.RetryCommand, "r", "retry");
        Add(focus.PeekInEditorCommand, "o", "open");
        if (_body.Count > _page) hints.Add(Hint("j/k", "scroll"));
        hints.Add(Hint("q", "back"));
        return HintRow(hints, width);
    }

    /// <summary>Runs the key; the message to show when it can do nothing now, else null.</summary>
    public string? OnKey(TermKey key)
    {
        if (Shown is not { } change) return null;
        if (change.IsManual && key.Char is >= '1' and <= '9')
        {
            int step = key.Char - '0';
            if (!focus.ToggleResumeStepCommand.CanExecute(step)) return "This change has no such step to continue from.";
            focus.ToggleResumeStepCommand.Execute(step);
            return null;
        }
        switch (key.Key)
        {
            case ConsoleKey.Spacebar:
                if (change.IsManual) return MutationHints.DoneByHand;
                return Run(change.IsArmed ? focus.LocateAgainCommand
                    : focus.LocateAndCopyCommand.CanExecute(null) ? focus.LocateAndCopyCommand : focus.ReArmCommand, "Nothing to arm here.");
            case ConsoleKey.Enter:
                bool isHeld = DateTime.UtcNow - _lastApplyKey < HeldKey;
                _lastApplyKey = DateTime.UtcNow;
                if (isHeld || key.IsPasted) return null;
                if (change.IsManual) return MutationHints.DoneByHand;
                return Apply(change);
            case ConsoleKey.M: return Run(focus.MarkDoneCommand, "This change cannot be marked done now.");
            case ConsoleKey.X or ConsoleKey.Delete: return Run(focus.DiscardCommand, "This change cannot be rejected now.");
            case ConsoleKey.R: return Run(focus.RetryCommand, "Nothing to retry here.");
            case ConsoleKey.O: return Run(focus.PeekInEditorCommand, "This change cannot be shown in the editor now.");
            case ConsoleKey.D when !key.Ctrl: return Run(focus.DisarmCommand, "This change is not armed.");
            case ConsoleKey.H or ConsoleKey.LeftArrow: return Go(focus.NavigatePreviousCommand, "This is the first change.");
            case ConsoleKey.L or ConsoleKey.RightArrow: return Go(focus.NavigateNextCommand, "This is the last change.");
            case ConsoleKey.J or ConsoleKey.DownArrow: _top++; return null;
            case ConsoleKey.K or ConsoleKey.UpArrow: _top--; return null;
            case ConsoleKey.PageDown or ConsoleKey.D: _top += _page / 2; return null;
            case ConsoleKey.PageUp: _top -= _page / 2; return null;
            case ConsoleKey.U when key.Ctrl: _top -= _page / 2; return null;
            case ConsoleKey.G: _top = key.Char == 'G' ? int.MaxValue / 2 : 0; return null;
            case ConsoleKey.Q or ConsoleKey.Escape: focus.ExitFocusModeCommand.Execute(null); return null;
            case ConsoleKey.C when key.Ctrl: focus.ExitFocusModeCommand.Execute(null); return null;
        }
        return null;
    }

    private string? Apply(InspectionFocusViewModel change)
    {
        var command = focus.DirectApplyCommand.CanExecute(null) ? focus.DirectApplyCommand : focus.ReDirectApplyCommand;
        if (!change.RequiresHoldToApply || !command.CanExecute(null)) return Run(command, "This change cannot be applied now.");
        _ = ApplyWhenConfirmedAsync(change, command);
        return null;
    }

    // The apps ask for a held button here; a key cannot be held in a terminal, so it asks.
    private async Task ApplyWhenConfirmedAsync(InspectionFocusViewModel change, ICommand command)
    {
        bool yes = await host.ConfirmAsync("Apply this change?", $"{change.ScopeBadgeText} {change.TargetSymbol} in {change.FilePath}");
        if (yes && ReferenceEquals(change, Shown) && command.CanExecute(null)) command.Execute(null);
    }

    private static string? Run(ICommand command, string refusal)
    {
        if (!command.CanExecute(null)) return refusal;
        command.Execute(null);
        return null;
    }

    private string? Go(ICommand command, string refusal)
    {
        _top = 0;
        return Run(command, refusal);
    }

    private void BuildBody(InspectionFocusViewModel change, int width)
    {
        var diff = change.OffersBeforeAfter ? change.BeforeAfterDiff : null;
        var bodyOf = ((object)change, change.Vertex.ReplacementCode, (object?)change.Steps?.Lines, diff, change.Vertex.ErrorMessage, change.Vertex.ValidationWarning,
            change.ApplyHint, width);
        if (bodyOf == _bodyOf) return;
        if (!ReferenceEquals(_bodyOf.Change, change)) _top = 0;
        _bodyOf = bodyOf;

        var body = _body = new List<string>();
        void AddText(string? text, string color)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            body.AddRange(Term.WrapWords(Term.Clean(text).Trim(), width - 2).Select(row => " " + Term.Paint(color, row)));
            body.Add(string.Empty);
        }

        AddText(change.Description, string.Empty);
        AddText(change.Vertex.ErrorMessage, Term.Red);
        AddText(change.Vertex.ValidationWarning, Term.Yellow);
        AddText(change.ApplyHint, Term.Yellow);
        if (change.IsDeleteFile)
        {
            AddText("The file is deleted.", Term.Red);
            return;
        }
        if (diff == null && change.HasAnchor) AddText("Goes at: " + Term.CleanLine(change.AnchorPreview), Term.Dim);

        string language = Path.GetExtension(change.FilePath).TrimStart('.');
        if (diff != null) AddDiff(body, diff, language, width);
        else if (string.IsNullOrEmpty(change.Vertex.ReplacementCode))
        {
            if (change.IsDeleteAction) AddText("The code is deleted.", Term.Red);
            else if (string.IsNullOrEmpty(change.Vertex.ErrorMessage)) AddText($"The {(change.IsManual ? "steps are" : "code is")} still being written…", Term.Dim);
        }
        else if (change.Steps is { } steps) AddSteps(body, steps, width);
        else
        {
            int number = 1;
            foreach (string line in CodeColors.Lines(change.Vertex.ReplacementCode, language, highlighter)) AddCode(body, $"{number++,4} ", string.Empty, line, width);
        }
    }

    /// <summary>A Manual change's steps: the marked one with a pointer, the ones before it ticked and dimmed, names as code.</summary>
    public static void AddSteps(List<string> body, ManualStepsViewModel steps, int width)
    {
        const int gutter = 6;
        foreach (var line in steps.Lines)
        {
            string head = $"{(line.IsResumeStep ? "▶" : line.IsPassed ? "✓" : " ")} {line.Number,2}. ";
            string color = line.IsResumeStep ? Term.Bold : line.IsPassed ? Term.Dim : string.Empty;
            var runs = line.Runs.Select(run => run with { Text = Term.Clean(run.Text).Replace('\n', ' ') }).ToList();
            body.AddRange(MarkdownRows.Prose(runs, color, Term.Paint(line.IsResumeStep ? Term.Yellow : Term.Dim, head), new string(' ', gutter), width - 1));
        }
    }

    // One column, as git shows it: a row that goes above the one that replaces it.
    private void AddDiff(List<string> body, SideBySideDiff diff, string language, int width)
    {
        var after = CodeColors.Lines(SideBySideDiff.TextOf(diff.After), language, highlighter);
        int number = 1;
        var added = new List<string>();
        void Flush()
        {
            body.AddRange(added);
            added.Clear();
        }

        for (int i = 0; i < diff.Before.Count; i++)
        {
            var (old, now) = (diff.Before[i], diff.After[i]);
            if (old.Kind == DiffLineKind.Same)
            {
                Flush();
                AddCode(body, $"{number++,4} ", " ", i < after.Count ? after[i] : Term.Clean(now.Text), width);
                continue;
            }
            if (old.Kind != DiffLineKind.Filler) AddCode(body, "     ", Term.Paint(Term.Red, "-"), Term.Paint(Term.Red, Term.Clean(old.Text)), width);
            if (now.Kind != DiffLineKind.Filler) AddCode(added, $"{number++,4} ", Term.Paint(Term.Green, "+"), Term.Paint(Term.Green, Term.Clean(now.Text)), width);
        }
        Flush();
    }

    private static void AddCode(List<string> body, string number, string mark, string code, int width)
    {
        string gutter = Term.Paint(Term.Dim, number) + (mark.Length > 0 ? mark + " " : string.Empty);
        int room = width - 5 - (mark.Length > 0 ? 2 : 0) - 1;
        bool first = true;
        foreach (string row in Term.Wrap(code, room))
        {
            body.Add((first ? gutter : new string(' ', width - 1 - room)) + row + Term.Reset);
            first = false;
        }
    }
}
