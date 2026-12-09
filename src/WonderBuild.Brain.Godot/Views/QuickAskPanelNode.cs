using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Brain.Godot.Views.Components;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Quick Ask in Godot (docs/quick-ask.md, QA-3): a floating panel over the shell, without a backdrop. Its title bar
/// drags it, the grip in its corner resizes it, ✕ closes it (and forgets the thread). Ctrl+Enter sends; Esc stops a
/// streaming answer, else closes; Ctrl+T cycles Quick Ask's own effort and Ctrl+M is swallowed (no prompt mode here). The thread follows a streaming answer down unless the user scrolled up.
/// INVARIANT: view-model events only set flags; controls change in <see cref="_Process"/>, on the main thread (Quick
/// Ask's awaits resume on worker threads in Godot).
/// </summary>
public partial class QuickAskPanelNode : Control
{
    private static readonly Vector2 MinPanelSize = new(440, 380);
    private static readonly Vector2 DefaultPanelSize = new(620, 640);

    private readonly List<Action> _threadTeardowns = new();
    private readonly List<Action> _sourceTeardowns = new();
    private readonly List<Action> _teardowns = new();
    private readonly List<QuickAskSourceChoice> _watchedSources = new();
    private readonly List<QuickAskTurn> _watchedTurns = new();
    private readonly Dictionary<QuickAskTurn, Label> _streamingLabels = new();

    private QuickAskViewModel? _quickAsk;
    private PanelContainer _panel = null!;
    private Label _title = null!;
    private Label _detail = null!;
    private HFlowContainer _sources = null!;
    private Label _tokens = null!;
    private Label _error = null!;
    private ScrollContainer _threadScroll = null!;
    private VBoxContainer _thread = null!;
    private Label _emptyThread = null!;
    private TextEdit _question = null!;
    private Button _send = null!;
    private Button _stop = null!;
    private ModelEffortPickerNode _picker = null!;

    private bool _headerDirty, _sourcesDirty, _threadDirty, _answersDirty, _questionDirty, _commandsDirty;
    private bool _stickToBottom = true;
    private bool _dragging;
    private bool _placed;

    public override void _Ready()
    {
        this.WithAutomationId("QuickAsk", "Quick Ask");
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore; // only the panel takes the mouse; the shell stays usable around it
        Visible = false;

        _panel = new PanelContainer { MouseFilter = MouseFilterEnum.Stop, Size = DefaultPanelSize };
        _panel.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(WpfColors.SurfaceBackground, WpfColors.BorderMuted, 8, 0, 0, 1));
        AddChild(_panel);

        var body = new VBoxContainer();
        body.AddThemeConstantOverride("separation", 0);
        _panel.AddChild(body);

        body.AddChild(BuildTitleBar());

        var content = new MarginContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        foreach (string side in new[] { "left", "right", "bottom" }) content.AddThemeConstantOverride($"margin_{side}", 14);
        content.AddThemeConstantOverride("margin_top", 8);
        body.AddChild(content);

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 8);
        content.AddChild(column);

        _detail = BoundControls.Label(string.Empty, WpfColors.TextMuted, 11);
        _detail.MaxLinesVisible = 3;
        _detail.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _detail.EnableTextContextMenu();
        column.AddChild(_detail);
        column.AddChild(BuildSourcesBox());

        _error = BoundControls.Label(string.Empty, WpfColors.AccentDanger, 11).EnableTextContextMenu();
        column.AddChild(_error);

        _threadScroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, SizeFlagsVertical = SizeFlags.ExpandFill };
        _thread = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _thread.AddThemeConstantOverride("separation", 10);
        _threadScroll.AddChild(_thread);
        column.AddChild(_threadScroll);
        var bar = _threadScroll.GetVScrollBar();
        global::Godot.Range.ValueChangedEventHandler onScrolled = value => _stickToBottom = value >= bar.MaxValue - bar.Page - 4;
        Action onExtentChanged = () =>
        {
            if (_stickToBottom) _threadScroll.ScrollVertical = (int)bar.MaxValue;
        };
        bar.ValueChanged += onScrolled;
        bar.Changed += onExtentChanged;
        _teardowns.Add(() =>
        {
            bar.ValueChanged -= onScrolled;
            bar.Changed -= onExtentChanged;
        });

        _emptyThread = BoundControls.Label("Ask a question about the code base. The ticked context goes with it; nothing is saved.", WpfColors.TextMuted, 12);

        column.AddChild(BuildInputBox());
        BuildResizeHandles();
        Resized += ReflowPanel;
        _teardowns.Add(() => Resized -= ReflowPanel);
    }

    // --- Opening, closing ---

    /// <summary>Shows the panel on <paramref name="quickAsk"/> (bringing it to the front when open) and focuses the question.</summary>
    public void Open(QuickAskViewModel quickAsk)
    {
        ArgumentNullException.ThrowIfNull(quickAsk);
        if (!ReferenceEquals(_quickAsk, quickAsk)) Bind(quickAsk);
        if (!_placed) PlaceDefault();
        ReflowPanel();
        Visible = true;
        GetParent()?.MoveChild(this, GetParent().GetChildCount() - 1);
        _question.CallDeferred(Control.MethodName.GrabFocus);
    }

    public void Close()
    {
        if (!Visible) return;
        Visible = false;
        _quickAsk?.Forget();
    }

    private void PlaceDefault()
    {
        var area = GetViewportRect().Size;
        var size = new Vector2(Math.Min(DefaultPanelSize.X, area.X - 40), Math.Min(DefaultPanelSize.Y, area.Y - 80));
        _panel.Size = size;
        _panel.Position = new Vector2(area.X - size.X - 24, 56);
        _placed = true;
    }

    private void Bind(QuickAskViewModel quickAsk)
    {
        Unbind();
        _quickAsk = quickAsk;
        quickAsk.PropertyChanged += OnQuickAskChanged;
        quickAsk.Sources.CollectionChanged += OnSourcesChanged;
        quickAsk.Thread.CollectionChanged += OnThreadChanged;
        _picker.Bind(quickAsk.Model);
        _headerDirty = _sourcesDirty = _threadDirty = _questionDirty = _commandsDirty = true;
    }

    private void Unbind()
    {
        if (_quickAsk == null) return;
        _quickAsk.PropertyChanged -= OnQuickAskChanged;
        _quickAsk.Sources.CollectionChanged -= OnSourcesChanged;
        _quickAsk.Thread.CollectionChanged -= OnThreadChanged;
        WatchSources(Array.Empty<QuickAskSourceChoice>());
        WatchTurns(Array.Empty<QuickAskTurn>());
        _picker.Unbind();
        _quickAsk = null;
    }

    public override void _ExitTree()
    {
        Unbind();
        if (IsInstanceValid(_emptyThread) && _emptyThread.GetParent() == null) _emptyThread.Free();
        RunTeardowns(_threadTeardowns);
        RunTeardowns(_sourceTeardowns);
        RunTeardowns(_teardowns);
    }

    // --- View-model events: flags only (see the class's INVARIANT) ---

    private void OnQuickAskChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(QuickAskViewModel.SubjectText) or nameof(QuickAskViewModel.SubjectDetail)
                or nameof(QuickAskViewModel.ErrorMessage) or nameof(QuickAskViewModel.ChosenTokens)
                or nameof(QuickAskViewModel.ChosenTokensText):
                _headerDirty = true;
                break;
            case nameof(QuickAskViewModel.Question):
                _questionDirty = true;
                _commandsDirty = true;
                break;
            case nameof(QuickAskViewModel.IsAsking) or nameof(QuickAskViewModel.CanSend):
                _commandsDirty = true;
                break;
        }
    }

    private void OnSourcesChanged(object? sender, NotifyCollectionChangedEventArgs e) => _sourcesDirty = true;
    private void OnThreadChanged(object? sender, NotifyCollectionChangedEventArgs e) => _threadDirty = true;
    private void OnSourceChanged(object? sender, PropertyChangedEventArgs e) => _sourcesDirty = true;

    private void OnTurnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(QuickAskTurn.Answer)) _answersDirty = true;
        else _threadDirty = true;
    }

    public override void _Process(double delta)
    {
        if (_quickAsk == null || !Visible) return;
        if (_headerDirty) RefreshHeader();
        if (_sourcesDirty) RebuildSources();
        if (_threadDirty) RebuildThread();
        else if (_answersDirty) RefreshStreamingAnswers();
        if (_questionDirty) RefreshQuestion();
        if (_commandsDirty) RefreshCommands();
    }

    // --- Keys and the mouse ---

    public override void _Input(InputEvent @event)
    {
        if (HandleResizeInput(@event)) return;
        if (!Visible || _quickAsk == null || @event is not InputEventKey { Pressed: true, Echo: false } key) return;
        var focus = GetViewport().GuiGetFocusOwner();
        if (focus == null || !_panel.IsAncestorOf(focus)) return;

        if (key.Keycode == Key.Escape)
        {
            if (_quickAsk.IsAsking) _quickAsk.Stop();
            else Close();
            GetViewport().SetInputAsHandled();
        }
        else if (key.Keycode is Key.Enter or Key.KpEnter && key.CtrlPressed)
        {
            if (_quickAsk.SendCommand.CanExecute(null)) _quickAsk.SendCommand.Execute(null);
            GetViewport().SetInputAsHandled();
        }
        else if (key.Keycode == Key.T && key.CtrlPressed)
        {
            // Quick Ask's own effort (its picker shows Ctrl+T); unhandled, it would reach the prompt bar's effort.
            _picker.CycleReasoningLevel();
            GetViewport().SetInputAsHandled();
        }
        else if (key.Keycode == Key.M && key.CtrlPressed)
        {
            // Quick Ask has no prompt mode: consumed, so the prompt bar's mode does not change while typing here.
            GetViewport().SetInputAsHandled();
        }
    }

    /// <summary>The focus is in the panel: the shell's own shortcuts stay out of the way.</summary>
    public bool HasFocusInside()
    {
        if (!Visible) return false;
        var focus = GetViewport().GuiGetFocusOwner();
        return focus != null && _panel.IsAncestorOf(focus);
    }

    private Control BuildTitleBar()
    {
        var bar = new PanelContainer { MouseFilter = MouseFilterEnum.Stop, MouseDefaultCursorShape = CursorShape.Move };
        var style = GodotStyleFactory.CreateBox(WpfColors.PanelBackground, WpfColors.BorderDark, 0, 14, 8, 0);
        style.CornerRadiusTopLeft = style.CornerRadiusTopRight = 8;
        style.BorderWidthBottom = 1;
        bar.AddThemeStyleboxOverride("panel", style);

        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 6);
        bar.AddChild(row);

        _title = GodotStyleFactory.CreateLabel("Quick Ask", WpfColors.TextBright, 14, GodotFonts.Bold);
        _title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _title.ClipText = true;
        row.AddChild(_title);
        row.AddChild(CreateButton("Refresh", "Read the context again (the files and the journal may have changed); ticks are kept",
            () => _ = _quickAsk?.RefreshContextAsync()).WithAutomationId("QuickAsk.RefreshContext"));
        row.AddChild(CreateButton("Clear", "Start the thread over", () => _quickAsk?.Clear()).WithAutomationId("QuickAsk.Clear"));
        row.AddChild(CreateButton("✕", "Close (the thread is forgotten)", Close).WithAutomationId("QuickAsk.Close", "Close Quick Ask"));

        Control.GuiInputEventHandler onInput = @event => DragPanel(bar, @event);
        bar.GuiInput += onInput;
        _teardowns.Add(() => bar.GuiInput -= onInput);
        return bar;
    }

    private void DragPanel(Control bar, InputEvent @event)
    {
        if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Left } button)
        {
            _dragging = button.Pressed;
            if (button.Pressed) GetParent()?.MoveChild(this, GetParent().GetChildCount() - 1);
            bar.AcceptEvent();
        }
        else if (@event is InputEventMouseMotion motion && _dragging)
        {
            _panel.Position = ClampToView(_panel.Position + motion.Relative, _panel.Size);
            bar.AcceptEvent();
        }
    }

    private Vector2 ClampToView(Vector2 position, Vector2 size)
    {
        var area = GetViewportRect().Size;
        return new Vector2(
            Math.Clamp(position.X, 0, Math.Max(0, area.X - size.X)),
            Math.Clamp(position.Y, 0, Math.Max(0, area.Y - size.Y)));
    }

    private void ReflowPanel()
    {
        if (!_placed) return;

        var area = GetViewportRect().Size;
        var size = _panel.Size;
        _panel.Size = new Vector2(
            Math.Min(size.X, Math.Max(MinPanelSize.X, area.X)),
            Math.Min(size.Y, Math.Max(MinPanelSize.Y, area.Y)));
        _panel.Position = ClampToView(_panel.Position, _panel.Size);
    }

    // --- Sources ---

    private Control BuildSourcesBox()
    {
        var box = new PanelContainer();
        box.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(WpfColors.PanelBackground, WpfColors.BorderDark, 6, 10, 6, 1));
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 10);
        box.AddChild(row);

        _sources = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _sources.AddThemeConstantOverride("h_separation", 14);
        row.AddChild(_sources);
        _tokens = GodotStyleFactory.CreateLabel(string.Empty, WpfColors.TextMuted, 11);
        row.AddChild(_tokens);
        return box;
    }

    private void RebuildSources()
    {
        _sourcesDirty = false;
        var sources = _quickAsk!.Sources.ToList();
        WatchSources(sources);
        RunTeardowns(_sourceTeardowns);
        foreach (var child in _sources.GetChildren()) child.QueueFree();

        foreach (var source in sources)
        {
            string size = source.IsLoading ? "…" : source.SizeText;
            var check = new CheckBox
            {
                Text = $"{source.Title} · {size}",
                ButtonPressed = source.IsChosen,
                Disabled = !source.CanTick,
                TooltipText = source.Hint,
                FocusMode = FocusModeEnum.None
            };
            check.SetAppFontSize(12);
            check.AddThemeColorOverride("font_color", WpfColors.TextPrimary);
            check.AddThemeColorOverride("font_disabled_color", WpfColors.TextDisabled);
            var choice = source;
            BaseButton.ToggledEventHandler onToggled = on => choice.IsChosen = on;
            check.Toggled += onToggled;
            _sourceTeardowns.Add(() =>
            {
                if (IsInstanceValid(check)) check.Toggled -= onToggled;
            });
            _sources.AddChild(check.WithAutomationId("QuickAsk.Source"));
        }

        RefreshHeader();
    }

    private void WatchSources(IReadOnlyList<QuickAskSourceChoice> sources)
    {
        foreach (var source in _watchedSources) source.PropertyChanged -= OnSourceChanged;
        _watchedSources.Clear();
        _watchedSources.AddRange(sources);
        foreach (var source in _watchedSources) source.PropertyChanged += OnSourceChanged;
    }

    private void RefreshHeader()
    {
        _headerDirty = false;
        var quickAsk = _quickAsk!;
        _title.Text = quickAsk.SubjectText;
        _title.TooltipText = quickAsk.SubjectText;
        _detail.Text = quickAsk.SubjectDetail ?? string.Empty;
        _detail.Visible = !string.IsNullOrWhiteSpace(quickAsk.SubjectDetail);
        _tokens.Text = quickAsk.ChosenTokensText;
        _error.Text = quickAsk.ErrorMessage ?? string.Empty;
        _error.Visible = !string.IsNullOrWhiteSpace(quickAsk.ErrorMessage);
    }

    // --- The thread ---

    private void RebuildThread()
    {
        _threadDirty = false;
        _answersDirty = false;
        var turns = _quickAsk!.Thread.ToList();
        WatchTurns(turns);
        RunTeardowns(_threadTeardowns);
        _streamingLabels.Clear();
        foreach (var child in _thread.GetChildren())
        {
            if (child == _emptyThread) _thread.RemoveChild(child);
            else child.QueueFree();
        }

        if (turns.Count == 0)
        {
            _thread.AddChild(_emptyThread);
            return;
        }

        foreach (var turn in turns) _thread.AddChild(BuildTurn(turn));
    }

    private void WatchTurns(IReadOnlyList<QuickAskTurn> turns)
    {
        foreach (var turn in _watchedTurns) turn.PropertyChanged -= OnTurnChanged;
        _watchedTurns.Clear();
        _watchedTurns.AddRange(turns);
        foreach (var turn in _watchedTurns) turn.PropertyChanged += OnTurnChanged;
    }

    private Control BuildTurn(QuickAskTurn turn)
    {
        var box = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        box.AddThemeConstantOverride("separation", 6);

        var questionCard = new PanelContainer();
        questionCard.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(WpfColors.ControlDarkBackground, WpfColors.BorderSubtle, 6, 10, 6, 1));
        var question = BoundControls.Label(turn.Question, WpfColors.TextBright, 13, GodotFonts.SemiBold);
        question.MouseFilter = MouseFilterEnum.Pass;
        question.EnableTextContextMenu();
        questionCard.AddChild(question);
        box.AddChild(questionCard);
        if (turn.FilesLine is { } files) box.AddChild(BoundControls.Label(files, WpfColors.TextMuted, 11).EnableTextContextMenu());

        if (turn.IsFindingFiles)
        {
            box.AddChild(BoundControls.Label("Finding files…", WpfColors.TextMuted, 11, GodotFonts.Italic));
        }
        else if (turn.HasSegments)
        {
            foreach (var segment in turn.Segments)
            {
                box.AddChild(segment is ICodeResponseSegment code ? BuildCodeBlock(code) : BuildProse(segment.Content, turn));
            }
        }
        else if (turn.Answer.Length > 0 || turn.IsStreaming)
        {
            var answer = BuildProse(turn.IsStreaming && turn.Answer.Length == 0 ? "…" : turn.Answer, turn);
            if (turn.IsStreaming) _streamingLabels[turn] = answer;
            box.AddChild(answer);
        }

        if (turn.WasStopped) box.AddChild(BoundControls.Label("Stopped.", WpfColors.TextMuted, 11, GodotFonts.Italic));
        if (turn.WasCutOff) box.AddChild(BoundControls.Label("The answer was cut off at the model's output limit.", WpfColors.TextMuted, 11, GodotFonts.Italic));
        if (turn.Error is { } error) box.AddChild(BoundControls.Label(error, WpfColors.AccentDanger, 11).EnableTextContextMenu());
        return box;
    }

    /// <summary>Prose of an answer; Copy and Read act on the whole answer, as in WPF.</summary>
    private static Label BuildProse(string text, QuickAskTurn turn)
    {
        var label = BoundControls.Label(text, WpfColors.TextPrimary, 14);
        label.AddThemeConstantOverride("line_spacing", 4);
        label.MouseFilter = MouseFilterEnum.Pass;
        label.EnableTextContextMenu(() => turn.Answer);
        return label;
    }

    private Control BuildCodeBlock(ICodeResponseSegment code)
    {
        var container = new VBoxContainer();
        container.AddThemeConstantOverride("separation", 0);

        var header = new PanelContainer();
        header.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(WpfColors.PanelBackground, WpfColors.BorderDark, 4, 10, 4, 1));
        var row = new HBoxContainer();
        var language = GodotStyleFactory.CreateLabel($"{code.LanguageBadge} • {code.LineCountDisplay}", WpfColors.AccentLight, 10, GodotFonts.MonoBold);
        language.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(language);
        var copyCode = CreateButton("Copy Code", "Copy this code block", () => _ = code.CopyToClipboardAsync(), _threadTeardowns);
        LineIconTextures.SetButtonIcon(copyCode, LineIcons.Folios, 12);
        row.AddChild(copyCode);
        header.AddChild(row);
        container.AddChild(header);

        var highlighter = new GodotColorCodeHighlighter();
        highlighter.ConfigureForTokens(code.Tokens, code.Code, code.Language);
        var editor = new CodeEdit
        {
            Text = code.Code,
            Editable = false,
            ScrollFitContentHeight = true,
            GuttersDrawLineNumbers = true,
            SyntaxHighlighter = highlighter
        };
        editor.SetAppFontSize(11);
        GodotStyleFactory.ApplyCodeEditTheme(editor);
        editor.EnableTextContextMenu();
        container.AddChild(editor);
        return container;
    }

    private void RefreshStreamingAnswers()
    {
        _answersDirty = false;
        foreach (var (turn, label) in _streamingLabels)
        {
            if (IsInstanceValid(label) && turn.Answer.Length > 0) label.Text = turn.Answer;
        }
    }

    // --- The question ---

    private Control BuildInputBox()
    {
        var box = new PanelContainer();
        box.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(WpfColors.PanelBackground, WpfColors.BorderMuted, 8, 10, 8, 1));
        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 6);
        box.AddChild(column);

        _question = new TextEdit
        {
            PlaceholderText = "Ask a question (Ctrl+Enter sends)",
            WrapMode = TextEdit.LineWrappingMode.Boundary,
            CustomMinimumSize = new Vector2(0, 64),
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        var inputStyle = new StyleBoxEmpty { ContentMarginLeft = 4, ContentMarginTop = 4, ContentMarginRight = 4, ContentMarginBottom = 4 };
        foreach (string state in new[] { "normal", "focus", "read_only" }) _question.AddThemeStyleboxOverride(state, inputStyle);
        _question.AddThemeColorOverride("font_color", WpfColors.TextBright);
        _question.AddThemeColorOverride("font_placeholder_color", WpfColors.TextMuted);
        _question.AddThemeColorOverride("caret_color", WpfColors.AccentPrimary);
        _question.AddThemeColorOverride("background_color", Colors.Transparent);
        Action onQuestion = () =>
        {
            if (_quickAsk != null && _quickAsk.Question != _question.Text) _quickAsk.Question = _question.Text;
        };
        _question.TextChanged += onQuestion;
        _teardowns.Add(() => _question.TextChanged -= onQuestion);
        _question.WithAutomationId("QuickAsk.Input", "Question");
        column.AddChild(_question);

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 8);
        column.AddChild(row);

        var (chip, profile, level) = ModelEffortPickerNode.CreateChip();
        row.AddChild(chip);
        _picker = new ModelEffortPickerNode { Name = "QuickAskModelPicker" };
        AddChild(_picker);
        _picker.Attach(chip, profile, level);

        row.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });
        _stop = CreateButton("Stop", "Stop the answer (Esc)", () => _quickAsk?.Stop()).WithAutomationId("QuickAsk.Stop");
        _send = CreateButton("Send", "Send (Ctrl+Enter)", () =>
        {
            if (_quickAsk?.SendCommand.CanExecute(null) == true) _quickAsk.SendCommand.Execute(null);
        });
        GodotStyleFactory.ApplyWpfButton(_send, WpfButtonKind.Primary, 16, 3, fontSize: 12, font: GodotFonts.SemiBold);
        row.AddChild(_stop);
        row.AddChild(_send.WithAutomationId("QuickAsk.Send"));
        return box;
    }

    private void RefreshQuestion()
    {
        _questionDirty = false;
        if (_question.Text == _quickAsk!.Question) return;
        _question.Text = _quickAsk.Question;
        _question.SetCaretColumn(_question.GetLine(_question.GetLineCount() - 1).Length);
    }

    private void RefreshCommands()
    {
        _commandsDirty = false;
        _send.Disabled = !_quickAsk!.CanSend;
        _stop.Visible = _quickAsk.IsAsking;
    }

    // --- Helpers ---

    private Button CreateButton(string text, string tooltip, Action pressed, List<Action>? teardowns = null)
    {
        var button = new Button { Text = text, TooltipText = tooltip, FocusMode = FocusModeEnum.None, CustomMinimumSize = new Vector2(0, 26) };
        GodotStyleFactory.ApplyWpfButton(button, WpfButtonKind.Secondary, 10, 2, fontSize: 12);
        button.Pressed += pressed;
        var juice = GodotVfxHelper.AttachButtonJuice(button);
        (teardowns ?? _teardowns).Add(() =>
        {
            juice();
            if (IsInstanceValid(button)) button.Pressed -= pressed;
        });
        return button;
    }

    private static void RunTeardowns(List<Action> teardowns)
    {
        foreach (var teardown in teardowns) teardown();
        teardowns.Clear();
    }
}
