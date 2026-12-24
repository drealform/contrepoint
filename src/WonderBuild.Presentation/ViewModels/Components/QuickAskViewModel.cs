using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Telemetry;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Segments;
using WonderBuild.Presentation.Services;
using WonderBuild.Core.Prompts;
using WonderBuild.Presentation.Common.Abstractions;

namespace WonderBuild.Presentation.ViewModels.Components;

/// <summary>A context the user may send with the question: whether it can be sent, whether it is ticked, its size.</summary>
[GenViewModel]
public sealed partial class QuickAskSourceChoice : ViewModelBase
{
    public QuickAskSourceChoice(QuickAskSourceState state)
    {
        Source = state.Source;
        Title = state.Title;
        IsAvailable = state.IsAvailable;
        UnavailableReason = state.UnavailableReason;
        Description = state.Description;
        // Finding files costs a model call, and continuing the chat replaces every other source: both are opt-in.
        _isChosen = state.IsAvailable && state.IsTickedByDefault
            && state.Source is not (QuickAskSource.FoundFiles or QuickAskSource.ContinueChat);
    }

    public const string ExcludedNote = "Not sent: the task's chat already holds its context.";

    public QuickAskSource Source { get; }
    public string Title { get; }
    public bool IsAvailable { get; }
    public string? UnavailableReason { get; }
    public string Description { get; }

    /// <summary>The hint: what the source holds, and why it cannot be sent when it cannot.</summary>
    public string Hint => UnavailableReason != null ? $"{Description}\n\nNot available: {UnavailableReason}"
        : IsExcluded ? $"{Description}\n\n{ExcludedNote}"
        : Description;

    [GenProp]
    private bool _isChosen;

    /// <summary>Continuing the task's chat is ticked: this source is not sent (and cannot be ticked) until it is unticked.</summary>
    [GenProp]
    [AlsoNotify(nameof(CanTick))]
    [AlsoNotify(nameof(Hint))]
    private bool _isExcluded;

    /// <summary>Whether the user can tick or untick it now.</summary>
    public bool CanTick => IsAvailable && !IsExcluded;

    [GenProp]
    [AlsoNotify(nameof(SizeText))]
    private int _tokens;

    [GenProp]
    private bool _isLoading;

    /// <summary>Said instead of or before the size: the found files' size is unknown until they are found.</summary>
    [GenProp]
    [AlsoNotify(nameof(SizeText))]
    private string? _sizeNote;

    /// <summary>The size as shown next to the title.</summary>
    public string SizeText => SizeNote == null ? Tokens.ToString("N0") : Tokens > 0 ? $"{SizeNote}, {Tokens:N0}" : SizeNote;
}

/// <summary>One question of the thread and its answer, which grows as it streams in.</summary>
[GenViewModel]
public sealed partial class QuickAskTurn : ViewModelBase
{
    public QuickAskTurn(string question) => Question = question;

    public string Question { get; }

    [GenProp]
    private string _answer = string.Empty;

    [GenProp]
    [AlsoNotify(nameof(IsAnswering))]
    private bool _isStreaming = true;

    /// <summary>The files this question needs are being found, before the answer is asked for.</summary>
    [GenProp]
    [AlsoNotify(nameof(IsAnswering))]
    private bool _isFindingFiles;

    /// <summary>The files found for this question (e.g. "Read 2 files: a.cs, b.cs"); null when none were looked for.</summary>
    [GenProp]
    private string? _filesLine;

    public bool IsAnswering => IsStreaming && !IsFindingFiles;

    /// <summary>Stop ended the answer where it was.</summary>
    [GenProp]
    private bool _wasStopped;

    /// <summary>The model stopped at its output limit: the answer is cut off.</summary>
    [GenProp]
    private bool _wasCutOff;

    [GenProp]
    private string? _error;

    /// <summary>The finished answer as prose and code blocks, rendered like an Ask answer; empty while it streams.</summary>
    [GenProp]
    [AlsoNotify(nameof(HasSegments))]
    private IReadOnlyList<IResponseSegment> _segments = Array.Empty<IResponseSegment>();

    public bool HasSegments => Segments.Count > 0;

    /// <summary>Sent with the next question: a whole answer, not a failed or stopped one.</summary>
    public bool IsComplete => !IsStreaming && !WasStopped && Error == null && Answer.Length > 0;
}

/// <summary>
/// The Quick Ask window (docs/quick-ask.md): a question on the side with the context the user picks, answered as
/// streamed free text in a thread. Nothing is kept: no history, no journal, no prompt cache ledger, no staging; the
/// thread lives as long as the window's subject.
/// </summary>
[GenViewModel]
public sealed partial class QuickAskViewModel : ViewModelBase, IDisposable
{
    private readonly QuickAskContextBuilder _context;
    private readonly IQuickAskTransport _transport;
    private readonly IUiDispatcher _dispatcher;
    private readonly IClipboardService _clipboard;
    private readonly ICodeHighlightingService _highlighter;
    private readonly Dictionary<QuickAskSource, QuickAskBlock> _blocks = new();

    // The files found for the thread's first question: sent again with every follow-up, forgotten with the thread.
    private QuickAskBlock? _foundBlock;
    private int _foundFileCount;
    private readonly IModelChoice _appModelChoice;
    private CancellationTokenSource? _asking;

    // The proxy chat this thread continues: the one its last answer returned, so follow-ups chain (AC-4). Thread-local:
    // never written to the change set; forgotten with the thread.
    private KeptChatHandle? _threadChat;

    // The task the window was opened for, and that task's chat for the subject as last seen while it was shown.
    private Guid? _openedForRun;
    private KeptChatHandle? _taskChat;

    // The other sources' ticks from before continuing the chat was ticked, restored when it is unticked.
    private readonly Dictionary<QuickAskSource, bool> _ticksBeforeChat = new();
    private bool _syncingExclusion;

    // A new window starts on the prompt bar's model and effort; a model chosen here then stays until the window closes.
    private bool _followsPromptBar = true;

    private readonly IPromptCatalog _prompts;
    private readonly ICueSoundPlayer? _cueSounds;
    private readonly IUserSettingsSource _settings;

    public QuickAskViewModel(
        QuickAskContextBuilder context,
        IQuickAskTransport transport,
        IModelChoice appModelChoice,
        IModelProfileCatalog profiles,
        IUiDispatcher dispatcher,
        IClipboardService clipboard,
        ICodeHighlightingService highlighter,
        IPromptCatalog prompts,
        IUserSettingsSource settings,
        ICueSoundPlayer? cueSounds = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _cueSounds = cueSounds;
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _prompts = prompts ?? throw new ArgumentNullException(nameof(prompts));
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        _highlighter = highlighter ?? throw new ArgumentNullException(nameof(highlighter));
        _appModelChoice = appModelChoice ?? throw new ArgumentNullException(nameof(appModelChoice));
        Model = new ModelChoiceViewModel(appModelChoice, profiles);
        Model.PropertyChanged += OnModelChanged;
    }

    /// <summary>Another profile is chosen here: whether it can continue the task's chat may change.</summary>
    private void OnModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ModelChoiceViewModel.SelectedProfileName)) SyncContinueChatRow();
    }

    /// <summary>The model and effort of this window; starts from the prompt bar's and never changes it.</summary>
    public ModelChoiceViewModel Model { get; }

    public ObservableCollection<QuickAskSourceChoice> Sources { get; } = new();
    public ObservableCollection<QuickAskTurn> Thread { get; } = new();

    public QuickAskSubject Subject { get; private set; } = QuickAskSubject.Nothing;

    /// <summary>What the window is about, for its title line.</summary>
    [GenProp(isPrivateSet: true)]
    private string _subjectText = "Quick Ask";

    /// <summary>The line under the title: what the change is for, or the change set's notes; null when there is none.</summary>
    [GenProp(isPrivateSet: true)]
    private string? _subjectDetail;

    [GenProp]
    private string _question = string.Empty;

    [GenProp(isPrivateSet: true)]
    private bool _isAsking;

    [GenProp(isPrivateSet: true)]
    private string? _errorMessage;

    /// <summary>
    /// The ticked context is being read. INVARIANT: no question is sent meanwhile: it would go with only the blocks read
    /// so far, and nothing would say that the rest was left out.
    /// </summary>
    [GenProp(isPrivateSet: true)]
    private bool _isLoadingContext;

    // INVARIANT: only the newest context read writes the blocks that are sent: an older one (of the previous subject, or
    // a refresh overtaken by another) that finishes later drops what it read, so it is never sent under this subject.
    // Loading is shown (and sending held back) while that newest read runs: an older one still running holds nothing back.
    private int _contextReads;

    public bool CanSend => !IsAsking && !IsLoadingContext && !string.IsNullOrWhiteSpace(Question);

    /// <summary>The size of the ticked context, sent with the thread's first question.</summary>
    public int ChosenTokens => Sources.Where(s => s.IsChosen).Sum(s => s.Tokens);

    /// <summary>The ticked total as shown; files still to be found are not counted, and it says so.</summary>
    public string ChosenTokensText =>
        IsContinuingChat ? "only the question is sent"
        : IsFindingFilesChosen && _foundBlock == null ? $"{ChosenTokens:N0} tokens, without the found files"
        : $"{ChosenTokens:N0} tokens";

    private bool IsFindingFilesChosen => Sources.Any(s => s.Source == QuickAskSource.FoundFiles && s.IsChosen);

    private bool IsContinuingChat => Sources.Any(s => s.Source == QuickAskSource.ContinueChat && s.IsChosen);

    /// <summary>Finding files is offered on a thread's first question (no whole answer yet), and while its files are held.</summary>
    private bool OffersFoundFiles => _foundBlock != null || !Thread.Any(t => t.IsComplete);

    partial void OnQuestionChanged(string value) => RefreshCommands();

    partial void OnIsAskingChanged(bool value) => RefreshCommands();

    partial void OnIsLoadingContextChanged(bool value) => RefreshCommands();

    private void RefreshCommands()
    {
        OnPropertyChanged(nameof(CanSend));
        RaiseCommandStates();
    }

    /// <summary>
    /// Shows the window's content for <paramref name="subject"/>: every source that can be sent, ticked, with its size.
    /// Another subject starts a new thread, and so does a change or change set of another task (ids recur across tasks);
    /// the same one keeps it.
    /// </summary>
    public async Task OpenAsync(QuickAskSubject subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        bool otherTask = _context.ShownRunId != _openedForRun;
        if (!Equals(subject, Subject) || (otherTask && (subject.IsChangeSet || subject.Change != null)))
        {
            Stop();
            Thread.Clear();
            ForgetFoundFiles();
            _threadChat = null;
            Subject = subject;
        }
        _openedForRun = _context.ShownRunId;
        _taskChat = _context.ChatFor(subject);

        if (_followsPromptBar || string.IsNullOrEmpty(Model.SelectedProfileName))
        {
            Model.TakeFrom(_appModelChoice);
            _followsPromptBar = false;
        }

        var text = _context.DescribeSubject(subject);
        SubjectText = text.Title;
        SubjectDetail = text.Detail;
        await RefreshContextAsync();
    }

    /// <summary>Reads every available source again (the files and the journal may have changed); ticks are kept.</summary>
    [GenCommand(Name = "RefreshContextCommand")]
    public async Task RefreshContextAsync()
    {
        int read = ++_contextReads;
        IsLoadingContext = true;
        try
        {
            await ReadContextAsync(read);
        }
        finally
        {
            if (read == _contextReads) IsLoadingContext = false;
        }
    }

    private async Task ReadContextAsync(int read)
    {
        var subject = Subject;
        var ticked = Sources.ToDictionary(s => s.Source, s => s.IsChosen);
        foreach (var source in Sources) source.PropertyChanged -= OnSourceChanged;
        Sources.Clear();
        _blocks.Clear();
        ErrorMessage = null;

        _syncingExclusion = true;
        try
        {
            foreach (var state in _context.Describe(subject, Model.Profile, ChatToContinue()))
            {
                if (state.Source == QuickAskSource.FoundFiles && !OffersFoundFiles) continue;
                var choice = NewChoice(state);
                if (choice.IsAvailable && ticked.TryGetValue(state.Source, out bool wasTicked)) choice.IsChosen = wasTicked;
                Sources.Add(choice);
            }
        }
        finally
        {
            _syncingExclusion = false;
        }

        // The chat row may no longer be ticked (it became unavailable): the others get their ticks back.
        if (IsContinuingChat) ExcludeOthers(saveTicks: false);
        else if (_ticksBeforeChat.Count > 0) ReleaseOthers();

        foreach (var choice in Sources.Where(s => s.IsAvailable && s.Source is not (QuickAskSource.FoundFiles or QuickAskSource.ContinueChat)).ToList())
        {
            choice.IsLoading = true;
            try
            {
                var built = await _context.BuildAsync(choice.Source, subject);
                if (read != _contextReads) return; // a newer read took over: its blocks are the ones sent
                if (built is { } block)
                {
                    _blocks[choice.Source] = block;
                    choice.Tokens = block.Tokens;
                }
            }
            catch (Exception ex)
            {
                if (read != _contextReads) return;
                ErrorMessage = $"{choice.Title} could not be read: {ex.Message}";
            }
            finally
            {
                choice.IsLoading = false;
            }
        }

        NotifyTotals();
    }

    /// <summary>A source's row; the found files' row shows what is held (a held block needs no editor).</summary>
    private QuickAskSourceChoice NewChoice(QuickAskSourceState state)
    {
        if (state.Source == QuickAskSource.FoundFiles && _foundBlock != null) state = state with { IsAvailable = true, UnavailableReason = null };
        var choice = new QuickAskSourceChoice(state);
        if (state.Source == QuickAskSource.FoundFiles) ShowFoundFiles(choice);
        if (state.Source == QuickAskSource.ContinueChat) choice.SizeNote = "in the chat";
        else if (IsContinuingChat)
        {
            choice.IsChosen = false;
            choice.IsExcluded = true;
        }

        choice.PropertyChanged += OnSourceChanged;
        return choice;
    }

    /// <summary>Updates the chat row when what it depends on changed (the profile, the thread's chat). UI thread.</summary>
    private void SyncContinueChatRow()
    {
        int index = IndexOfSource(QuickAskSource.ContinueChat);
        if (index < 0) return;
        var row = Sources[index];
        var state = _context.Describe(Subject, Model.Profile, ChatToContinue()).Single(s => s.Source == QuickAskSource.ContinueChat);
        if (row.IsAvailable == state.IsAvailable && string.Equals(row.UnavailableReason, state.UnavailableReason, StringComparison.Ordinal)) return;

        bool wasChosen = row.IsChosen;
        row.PropertyChanged -= OnSourceChanged;
        var replacement = new QuickAskSourceChoice(state) { SizeNote = "in the chat" };
        replacement.IsChosen = wasChosen && state.IsAvailable;
        replacement.PropertyChanged += OnSourceChanged;
        Sources[index] = replacement;
        if (wasChosen && !replacement.IsChosen) ReleaseOthers();
        NotifyTotals();
    }

    private int IndexOfSource(QuickAskSource source)
    {
        for (int i = 0; i < Sources.Count; i++)
        {
            if (Sources[i].Source == source) return i;
        }

        return -1;
    }

    /// <summary>Continuing the chat was ticked: the other sources are unticked and cannot be ticked (the chat holds them).</summary>
    private void ExcludeOthers(bool saveTicks)
    {
        _syncingExclusion = true;
        try
        {
            foreach (var other in Sources.Where(s => s.Source != QuickAskSource.ContinueChat))
            {
                if (saveTicks) _ticksBeforeChat[other.Source] = other.IsChosen;
                other.IsChosen = false;
                other.IsExcluded = true;
            }
        }
        finally
        {
            _syncingExclusion = false;
        }
    }

    /// <summary>Continuing the chat was unticked: the other sources come back with the ticks they had.</summary>
    private void ReleaseOthers()
    {
        _syncingExclusion = true;
        try
        {
            foreach (var other in Sources.Where(s => s.Source != QuickAskSource.ContinueChat))
            {
                other.IsExcluded = false;
                if (other.IsAvailable && _ticksBeforeChat.TryGetValue(other.Source, out bool ticked)) other.IsChosen = ticked;
            }

            _ticksBeforeChat.Clear();
        }
        finally
        {
            _syncingExclusion = false;
        }
    }

    private void ShowFoundFiles(QuickAskSourceChoice choice)
    {
        choice.SizeNote = _foundBlock == null ? "found when sent" : $"{_foundFileCount} file{(_foundFileCount == 1 ? "" : "s")} found";
        choice.Tokens = _foundBlock?.Tokens ?? 0;
    }

    /// <summary>Shows, updates or removes the found files' row as the thread and what is held change. UI thread.</summary>
    private void SyncFoundFilesRow()
    {
        var row = Sources.FirstOrDefault(s => s.Source == QuickAskSource.FoundFiles);
        var state = OffersFoundFiles ? _context.Describe(Subject).FirstOrDefault(s => s.Source == QuickAskSource.FoundFiles) : null;
        if (row != null && state == null)
        {
            row.PropertyChanged -= OnSourceChanged;
            Sources.Remove(row);
        }
        else if (row == null && state != null)
        {
            // Before the chat row, which stays last.
            int chatRow = IndexOfSource(QuickAskSource.ContinueChat);
            Sources.Insert(chatRow >= 0 ? chatRow : Sources.Count, NewChoice(state));
        }
        else if (row != null)
        {
            ShowFoundFiles(row);
        }

        NotifyTotals();
    }

    private void ForgetFoundFiles()
    {
        _foundBlock = null;
        _foundFileCount = 0;
    }

    private void NotifyTotals()
    {
        OnPropertyChanged(nameof(ChosenTokens));
        OnPropertyChanged(nameof(ChosenTokensText));
    }

    private void OnSourceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!_syncingExclusion && e.PropertyName == nameof(QuickAskSourceChoice.IsChosen)
            && sender is QuickAskSourceChoice { Source: QuickAskSource.ContinueChat } chat)
        {
            if (chat.IsChosen) ExcludeOthers(saveTicks: true);
            else ReleaseOthers();
        }

        if (e.PropertyName is nameof(QuickAskSourceChoice.IsChosen) or nameof(QuickAskSourceChoice.Tokens)) NotifyTotals();
    }

    /// <summary>The ticked blocks, in the window's order; the found files when they are held.</summary>
    private List<QuickAskBlock> ChosenBlocks()
    {
        var blocks = new List<QuickAskBlock>();
        foreach (var source in Sources.Where(s => s.IsChosen))
        {
            if (source.Source == QuickAskSource.FoundFiles)
            {
                if (_foundBlock != null) blocks.Add(_foundBlock);
            }
            else if (_blocks.TryGetValue(source.Source, out var block))
            {
                blocks.Add(block);
            }
        }

        return blocks;
    }

    private static string FilesLineOf(IReadOnlyList<string> files)
    {
        if (files.Count == 0) return "Found no files for this question.";
        const int shown = 5;
        var names = files.Take(shown).Select(f => System.IO.Path.GetFileName(f.Replace('\\', '/'))).ToList();
        string more = files.Count > shown ? $" and {files.Count - shown} more" : string.Empty;
        return $"Read {files.Count} file{(files.Count == 1 ? "" : "s")}: {string.Join(", ", names)}{more}";
    }

    /// <summary>
    /// Asks the question with the ticked context and the thread so far; the answer streams into a new turn. With finding
    /// files ticked and none held, one discovery call finds them first; a failed one fails the turn, with no answer.
    /// </summary>
    [GenCommand(nameof(CanSend), Name = "SendCommand")]
    public async Task SendAsync()
    {
        if (!CanSend) return;
        if (Model.Profile is not { } profile)
        {
            ErrorMessage = "No model profile is set up: add one in Settings.";
            return;
        }

        string question = Question.Trim();
        var earlier = Thread.Where(t => t.IsComplete).Select(t => new QuickAskExchange(t.Question, t.Answer)).ToList();
        var blocks = ChosenBlocks();
        bool continueChat = IsContinuingChat;
        bool findFiles = !continueChat && IsFindingFilesChosen && _foundBlock == null;
        string? level = Model.SelectedReasoningLevel;
        string? effort = PhaseProfileResolver.ResolvePlanReasoningEffort(profile, level);

        var turn = new QuickAskTurn(question) { IsFindingFiles = findFiles };
        Thread.Add(turn);
        Question = string.Empty;
        ErrorMessage = null;
        using var asking = new CancellationTokenSource();
        _asking = asking;
        IsAsking = true;
        try
        {
            if (continueChat)
            {
                await ContinueChatAsync(turn, profile, effort, question, asking);
                return;
            }

            if (findFiles)
            {
                var found = await _context.FindFilesAsync(question, profile, level, asking.Token, Subject);
                if (!found.Succeeded)
                {
                    _dispatcher.Invoke(() => turn.Error = $"Could not find the files for this question: {found.FailureReason}");
                    return;
                }

                var block = QuickAskContextBuilder.FoundBlock(found);
                bool kept = false;
                _dispatcher.Invoke(() =>
                {
                    // Clear or a new subject may have come while they were found: then they are not kept.
                    if (asking.IsCancellationRequested) return;
                    _foundBlock = block;
                    _foundFileCount = found.Files.Count;
                    turn.FilesLine = FilesLineOf(found.Files);
                    turn.IsFindingFiles = false;
                    SyncFoundFilesRow();
                    kept = true;
                });
                if (!kept) asking.Token.ThrowIfCancellationRequested();
                blocks.Add(block);
            }

            var messages = QuickAskPrompt.Compose(_prompts, blocks, earlier, question);
            await foreach (var chunk in _transport.StreamAsync(profile, effort, messages, asking.Token).WithCancellation(asking.Token))
            {
                if (chunk.CutAtOutputLimit) _dispatcher.Invoke(() => turn.WasCutOff = true);
                else _dispatcher.Invoke(() => turn.Answer = chunk.ReplacesAnswer ? chunk.Text : turn.Answer + chunk.Text);
            }
        }
        catch (OperationCanceledException) when (asking.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _dispatcher.Invoke(() => turn.Error = ex.Message);
        }
        finally
        {
            // The stream may end on a worker thread (no synchronization context in Godot): the view's state changes on the UI thread.
            bool stopped = asking.IsCancellationRequested;
            _dispatcher.Invoke(() =>
            {
                turn.WasStopped = stopped;
                turn.IsFindingFiles = false;
                turn.IsStreaming = false;
                turn.Segments = ResponseTextSegmenter.Segment(turn.Answer, _clipboard, _highlighter);
                _asking = null;
                IsAsking = false;
                SyncFoundFilesRow();
                SyncContinueChatRow();
                if (turn.IsComplete) _cueSounds.PlayIfEnabled(_settings.Current, CueSound.DesignArrived);
            });
        }
    }

    /// <summary>
    /// The thread's chat, else the one of the task the window was opened for. INVARIANT: never the chat of a task that
    /// is only shown now: the window stays open while other tasks are shown, and the question would land in theirs.
    /// </summary>
    private KeptChatHandle? ChatToContinue()
    {
        // While its task is shown, a chat it kept since is seen too.
        if (_context.ShownRunId == _openedForRun) _taskChat = _context.ChatFor(Subject) ?? _taskChat;
        return _threadChat ?? _taskChat;
    }

    /// <summary>
    /// The question alone goes into the thread's chat, else the task's (<see cref="ChatToContinue"/>):
    /// one user message, no context blocks and no earlier turns (the chat holds them). The answer's chat is kept for the
    /// next question. A chat that cannot be continued, or a failed call, fails the turn with the reason.
    /// </summary>
    private async Task ContinueChatAsync(QuickAskTurn turn, ModelProviderConfig profile, string? effort, string question, CancellationTokenSource asking)
    {
        var chat = ChatToContinue();
        if (QuickAskContextBuilder.ContinueChatUnavailableReason(chat, profile) is { } reason)
        {
            _dispatcher.Invoke(() => turn.Error = reason);
            return;
        }

        string text = $"{_prompts.Get(PromptIds.AskContinueChat)}\n\n{_prompts.Get(PromptIds.AskQuickInstruction)}\n\n{question}";
        var messages = new[] { new LlmChatMessage(LlmRole.User, text) };

        PromptExecutionProgress? last = null;
        await foreach (var progress in _transport.ContinueChatAsync(chat!, profile, effort, messages, LlmDispatchPhases.QuickAsk, asking.Token)
                           .WithCancellation(asking.Token))
        {
            last = progress;
            if (progress.CutAtOutputLimit) _dispatcher.Invoke(() => turn.WasCutOff = true);
            if (progress.ReplacesContent) _dispatcher.Invoke(() => turn.Answer = progress.ContentSnapshot);
            else if (!progress.IsReasoningChunk && !string.IsNullOrEmpty(progress.Chunk)) _dispatcher.Invoke(() => turn.Answer += progress.Chunk);
        }

        if (last?.StatusMessage is { } status && status.StartsWith(ErrorPrefix, StringComparison.Ordinal))
        {
            _dispatcher.Invoke(() => turn.Error = status[ErrorPrefix.Length..].Trim());
            return;
        }

        _dispatcher.Invoke(() =>
        {
            // Clear or a new subject may have come while it answered: then its chat is not kept for this thread.
            if (asking.IsCancellationRequested || last == null) return;
            if (!string.IsNullOrEmpty(last.ContentSnapshot)) turn.Answer = last.ContentSnapshot;
            if (last.KeptChat != null) _threadChat = last.KeptChat;
        });
    }

    private const string ErrorPrefix = "Error:";

    /// <summary>Stops the answer being streamed; what arrived stays.</summary>
    [GenCommand(nameof(IsAsking), Name = "StopCommand")]
    public void Stop() => _asking?.Cancel();

    /// <summary>Starts the thread over (the window stays open on its subject); found files are forgotten.</summary>
    [GenCommand(Name = "ClearCommand")]
    public void Clear()
    {
        Stop();
        Thread.Clear();
        ForgetFoundFiles();
        _threadChat = null;
        SyncFoundFilesRow();
        SyncContinueChatRow();
    }

    /// <summary>The window closed: nothing of it is kept (the answer stops, the thread and the question are cleared).</summary>
    public void Forget()
    {
        Clear();
        Question = string.Empty;
        Subject = QuickAskSubject.Nothing;
        _openedForRun = null;
        _taskChat = null;
        SubjectText = "Quick Ask";
        SubjectDetail = null;
        _followsPromptBar = true;
    }

    public void Dispose()
    {
        Stop();
        Model.PropertyChanged -= OnModelChanged;
        foreach (var source in Sources) source.PropertyChanged -= OnSourceChanged;
    }
}
