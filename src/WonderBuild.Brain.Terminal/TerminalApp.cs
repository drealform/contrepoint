using System.Windows.Input;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Segments;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using WonderBuild.Presentation.ViewModels;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Terminal;

/// <summary>
/// The terminal front end: a prompt (Task, Bug, Ask) under a scrolling transcript, one full-screen view of a change and
/// one of the session's timeline. The apps' shared view models do the work; this only draws them and passes keys on.
/// It draws ten times a second and writes only what changed, so nothing here follows single properties.
/// </summary>
public sealed class TerminalApp
{
    // Drawn at one size and weight in every terminal font. Not "·" (tiny), not "✶" (Consolas has its own, smaller than the
    // others, which come from a fallback font), not "✳" or "✴" (some terminals draw them as emoji).
    private const string Spinner = "✢✲✻✵✻✲";
    private static readonly TimeSpan FlashTime = TimeSpan.FromSeconds(4);

    private static readonly (string Name, string What)[] Commands =
    [
        ("/changes", "review the changes, one at a time"),
        ("/retry", "write the code again for the changes that failed"),
        ("/timeline", "the runs of this session"),
        ("/new", "start a new session"),
        ("/model", "choose the model, or add one"),
        ("/scope", "choose what the next runs search"),
        ("/task", "ask for a change"),
        ("/bug", "describe a bug to fix"),
        ("/ask", "ask a question, nothing is changed"),
        ("/quit", "close Contrepoint"),
    ];

    private sealed record Question(string Title, string Message, IReadOnlyList<string> Choices, TaskCompletionSource<int> Answer)
    {
        // The last choice is the safe way out (IUserConfirmationService).
        public int Selected { get; set; } = Choices.Count - 1;
    }

    private readonly MainWindowViewModel _main;
    private readonly IUiDispatcher _dispatcher;
    private readonly Screen _screen = new();
    private readonly PromptBox _box = new();
    private readonly ChangeView _changes;
    private readonly TimelineView _timeline;
    private readonly ModelPicker _models = new();
    private readonly ScopePicker _scopes;
    private string _scopeBefore = string.Empty;
    private readonly FirstStartQuickAdd _quickAdd;
    private readonly Queue<Question> _questions = new();
    private readonly TaskCompletionSource _quit = new();
    private bool _isTimelineOpen;
    private bool _isAnswering;
    private string _printedAnswer = string.Empty;
    private MarkdownReader _answerReader = new();
    private readonly RunPhases _phases = new();
    private DateTime _runStarted;
    private bool _wasWorking;
    // A Task or Bug run's design is shown while its code is written: the text and the change ids printed so far.
    private bool _isBuilding;
    private string _printedNotes = string.Empty;
    private string _printedChanges = string.Empty;
    private bool _isRetrying;
    private TaskCompletionInfo? _finished;
    private string? _flash;
    private DateTime _flashUntil;
    /// <summary>The notice only holds while a run goes, so the run's end takes it away.</summary>
    private bool _flashEndsWithRun;
    private DateTime _quitAskedAt;
    private string _lastStatus = string.Empty;
    private DateTime _statusSince;

    public TerminalApp(MainWindowViewModel main, ICodeHighlightingService highlighter, FirstStartQuickAdd quickAdd, IUiDispatcher dispatcher, TerminalHost host)
    {
        _main = main;
        _dispatcher = dispatcher;
        _quickAdd = quickAdd;
        _changes = new ChangeView(main.FocusModal, highlighter, host);
        _timeline = new TimelineView(main.History);
        _scopes = new ScopePicker(main.AgentConfig);
        host.Ask = AskAsync;
        host.Close = Quit;
        host.Notify = Flash;
        main.PromptExecution.TaskStarting += OnTaskStarting;
        main.PromptExecution.TaskFinished += info => _finished = info;
    }

    public void Quit() => _quit.TrySetResult();

    /// <summary>Runs until the user or the editor closes the app.</summary>
    public async Task RunAsync()
    {
        _screen.Print($"\n {Term.Paint(Term.Accent + Term.Bold, "✻ Contrepoint")} {Term.Paint(Term.Dim, typeof(TerminalApp).Assembly.GetName().Version?.ToString(3) ?? "")}\n");
        if (_main.AgentConfig.AvailableProfiles.Count == 0)
        {
            string advice = $"{Term.Paint(Term.Yellow, "No model is set up yet.")} Type /model to add one.";
            _screen.Print(string.Join("\n", Term.WrapWords(advice, _screen.Width - 3).Select(row => " " + row)) + "\n");
        }
        if (_main.History.IsEphemeralFallback)
        {
            string warning = $"{Term.Paint(Term.Red, "The history cannot be opened, so nothing from this run of Contrepoint is kept.")} {Term.CleanLine(_main.History.FallbackReason)}";
            _screen.Print(string.Join("\n", Term.WrapWords(warning, _screen.Width - 3).Select(row => " " + row)) + "\n");
        }
        _box.Remember(_main.PromptExecution.UserPrompt ?? string.Empty);
        while (!_quit.Task.IsCompleted)
        {
            Draw();
            await Task.WhenAny(_quit.Task, Task.Delay(100));
        }
        _screen.Close();
    }

    // ---------------------------------------------------------------- drawing

    private void Draw()
    {
        if (_quit.Task.IsCompleted) return;
        FollowRun();
        PrintProgress();
        int width = _screen.Width, height = _screen.Height;
        var question = Asked is { } next ? QuestionRows(next, width) : new List<string>();
        var (status, isError) = Status();

        if (_isTimelineOpen || IsReviewing)
        {
            int room = Math.Max(6, height - question.Count);
            var rows = _isTimelineOpen ? _timeline.Render(width, room, status, isError) : _changes.Render(width, room, status, isError);
            rows.AddRange(question);
            _screen.DrawFull(rows.Count > height ? rows.GetRange(rows.Count - height, height) : rows);
            return;
        }
        DrawPrompt(width, height, question, status, isError);
    }

    private void DrawPrompt(int width, int height, List<string> question, string status, bool isError)
    {
        // The last column stays free: a full row would wrap the cursor on some terminals.
        int inner = width - 1;
        string? working = null;
        if (_main.IsWorking)
        {
            string glyph = Spinner[(int)(DateTime.UtcNow.Ticks / 1_200_000 % Spinner.Length)].ToString();
            int seconds = (int)(DateTime.UtcNow - _runStarted).TotalSeconds;
            int? files = _main.HasHydrationFiles ? _main.HydrationFiles.Count : null;
            var changes = _main.Staging.OrderedMutationQueue;
            working = _phases.Row(glyph, phase => RunPhases.CountOf(phase, files, changes), _main.Status ?? string.Empty, $"({seconds}s · esc to stop)", inner);
        }
        bool isFlash = _flash != null && DateTime.UtcNow < _flashUntil;
        // While a run goes, the shared status only repeats the phase; what a key answered is shown under it.
        bool isShown = isFlash || (working == null && (isError || DateTime.UtcNow - _statusSince < FlashTime));
        var rows = StatusRows(working, isShown ? status : string.Empty, isError, inner);

        if (question.Count > 0)
        {
            rows.AddRange(question);
            _screen.DrawLive(rows, rows.Count - 1, 0);
            return;
        }

        if (_models.IsOpen || _scopes.IsOpen)
        {
            var picker = _models.IsOpen ? _models.Render(inner, height - rows.Count) : _scopes.Render(inner, height - rows.Count);
            int above = rows.Count;
            rows.AddRange(picker.Rows);
            _screen.DrawLive(rows, above + picker.CursorRow, picker.CursorColumn);
            return;
        }

        string rule = Term.Paint(Term.Dim, new string('─', inner));
        rows.Add(rule);
        var (lines, cursorRow, cursorColumn) = _box.Layout(inner - 4);
        int most = Math.Max(1, height - 6);
        int first = Math.Clamp(cursorRow - most + 1, 0, Math.Max(0, lines.Count - most));
        int cursorAt = rows.Count + cursorRow - first;
        for (int i = first; i < Math.Min(lines.Count, first + most); i++) rows.Add((i == 0 ? $" {Term.Accent}❯{Term.Reset} " : "   ") + lines[i]);
        if (_box.Text.Length == 0) rows[^1] += Term.Paint(Term.Dim, Placeholder());
        rows.Add(rule);

        if (MatchingCommands() is { Count: > 0 } commands)
        {
            foreach (var (name, what) in commands.Take(Math.Max(1, height - rows.Count - 1))) rows.Add(Term.Fit($"   {Term.Accent}{name,-11}{Term.Reset}{Term.Paint(Term.Dim, what)}", inner));
        }
        else
        {
            // The scope before the session: a narrow window cuts the end, and a narrowed run must be seen.
            string scope = ScopePicker.StatusOf(_main.AgentConfig) is { } narrowed ? $" │ {narrowed}" : string.Empty;
            string place = $"{(_main.PeripheralSync.IsConnected ? _main.History.WorkspaceName : "no editor connected")}{scope} │ {_main.History.SelectedSession?.Title}";
            rows.Add(ChangeView.StatusLine(Mode.ToString().ToUpperInvariant(), place, Term.CleanLine(_main.AgentConfig.SelectedProfileName ?? "no model"), inner));
            int open = OpenChanges();
            var hints = new List<string>();
            if (_box.Text.Length == 0 && open > 0) hints.Add(ChangeView.Hint("enter", open == 1 ? "review 1 change" : $"review {open} changes"));
            if (_box.Text.Length == 0 && !_main.IsWorking && !_isRetrying && FailedChanges() is > 0 and var failed) hints.Add(ChangeView.Hint("/retry", $"{failed} failed"));
            hints.Add(ChangeView.Hint("tab", "task/bug/ask"));
            hints.Add(ChangeView.Hint("\\ enter", "new line"));
            hints.Add(ChangeView.Hint("/", "commands"));
            rows.Add(Term.Fit(" " + string.Join("   ", hints), inner));
        }
        _screen.DrawLive(rows, cursorAt, 3 + cursorColumn);
    }

    /// <summary>The rows above the prompt: the run that is going, and the message.</summary>
    public static List<string> StatusRows(string? working, string message, bool isError, int width)
    {
        var rows = new List<string>();
        if (working != null) rows.Add(Term.Fit(working, width));
        if (message.Length > 0) rows.Add(Term.Fit(Term.Paint(isError ? Term.Red : Term.Dim, " " + Term.CleanLine(message)), width));
        return rows;
    }

    private static List<string> QuestionRows(Question question, int width)
    {
        var rows = new List<string> { Term.Paint(Term.Dim, new string('─', width - 1)) };
        rows.AddRange(Term.WrapWords(Term.CleanLine(question.Title), width - 2).Select(row => " " + Term.Paint(Term.Bold, row)));
        rows.AddRange(Term.WrapWords(Term.Clean(question.Message).Trim(), width - 2).Select(row => " " + row));
        for (int i = 0; i < question.Choices.Count; i++)
        {
            string choice = $"{i + 1}. {Term.CleanLine(question.Choices[i])}";
            rows.Add(Term.Fit(i == question.Selected ? Term.Paint(Term.Accent, $" ❯ {choice}") : $"   {choice}", width - 1));
        }
        return rows;
    }

    private (string Text, bool IsError) Status()
    {
        if (_flash != null && DateTime.UtcNow < _flashUntil) return (_flash, false);
        string status = _main.Status ?? string.Empty;
        if (status != _lastStatus) (_lastStatus, _statusSince) = (status, DateTime.UtcNow);
        // The model and the connection have their place in the bar.
        return status.StartsWith("Ready", StringComparison.Ordinal) || status.StartsWith("Connected |", StringComparison.Ordinal)
            ? (string.Empty, false)
            : (IsReviewing ? _changes.MessageOf(status) : status, _main.IsStatusError);
    }

    private string Placeholder() => Mode switch
    {
        PromptType.Ask => "What do you want to know?",
        PromptType.Bug => "What goes wrong?",
        _ => "What should change?",
    };

    // ---------------------------------------------------------------- the transcript

    private void OnTaskStarting(TaskStartInfo info)
    {
        _finished = null;
        _isBuilding = info.PromptType is PromptType.Task or PromptType.Bug;
        _printedNotes = _printedChanges = string.Empty;
        _isAnswering = info.PromptType == PromptType.Ask;
        _printedAnswer = string.Empty;
        _answerReader = new MarkdownReader();
        PrintPrompt(info.PromptType, info.UserPrompt);
        _box.Remember(info.UserPrompt);
        if (_box.Text.Trim() == info.UserPrompt.Trim()) _box.Set(string.Empty);
    }

    private void PrintPrompt(PromptType type, string prompt)
    {
        string label = type == PromptType.Task ? string.Empty : Term.Paint(Term.Accent, type.ToString().ToLowerInvariant() + " ") + Term.Bold;
        var rows = Term.WrapWords(label + Term.Clean(prompt).Trim(), _screen.Width - 5).Select((row, i) => (i == 0 ? $" {Term.Accent}❯{Term.Reset} " : "   ") + Term.Bold + row + Term.Reset);
        _screen.Print(string.Join("\n", rows) + "\n");
    }

    /// <summary>The time and the phases of what is going: a run, or code generated again for one change.</summary>
    private void FollowRun()
    {
        bool isWorking = _main.IsWorking;
        if (isWorking && !_wasWorking)
        {
            _runStarted = DateTime.UtcNow;
            _phases.Reset();
        }
        _wasWorking = isWorking;
        if (isWorking && _main.ActivePhaseLabel is { Length: > 0 } phase) _phases.Enter(phase);
    }

    /// <summary>
    /// The design as soon as there is one, to read while the code is written: its text (the model writes that first),
    /// then the changes. Printed once; a printed row cannot be changed, so how far the code is stands in the running row.
    /// </summary>
    private void PrintDesign()
    {
        // Until the design phase, staging can still hold the run before this one.
        if (!_main.IsGenerating || _printedChanges.Length > 0 || !_phases.HasReached(PromptPhaseLabels.Design)) return;
        if (_main.Staging.CurrentChangeSet != null && _main.Staging.OrderedMutationQueue.Count > 0)
        {
            PrintChanges(Term.Paint(Term.Dim, $"designed in {(DateTime.UtcNow - _runStarted).TotalSeconds:0}s"));
            _printedChanges = ChangeIds();
        }
        else if (_printedNotes.Length == 0
            && (_main.Staging.StagingGraph as StagingGraph)?.Vertices.OfType<ChangeSetRootVertex>().FirstOrDefault(root => root.IsDraft) is { } draft
            && !string.IsNullOrWhiteSpace(draft.ArchitecturalNotes))
        {
            _printedNotes = draft.ArchitecturalNotes;
            _screen.Print(string.Join("\n", NotesRows(_printedNotes).Select((row, i) => (i == 0 ? $" {Term.Paint(Term.Accent, "●")} " : "   ") + row)) + "\n");
        }
    }

    private string ChangeIds() => string.Join("\n", _main.Staging.OrderedMutationQueue.Select(change => change.ScopedId));

    private IEnumerable<string> NotesRows(string notes) =>
        MarkdownReader.ReadAll(Term.Clean(TextClamp.Clamp(notes).Shown).Trim()).SelectMany(block => MarkdownRows.Of(block, _screen.Width - 5));

    private void PrintProgress()
    {
        if (_isAnswering) PrintAnswer(_main.AgentResponse, isWhole: false);
        if (_isBuilding) PrintDesign();
        if (_finished is { } info && !_main.IsWorking)
        {
            _finished = null;
            if (_isAnswering)
            {
                PrintAnswer(_main.AgentResponse, isWhole: true);
                _isAnswering = false;
            }
            PrintOutcome(info);
            _isBuilding = false;
            _printedNotes = _printedChanges = string.Empty;
        }
        if (_main.FocusModal.IsAllDone)
        {
            _screen.Print($" {Term.Paint(Term.Green, Term.CleanLine(_main.FocusModal.AllDoneText))} {Term.Paint(Term.Dim, Term.CleanLine(_main.FocusModal.AllDoneSummary))}\n");
            _main.FocusModal.ExitFocusModeCommand.Execute(null);
        }
    }

    // The answer as it streams: whole lines only, since a printed line cannot be changed.
    private void PrintAnswer(string? answer, bool isWhole)
    {
        answer = (answer ?? string.Empty).Replace("\r", string.Empty);
        if (!_main.IsGenerating && !isWhole) return;
        if (!answer.StartsWith(_printedAnswer, StringComparison.Ordinal))
        {
            // Not the same text any more (a notice shown while waiting): the finished answer is printed whole.
            if (!isWhole) return;
            _printedAnswer = string.Empty;
            _answerReader = new MarkdownReader();
        }
        int end = isWhole ? answer.Length : answer.LastIndexOf('\n') + 1;
        if (end <= _printedAnswer.Length && !isWhole) return;
        PrintMarkdown(answer[_printedAnswer.Length..end], isWhole);
        _printedAnswer = answer[..end];
    }

    private void PrintMarkdown(string text, bool isEnd)
    {
        var rows = _answerReader.Read(Term.Clean(text), isEnd).SelectMany(block => MarkdownRows.Of(block, _screen.Width - 6)).ToList();
        if (rows.Count > 0) _screen.Print(string.Join("\n", rows.Select(row => "   " + row)));
    }

    private void PrintOutcome(TaskCompletionInfo info)
    {
        if (_flashEndsWithRun) _flash = null;
        string took = Term.Paint(Term.Dim, $"{info.Duration.TotalSeconds:0}s");
        switch (info.Status)
        {
            case TaskRunStatus.Failed:
                _screen.Print($" {Term.Paint(Term.Red, "● Failed")} {took}\n   {Term.Clean(info.ErrorMessage ?? "See the log for details.").Trim().Replace("\n", "\n   ")}\n");
                break;
            case TaskRunStatus.Cancelled or TaskRunStatus.Interrupted:
                string dropped = _printedChanges.Length > 0 ? Term.Paint(Term.Dim, " · the changes above are dropped") : string.Empty;
                _screen.Print($" {Term.Paint(Term.Yellow, "● Stopped")} {took}{dropped}\n");
                break;
            default:
                if (info.HasLoadedChangeSet && _printedChanges.Length > 0 && _printedChanges == ChangeIds())
                {
                    _screen.Print(string.Join("\n", CodeRows(_main.Staging.OrderedMutationQueue, took, _screen.Width - 1)) + "\n");
                }
                else if (info.HasLoadedChangeSet) PrintChanges(took);
                else _screen.Print($"\n {Term.Paint(Term.Green, "●")} Answered {took}\n");
                break;
        }
    }

    /// <summary>"3 changes in 2 files"; Manual changes alone touch no file, so none is counted.</summary>
    public static string ChangeCount(IReadOnlyCollection<IMutationVertexProjection> queue)
    {
        if (queue.Count == 0) return "No changes";
        int files = queue.Where(m => !m.Action.IsManual()).Select(m => m.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        string count = $"{queue.Count} {(queue.Count == 1 ? "change" : "changes")}";
        return files == 0 ? count : $"{count} in {files} {(files == 1 ? "file" : "files")}";
    }

    private void PrintChanges(string took)
    {
        var queue = _main.Staging.OrderedMutationQueue;
        string count = ChangeCount(queue);
        var rows = new List<string> { $" {Term.Paint(Term.Green, "●")} {Term.Bold}{count}{Term.Reset} {took}" };
        if (_main.Staging.CurrentChangeSet is { } set)
        {
            if (!string.IsNullOrWhiteSpace(set.ArchitecturalNotes) && set.ArchitecturalNotes != _printedNotes)
            {
                rows.AddRange(NotesRows(set.ArchitecturalNotes).Select(row => "   " + row));
            }
            foreach (var challenge in set.Challenges)
            {
                rows.AddRange(Term.WrapWords(Term.CleanLine(challenge.Description), _screen.Width - 7)
                    .Select((row, i) => $"   {Term.Paint(Term.Yellow, (i == 0 ? "▲ " : "  ") + row)}"));
            }
        }
        int number = 1;
        foreach (var change in queue) rows.AddRange(ChangeRows(change, number++, _screen.Width - 1));
        _screen.Print(string.Join("\n", rows) + "\n");
    }

    /// <summary>The end of a run whose changes are listed already: that their code is there, and which ones have none.</summary>
    public static List<string> CodeRows(IReadOnlyList<IMutationVertexProjection> changes, string took, int width)
    {
        int ready = changes.Count(change => change.IsLoaded);
        if (ready == changes.Count) return [$" {Term.Paint(Term.Green, "●")} {Term.Bold}The code is ready{Term.Reset} {took}"];

        var rows = new List<string> { $" {Term.Paint(Term.Yellow, "●")} {Term.Bold}{ready} of {changes.Count} changes have their code{Term.Reset} {took}, not these:" };
        for (int i = 0; i < changes.Count; i++)
        {
            if (!changes[i].IsLoaded) rows.AddRange(ChangeRows(changes[i], i + 1, width));
        }
        return rows;
    }

    /// <summary>
    /// A change in the list: what it is for and its file, then what it does to which symbol. The symbol alone misleads:
    /// inserted code is placed by the member it goes before, so new members would be listed under their neighbour's name.
    /// </summary>
    public static List<string> ChangeRows(IMutationVertexProjection change, int number, int width)
    {
        const string indent = "        ";
        string symbol = Term.CleanLine(change.TargetSymbol).Trim();
        // A change of a whole file names the file, which the first row already shows.
        if (symbol == change.FilePath || symbol == Path.GetFileName(change.FilePath)) symbol = string.Empty;
        string badge = MutationBadgeFormatter.FormatScopeBadge(change.Action);
        string target = $"{badge}  {symbol}".TrimEnd();
        string description = Term.CleanLine(change.Description).Trim();

        int room = Math.Max(10, width - indent.Length);
        var rows = Term.WrapWords(description.Length > 0 ? description : target, room).ToList();
        string file = Term.Fit(Term.CleanLine(change.FilePath), room);
        if (rows.Count > 2)
        {
            // Two rows at most, the second leaving room for the file: the list is for scanning, the change's own view has all of it.
            int left = room - 2 - Term.Width(file);
            rows = [rows[0], Term.Fit(string.Join(" ", rows.Skip(1)), left >= room / 2 ? left : room)];
        }
        if (file.Length > 0) // a Manual change need not concern a file
        {
            if (Term.Width(rows[^1]) + 2 + Term.Width(file) <= room) rows[^1] += "  " + Term.Paint(Term.Dim, file);
            else rows.Add(Term.Paint(Term.Dim, file));
        }
        if (description.Length > 0) rows.Add(Term.Paint(Term.Dim, Term.Fit($"{badge}  {FitSymbol(symbol, room - Term.Width(badge) - 2)}".TrimEnd(), room)));

        return rows.Select((row, i) => (i == 0 ? $"  {Term.Paint(Term.Dim, $"{number,3}")} {MarkOf(change)} " : indent) + row).ToList();
    }

    /// <summary>
    /// A symbol cut to <paramref name="width"/> from the front: the namespace, the types and a signature's return type go
    /// before the member's own name, which is what tells two changes apart.
    /// </summary>
    public static string FitSymbol(string symbol, int width)
    {
        if (Term.Width(symbol) <= width || symbol.Contains('/')) return Term.Fit(symbol, width);
        int end = symbol.IndexOf('(');
        if (end <= 0) end = symbol.Length;

        // Where the name can start, the member's own name last. Dots and spaces inside <…> belong to a type argument.
        var starts = new List<int>();
        for (int i = end - 1, depth = 0; i >= 0; i--)
        {
            if (symbol[i] == '>') depth++;
            else if (symbol[i] == '<') depth--;
            else if (depth == 0 && symbol[i] is '.' or ' ' && i + 1 < end) starts.Insert(0, i + 1);
        }
        if (starts.Count == 0) return Term.Fit(symbol, width);
        int start = starts.FirstOrDefault(at => Term.Width(symbol[at..]) + 1 <= width, starts[^1]);
        return Term.Fit("…" + symbol[start..], width);
    }

    private static string MarkOf(IMutationVertexProjection change) =>
        change.IsRejected || change.State == MutationState.Skipped ? Term.Paint(Term.Dim, "✕")
        : change.State == MutationState.Applied ? Term.Paint(Term.Green, "✓")
        : change.State is MutationState.Error or MutationState.Conflict ? Term.Paint(Term.Red, "!")
        : Term.Paint(Term.Accent, "○");

    // ---------------------------------------------------------------- keys

    public void OnKey(TermKey key)
    {
        if (_quit.Task.IsCompleted) return;
        if (Asked is { } question) AnswerQuestion(question, key);
        else if (_isTimelineOpen) OnTimelineKey(key);
        else if (IsReviewing)
        {
            if (_changes.OnKey(key) is { } refusal) Flash(refusal);
        }
        else if (_models.IsOpen)
        {
            if (_models.OnKey(key) is { } pick) _ = UseModelAsync(pick);
        }
        else if (_scopes.IsOpen)
        {
            _scopes.OnKey(key);
            if (!_scopes.IsOpen) SayScope();
        }
        else OnPromptKey(key);
        // A paste is drawn once, at its end.
        if (!key.IsPasted) Draw();
    }

    private void OnPromptKey(TermKey key)
    {
        bool isEmpty = _box.Text.Length == 0;
        switch (key.Key)
        {
            case ConsoleKey.C when key.Ctrl:
                if (_main.CanCancelGeneration) Stop();
                else if (!isEmpty) _box.Set(string.Empty);
                else if (DateTime.UtcNow - _quitAskedAt < FlashTime) Quit();
                else
                {
                    _quitAskedAt = DateTime.UtcNow;
                    Flash("Press Ctrl+C again to close Contrepoint.");
                }
                return;
            case ConsoleKey.D when key.Ctrl && isEmpty:
                _ = QuitWhenConfirmedAsync();
                return;
            case ConsoleKey.Escape:
                if (_main.CanCancelGeneration) Stop();
                else _box.Set(string.Empty);
                return;
            case ConsoleKey.Tab:
                if (MatchingCommands() is { Count: > 0 } commands) _box.Set(commands[0].Name + " ");
                else Mode = Mode switch { PromptType.Task => PromptType.Bug, PromptType.Bug => PromptType.Ask, _ => PromptType.Task };
                return;
            case ConsoleKey.J when key.Ctrl:
                _box.Insert("\n");
                return;
            case ConsoleKey.Enter:
                if (key.IsPasted || key.Alt) _box.Insert("\n");
                else if (!_box.BreakLineAtBackslash()) Submit(_box.Text.Trim());
                return;
        }
        _box.OnKey(key);
    }

    private void Submit(string text)
    {
        if (text.Length == 0)
        {
            if (OpenChanges() > 0 || (_main.IsWorking && _printedChanges.Length > 0)) Review();
            return;
        }
        if (text[0] == '/' && !text.Contains('\n'))
        {
            int space = text.IndexOf(' ');
            string name = space < 0 ? text : text[..space], rest = space < 0 ? string.Empty : text[space..].Trim();
            var command = Commands.FirstOrDefault(c => c.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase));
            if (command.Name == null || name.Length < 2)
            {
                Flash($"There is no {name}: type / to see the commands.");
                return;
            }
            _box.Set(string.Empty);
            RunCommand(command.Name, rest);
            return;
        }
        Send(text);
    }

    private void RunCommand(string name, string rest)
    {
        switch (name)
        {
            case "/changes": Review(); return;
            case "/retry": _ = RetryFailedAsync(); return;
            case "/timeline":
                _timeline.Open();
                _isTimelineOpen = true;
                return;
            case "/new": _ = NewSessionAsync(); return;
            case "/model": OpenModels(); return;
            case "/scope":
                _scopeBefore = _main.AgentConfig.ScopeChipText;
                _scopes.Open();
                return;
            case "/quit": _ = QuitWhenConfirmedAsync(); return;
        }
        Mode = name switch { "/ask" => PromptType.Ask, "/bug" => PromptType.Bug, _ => PromptType.Task };
        if (rest.Length == 0) return;
        _box.Set(rest);
        Send(rest);
    }

    private void Send(string prompt)
    {
        if (_main.IsWorking)
        {
            Flash("A run is going: wait for it, or stop it with Esc.", endsWithRun: true);
            return;
        }
        if (_main.AgentConfig.AvailableProfiles.Count == 0)
        {
            Flash("Add a model first; your prompt is kept.");
            OpenModels();
            return;
        }
        _main.PromptExecution.UserPrompt = prompt;
        if (_main.SendPromptCommand.CanExecute(null)) _main.SendPromptCommand.Execute(null);
        else Flash("The prompt cannot be sent now.");
    }

    private void Review()
    {
        if (_main.FocusModal.FocusFirstMutationCommand.CanExecute(null)) _main.FocusModal.FocusFirstMutationCommand.Execute(null);
        else if (_main.IsWorking && _printedChanges.Length > 0) Flash("The code of these changes is still being written.", endsWithRun: true);
        else Flash(FailedChanges() > 0 ? "No change has its code: /retry writes it again." : "There are no changes to review.");
    }

    /// <summary>A failed change has no code to review, so it is retried from the prompt, as the graph's "Retry Failed" does.</summary>
    private async Task RetryFailedAsync()
    {
        int failed = FailedChanges();
        if (failed == 0 || _main.IsWorking || _isRetrying)
        {
            Flash(failed == 0 ? "No change has failed." : "A run is going.");
            return;
        }

        var started = DateTime.UtcNow;
        _isRetrying = true;
        _screen.Print($" {Term.Paint(Term.Accent, "↻")} Writing the code again for {failed} {(failed == 1 ? "change" : "changes")}\n");
        try
        {
            await _main.Staging.RetryFailedMutationsAsync();
        }
        finally
        {
            _isRetrying = false;
        }
        string took = Term.Paint(Term.Dim, $"{(DateTime.UtcNow - started).TotalSeconds:0}s");
        _screen.Print(string.Join("\n", CodeRows(_main.Staging.OrderedMutationQueue, took, _screen.Width - 1)) + "\n");
    }

    private void Stop()
    {
        if (_main.CancelGenerationCommand.CanExecute(null)) _main.CancelGenerationCommand.Execute(null);
    }

    private void OpenModels() => _models.Open(_main.AgentConfig.AvailableProfiles, _main.AgentConfig.SelectedProfileName);

    private void SayScope()
    {
        string scope = _main.AgentConfig.ScopeChipText;
        if (scope == _scopeBefore) return;
        string said = $"{Term.Paint(Term.Accent, "✻")} {Term.CleanLine(scope)}{(_main.IsWorking ? ", from the next run on" : string.Empty)}";
        _screen.Print(string.Join("\n", Term.WrapWords(said, _screen.Width - 3).Select(row => " " + row)) + "\n");
    }

    /// <summary>Uses a profile, or adds one as Settings' quick add does and uses it. A run that is going keeps its own model.</summary>
    private async Task UseModelAsync(ModelPick pick)
    {
        try
        {
            string? name = pick.Profile, keyError = null;
            if (pick.Add != null)
            {
                if (!await _quickAdd.AddAsync(pick.Add)) return;
                (name, keyError) = (_quickAdd.AddedProfileName, _quickAdd.KeyError);
            }
            _main.AgentConfig.SelectedProfileName = name;
            _flash = null; // "Add a model first" is answered
            string said = keyError != null
                ? $"{Term.Paint(Term.Yellow, "▲")} {name} is added, but its API key could not be saved: {Term.CleanLine(keyError)}"
                : $"{Term.Paint(Term.Accent, "✻")} {(pick.Add != null ? "Added " : "Using ")}{Term.CleanLine(name)}{(_main.IsWorking ? ", from the next run on" : string.Empty)}";
            _screen.Print(string.Join("\n", Term.WrapWords(said, _screen.Width - 3).Select(row => " " + row)) + "\n");
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[Terminal] The model could not be changed.");
            Flash($"The model could not be changed: {ex.Message}");
        }
    }

    private void OnTimelineKey(TermKey key)
    {
        switch (_timeline.OnKey(key))
        {
            case TimelineChoice.Back: _isTimelineOpen = false; break;
            case TimelineChoice.NewSession: _ = NewSessionAsync(); break;
            case TimelineChoice.Open when _timeline.Selected is { } tab: _ = OpenRunAsync(tab); break;
        }
    }

    private async Task NewSessionAsync()
    {
        if (!await ExecuteAsync(_main.History.CreateNewSessionCommand, null, "A new session cannot be started now.")) return;
        _isTimelineOpen = false;
        _screen.Print($" {Term.Paint(Term.Accent, "✻ New session")}\n");
    }

    private async Task OpenRunAsync(TaskTabViewModel tab)
    {
        if (!_main.History.CanOpenTaskFromHistory)
        {
            Flash("Another run cannot be opened now.");
            return;
        }
        if (!await ExecuteAsync(_main.History.SelectTaskTabCommand, tab, "This run cannot be opened now.")) return;
        _isTimelineOpen = false;
        PrintPrompt(tab.PromptType, _main.PromptExecution.UserPrompt is { Length: > 0 } prompt ? prompt : tab.Title);
        if (tab.IsTask) PrintChanges(string.Empty);
        else
        {
            _answerReader = new MarkdownReader();
            PrintMarkdown((_main.AgentResponse ?? string.Empty).Trim(), isEnd: true);
            _screen.Print(string.Empty);
        }
    }

    private async Task<bool> ExecuteAsync(ICommand command, object? parameter, string refusal)
    {
        try
        {
            if (!command.CanExecute(parameter))
            {
                Flash(refusal);
                return false;
            }
            if (command is AsyncRelayCommand plain) await plain.ExecuteAsync();
            else if (command is AsyncRelayCommand<TaskTabViewModel> ofTab) await ofTab.ExecuteAsync((TaskTabViewModel?)parameter);
            else command.Execute(parameter);
            return true;
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[Terminal] A command failed.");
            Flash($"{refusal} {ex.Message}");
            return false;
        }
    }

    // ---------------------------------------------------------------- questions

    /// <summary>The question to answer now. One that comes while an API key is typed waits, so the key does not answer it.</summary>
    private Question? Asked => (!_models.IsTypingKey || _isTimelineOpen || IsReviewing) && _questions.TryPeek(out var question) ? question : null;

    private Task<int> AskAsync(string title, string message, IReadOnlyList<string> choices)
    {
        var question = new Question(title, message, choices, new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously));
        _dispatcher.Invoke(() => _questions.Enqueue(question));
        return question.Answer.Task;
    }

    private void AnswerQuestion(Question question, TermKey key)
    {
        if (key.IsPasted) return;
        int answer = -1;
        int last = question.Choices.Count - 1;
        if (key.Key == ConsoleKey.UpArrow) question.Selected = Math.Max(0, question.Selected - 1);
        else if (key.Key == ConsoleKey.DownArrow) question.Selected = Math.Min(last, question.Selected + 1);
        else if (key.Key == ConsoleKey.Enter) answer = question.Selected;
        else if (key.Key == ConsoleKey.Escape || (key.Key == ConsoleKey.C && key.Ctrl)) answer = last;
        else if (key.Char is >= '1' and <= '9' && key.Char - '1' <= last) answer = key.Char - '1';
        else if (char.IsLetter(key.Char)) answer = question.Choices.Select((text, i) => (text, i)).Where(c => c.text is "Yes" or "No" && char.ToLowerInvariant(c.text[0]) == char.ToLowerInvariant(key.Char)).Select(c => c.i).DefaultIfEmpty(-1).First();
        if (answer < 0) return;
        _questions.Dequeue();
        question.Answer.TrySetResult(answer);
    }

    private async Task QuitWhenConfirmedAsync()
    {
        if (_main.IsWorking && await AskAsync("Close Contrepoint?", "A run is going; closing stops it.", new[] { "Close", "Stay" }) != 0) return;
        Quit();
    }

    // ---------------------------------------------------------------- shared state

    private bool IsReviewing => _main.FocusModal is { IsFocusModeActive: true, IsAllDone: false, InspectionFocusMutation: not null };

    private PromptType Mode
    {
        get => _main.AgentConfig.SelectedPromptType is PromptType.Plan ? PromptType.Task : _main.AgentConfig.SelectedPromptType;
        set => _main.AgentConfig.SelectedPromptType = value;
    }

    private int OpenChanges() => _main.IsWorking ? 0 : _main.Staging.OrderedMutationQueue.Count(IsReviewable);

    private int FailedChanges() => _main.Staging.OrderedMutationQueue.Count(IsRetryable);

    /// <summary>Only a change with its code opens in the review.</summary>
    public static bool IsReviewable(IMutationVertexProjection m) =>
        m.IsLoaded && !m.IsRejected && m.State is not (MutationState.Applied or MutationState.Skipped);

    public static bool IsRetryable(IMutationVertexProjection m) => !m.IsLoaded && !m.IsRejected && m.State == MutationState.Error;

    private List<(string Name, string What)> MatchingCommands() =>
        _box.Text.StartsWith('/') && !_box.Text.Contains(' ') && !_box.Text.Contains('\n')
            ? Commands.Where(c => c.Name.StartsWith(_box.Text, StringComparison.OrdinalIgnoreCase)).ToList()
            : new List<(string, string)>();

    private void Flash(string text) => Flash(text, endsWithRun: false);

    private void Flash(string text, bool endsWithRun)
    {
        _flash = text;
        _flashEndsWithRun = endsWithRun;
        _flashUntil = DateTime.UtcNow + FlashTime;
    }
}
