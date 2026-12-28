using System;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Brain.Godot.Views.Components;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// The planned-task editor for Godot (docs/plan-feature.md, decision 30): a Spotlight-style modal over the graph with
/// every field of one task and its run actions, Previous/Next through the plan's tasks, Escape to close. A thin view
/// over <see cref="PlanTaskEditorViewModel"/>; the fields are rebuilt when another task is shown or its run state
/// changes, never while the user types.
/// </summary>
public partial class PlanTaskEditorModalNode : Control
{
    private static readonly string[] RebuildOnTask =
    {
        nameof(PlanTaskItemViewModel.Status), nameof(PlanTaskItemViewModel.IsEditable), nameof(PlanTaskItemViewModel.Number),
        nameof(PlanTaskItemViewModel.Warnings), nameof(PlanTaskItemViewModel.StaleCauses),
        nameof(PlanTaskItemViewModel.ShowCraftBadge)
    };

    // Updated in place; only the toggle appearing or disappearing rebuilds (a click must not rebuild under the caret).
    private static readonly string[] CraftStubProperties =
    {
        nameof(PlanTaskItemViewModel.UseCraftStub), nameof(PlanTaskItemViewModel.CanToggleCraftStub), nameof(PlanTaskItemViewModel.ShowCraftStubToggle)
    };

    private readonly BoundControls _controls = new();
    private readonly ModalFontZoom _zoom = new(
        "PlanTaskEditor", s => s.PlanTaskEditorZoomScale, (s, scale) => s.PlanTaskEditorZoomScale = scale);
    private PlanTaskEditorViewModel? _editor;
    private PlanTaskItemViewModel? _watchedTask;
    private Label? _keptHint;
    private bool _keptHintDirty;
    private Label? _newFilesNote;
    private bool _newFilesDirty;
    private CheckBox? _craftCheck;
    private bool _builtShowCraftStub;
    private bool _craftStubDirty;
    private VBoxContainer _content = null!;
    private ScrollContainer _scroll = null!;
    private MarginContainer _column = null!;
    private bool _dirty;

    // The Run earlier / Run later / Remove buttons, in DraftActions order: their tooltips (why a move is not possible)
    // follow the task's needs in place, without a rebuild.
    private readonly System.Collections.Generic.List<Button> _draftButtons = new();
    private bool _draftHintsDirty;

    /// <summary>The widest the fields get (WPF: CardContent MaxWidth 1600), centred in the card.</summary>
    private const float ContentMaxWidth = 1600f;

    /// <summary>One spacing rule (as WPF): 4 px from a label to its field, 12 px between fields.</summary>
    private const int LabelToField = 4;
    private const int BetweenFields = 12;

    public override void _Ready()
    {
        this.WithAutomationId("PlannedTaskEditor", "Planned Task editor");
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        Visible = false;

        var backdrop = new ColorRect
        {
            Color = new Color(0.02f, 0.03f, 0.05f, 0.85f),
            MouseFilter = MouseFilterEnum.Ignore
        };
        AddChild(backdrop);
        backdrop.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        backdrop.OffsetTop = 32;
        // The card fills the window (as in WPF); the prompt takes the height the other fields leave.
        var frame = new MarginContainer();
        frame.AddThemeConstantOverride("margin_left", 16);
        frame.AddThemeConstantOverride("margin_right", 16);
        frame.AddThemeConstantOverride("margin_top", 40);
        frame.AddThemeConstantOverride("margin_bottom", 8);
        AddChild(frame);
        frame.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        var card = new PanelContainer();
        card.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(WpfColors.SurfaceBackground, WpfColors.PlanTaskAccent, 8, 16, 12, 2));
        frame.AddChild(card);

        // INVARIANT: scrolls sideways when it must. Disabled, its content's width, CenterColumn's margins included, would be
        // its minimum, and a field wider than the column would widen the card on every layout, endlessly.
        _scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Auto };
        card.AddChild(_scroll);
        // The column keeps the fields at most ContentMaxWidth wide, centred: its side margins follow the card's width.
        _column = new MarginContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        _scroll.AddChild(_column);
        _scroll.Resized += CenterColumn;
        _content = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        _content.AddThemeConstantOverride("separation", LabelToField);
        _column.AddChild(_content);
    }

    private void CenterColumn()
    {
        int side = (int)Math.Max(0, (_scroll.Size.X - ContentMaxWidth) / 2);
        _column.AddThemeConstantOverride("margin_left", side);
        _column.AddThemeConstantOverride("margin_right", side);
    }

    /// <summary>
    /// Text fields with a visible border on the card (as WPF's BorderMuted), the accent when focused, and none once the
    /// plan is approved (read-only). Built on each rebuild, so it takes the current theme's colours.
    /// </summary>
    private static Theme BuildFieldTheme()
    {
        var theme = new Theme();
        var normal = GodotStyleFactory.CreateBox(WpfColors.PanelBackground, WpfColors.BorderMuted, 4, 6, 4, 1);
        var focus = GodotStyleFactory.CreateBox(Colors.Transparent, WpfColors.PlanTaskAccent, 4, 6, 4, 1);
        var readOnly = GodotStyleFactory.CreateBox(Colors.Transparent, Colors.Transparent, 4, 6, 4, 1);
        foreach (string type in new[] { "LineEdit", "TextEdit" })
        {
            theme.SetStylebox("normal", type, normal);
            theme.SetStylebox("focus", type, focus);
            theme.SetStylebox("read_only", type, readOnly);
        }
        return theme;
    }

    public void Bind(PlanTaskEditorViewModel editor)
    {
        ArgumentNullException.ThrowIfNull(editor);
        Unbind();
        _editor = editor;
        _editor.PropertyChanged += OnEditorPropertyChanged;
        _dirty = true;
    }

    public void Unbind()
    {
        WatchTask(null);
        _controls.Clear();
        if (_editor == null) return;
        _editor.PropertyChanged -= OnEditorPropertyChanged;
        _editor = null;
    }

    public Task FlushZoomAsync() => _zoom.FlushAsync();

    public override void _ExitTree()
    {
        _zoom.Dispose();
        if (IsInstanceValid(_scroll)) _scroll.Resized -= CenterColumn;
        Unbind();
    }

    // Before the controls: Ctrl + wheel over a text box zooms instead of scrolling it.
    public override void _Input(InputEvent @event)
    {
        if (!Visible || _editor == null) return;
        if (_zoom.TryHandle(@event, GetViewport())) _zoom.Apply(_content);
        if (@event is InputEventKey { Pressed: true, Echo: false } key) HandleEditorShortcut(_editor, key);
    }

    public override void _Process(double delta)
    {
        if (_keptHintDirty && !_dirty && _keptHint != null && _watchedTask != null)
        {
            _keptHintDirty = false;
            _keptHint.Text = _watchedTask.KeptHint;
        }
        if (_newFilesDirty && !_dirty && _newFilesNote != null && _watchedTask != null)
        {
            _newFilesDirty = false;
            _newFilesNote.Text = _watchedTask.NewFilesText;
            _newFilesNote.Visible = _watchedTask.HasNewFiles;
        }
        if (_craftStubDirty && !_dirty && _watchedTask != null) UpdateCraftStub(_watchedTask);
        if (_draftHintsDirty && !_dirty && _watchedTask != null) UpdateDraftHints(_watchedTask);
        if (!_dirty || _content == null) return;
        _dirty = false;
        Rebuild();
    }

    private void HandleEditorShortcut(PlanTaskEditorViewModel editor, InputEventKey key)
    {
        var command = key switch
        {
            { Keycode: Key.Escape } => editor.CloseCommand,
            { AltPressed: true, CtrlPressed: false, ShiftPressed: false, Keycode: Key.Left } => editor.PreviousCommand,
            { AltPressed: true, CtrlPressed: false, ShiftPressed: false, Keycode: Key.Right } => editor.NextCommand,
            _ => null
        };
        if (command == null) return;

        if (command.CanExecute(null)) command.Execute(null);
        GetViewport().SetInputAsHandled();
    }

    private void OnEditorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlanTaskEditorViewModel.Task) or nameof(PlanTaskEditorViewModel.PositionText)) _dirty = true;
    }

    private void OnTaskPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (Array.IndexOf(RebuildOnTask, e.PropertyName) >= 0) _dirty = true;
        // Updated in place: typing a note must not rebuild the editor under the caret.
        else if (e.PropertyName == nameof(PlanTaskItemViewModel.KeptHint)) _keptHintDirty = true;
        else if (e.PropertyName is nameof(PlanTaskItemViewModel.NewFilesText) or nameof(PlanTaskItemViewModel.HasNewFiles)) _newFilesDirty = true;
        else if (Array.IndexOf(CraftStubProperties, e.PropertyName) >= 0) _craftStubDirty = true;
        else if (e.PropertyName == nameof(PlanTaskItemViewModel.DraftActions)) _draftHintsDirty = true;
    }

    /// <summary>A need was ticked or a task moved: the move buttons' tooltips say anew why they cannot run.</summary>
    private void UpdateDraftHints(PlanTaskItemViewModel task)
    {
        _draftHintsDirty = false;
        var actions = task.DraftActions;
        if (actions.Count != _draftButtons.Count)
        {
            _dirty = true; // the task became editable or read-only: its buttons change
            return;
        }
        for (int i = 0; i < actions.Count; i++)
        {
            if (IsInstanceValid(_draftButtons[i])) _draftButtons[i].TooltipText = actions[i].Hint ?? string.Empty;
        }
    }

    private void UpdateCraftStub(PlanTaskItemViewModel task)
    {
        _craftStubDirty = false;
        if (task.ShowCraftStubToggle != _builtShowCraftStub)
        {
            _dirty = true;
            return;
        }
        if (_craftCheck == null) return;
        _craftCheck.SetPressedNoSignal(task.UseCraftStub);
        _craftCheck.Disabled = !task.CanToggleCraftStub;
    }

    private void WatchTask(PlanTaskItemViewModel? task)
    {
        if (ReferenceEquals(_watchedTask, task)) return;
        if (_watchedTask != null) _watchedTask.PropertyChanged -= OnTaskPropertyChanged;
        _watchedTask = task;
        if (_watchedTask != null) _watchedTask.PropertyChanged += OnTaskPropertyChanged;
    }

    // --- Building ---

    private void Rebuild()
    {
        _keptHint = null;
        _keptHintDirty = false;
        _newFilesNote = null;
        _newFilesDirty = false;
        _craftCheck = null;
        _builtShowCraftStub = false;
        _craftStubDirty = false;
        _draftButtons.Clear();
        _draftHintsDirty = false;
        _controls.Clear();
        foreach (var child in _content.GetChildren()) child.QueueFree();
        _content.Theme = BuildFieldTheme();

        var task = _editor?.Task;
        bool taskChanged = !ReferenceEquals(task, _watchedTask);
        WatchTask(task);
        bool wasVisible = Visible;
        Visible = task != null;
        if (Visible && !wasVisible) MoveToFront(); // above a floating Quick Ask panel opened earlier
        if (_editor == null || task == null) return;

        BuildHeader(_editor);
        var title = BuildFields(task);
        BuildNeeds(task);
        BuildProfile(_editor, task);
        // Stale causes, then warnings: one group, set apart from the profile row as a field is.
        var notes = task.StaleCauses.Select(c => (Text: $"{SymbolGlyphs.Stale} {c}", Color: WpfColors.AccentDanger))
            .Concat(task.Warnings.Select(w => (Text: $"⚠ {w}", Color: WpfColors.AccentWarning)));
        bool firstNote = true;
        foreach (var (text, color) in notes)
        {
            var label = BoundControls.Label(text, color, 13).EnableTextContextMenu();
            _content.AddChild(firstNote ? WithGapAbove(label) : label);
            firstNote = false;
        }
        BuildRevision(task);
        BuildActions(task);
        ApplyEditorFontSizes(_content);
        _zoom.Apply(_content);
        if (taskChanged) title.GrabFocus();
    }

    private const int EditorFontSize = 14;

    private static void ApplyEditorFontSizes(Node node)
    {
        foreach (var child in node.GetChildren())
        {
            if (child is Control control and (BaseButton or LineEdit or TextEdit) &&
                !control.HasThemeFontSizeOverride("font_size"))
            {
                control.SetAppFontSize(EditorFontSize);
            }
            ApplyEditorFontSizes(child);
        }
    }

    private void BuildHeader(PlanTaskEditorViewModel editor)
    {
        var header = AddRow();
        header.AddChild(BoundControls.Label(editor.PositionText, WpfColors.PlanTaskAccent, 15, GodotFonts.SemiBold));
        _controls.AddCommandButton(header, "◀ Previous", editor.PreviousCommand).WithAutomationId("PlannedTaskEditor.Previous");
        _controls.AddCommandButton(header, "Next ▶", editor.NextCommand).WithAutomationId("PlannedTaskEditor.Next");
        _controls.AddCommandButton(header, "✕ Close (Esc)", editor.CloseCommand).WithAutomationId("PlannedTaskEditor.Close", "Close Planned Task editor");
    }

    private LineEdit BuildFields(PlanTaskItemViewModel task)
    {
        var title = AddRow();
        title.AddChild(BoundControls.InlineLabel($"{task.Number}.", WpfColors.PlanTaskAccent, 17, GodotFonts.Bold));
        var titleInput = _controls.AddLineEdit(title, task.Title, task.IsReadOnly, text => task.Title = text)
            .WithAutomationId("PlannedTaskEditor.Title", "Title");
        title.AddChild(BoundControls.InlineLabel(task.StatusText, GodotStyleFactory.ParseHex(task.StatusColorHexFor(WpfColors.IsLightTheme)), 13, GodotFonts.SemiBold));

        AddFieldLabel("Prompt");
        var prompt = _controls.AddTextEdit(_content, task.Prompt, task.IsReadOnly, 110, text => task.Prompt = text).WithAutomationId("PlannedTaskEditor.Prompt", "Prompt");
        prompt.ScrollFitContentHeight = false;
        prompt.SizeFlagsVertical = SizeFlags.ExpandFill;
        // What to try once the task is applied: shown on its card and Inspection Focus's completion card, never sent to its run.
        AddFieldLabel("Check once applied");
        var check = _controls.AddTextEdit(_content, task.Check, task.IsReadOnly, 30, text => task.Check = text).WithAutomationId("PlannedTaskEditor.Check", "Check once applied");
        check.TooltipText = "What to try once the task is applied, e.g. run the app and open the new tab. Shown to you, not sent to the task's run";
        AddFieldLabel("Expected files (one per line; an estimate)");
        var files = _controls.AddTextEdit(_content, task.FilesText, task.IsReadOnly, 56, text => task.FilesText = text)
            .WithAutomationId("PlannedTaskEditor.Files", "Expected files");
        files.AddThemeFontOverride("font", GodotFonts.Mono);
        // Always built, shown while there are new files, and updated in place as the file names are typed.
        _newFilesNote = BoundControls.Label(task.NewFilesText, WpfColors.AccentSuccess, 12).EnableTextContextMenu();
        _newFilesNote.Visible = task.HasNewFiles;
        _content.AddChild(_newFilesNote);
        return titleInput;
    }

    private void BuildNeeds(PlanTaskItemViewModel task)
    {
        AddFieldLabel("Depends on");
        if (task.Needs.Count == 0)
        {
            _content.AddChild(BoundControls.Label("None: no earlier task to build on", WpfColors.TextMuted, 13));
            return;
        }
        var needs = new HFlowContainer();
        _content.AddChild(needs);
        foreach (var option in task.Needs)
        {
            _controls.AddCheckBox(needs, option.Label, option.IsSelected, !task.IsEditable, pressed => option.IsSelected = pressed).WithAutomationId("PlannedTaskEditor.Need");
        }
    }

    private void BuildProfile(PlanTaskEditorViewModel editor, PlanTaskItemViewModel task)
    {
        var line = new HBoxContainer();
        _content.AddChild(WithGapAbove(line));
        line.AddChild(BoundControls.InlineLabel("Profile", WpfColors.TextMuted, 13));
        var choices = editor.Plan.ProfileChoices.ToList();
        int selected = Math.Max(0, choices.IndexOf(task.ProfileChoice));
        _controls.AddOptionButton(line, choices, selected, !task.IsEditable, index => task.ProfileChoice = choices[index]).WithAutomationId("PlannedTaskEditor.Profile", "Profile");
        if (!string.IsNullOrEmpty(task.ChallengeLevel)) line.AddChild(BoundControls.InlineLabel($"Difficulty: {task.ChallengeLevel}", WpfColors.TextMuted, 13));
        if (task.SuggestsStrongerProfile) line.AddChild(BoundControls.InlineLabel("⚠ difficult: consider a stronger profile", WpfColors.AccentWarning, 13));
        if (task.ShowCraftBadge)
        {
            var craftLabel = BoundControls.InlineLabel("[Craft]", WpfColors.AccentWarning, 12, GodotFonts.SemiBold);
            craftLabel.TooltipText = "Craft radar: self-contained algorithm candidate";
            craftLabel.MouseFilter = MouseFilterEnum.Pass;
            line.AddChild(craftLabel);
        }
        _builtShowCraftStub = task.ShowCraftStubToggle;
        if (task.ShowCraftStubToggle)
        {
            _craftCheck = _controls.AddCheckBox(
                line,
                "Craft stub",
                task.UseCraftStub,
                disabled: !task.CanToggleCraftStub,
                pressed => { if (task.CanToggleCraftStub) task.UseCraftStub = pressed; },
                tooltip: "Craftsman's Stub: scaffolds surrounding types and wiring while leaving the core algorithmic method body stubbed for you to write.")
                .WithAutomationId("PlannedTaskEditor.CraftStub");
        }
    }

    private void BuildRevision(PlanTaskItemViewModel task)
    {
        AddFieldLabel("Note for the next re-plan about this task");
        var line = AddRow();
        _controls.AddLineEdit(line, task.Note, readOnly: false, text => task.Note = text).WithAutomationId("PlannedTaskEditor.Note", "Note for the next re-plan");
        if (task.CanChangeKept) // a task that ran is always kept; nothing to choose
        {
            _controls.AddCheckBox(line, "Keep as is", task.IsKept, disabled: false, pressed => task.IsKept = pressed,
                tooltip: "A re-plan restores this task exactly; tasks that already ran are always kept")
                .WithAutomationId("PlannedTaskEditor.KeepAsIs");
        }

        // When Keep as is matters: what a re-plan does with this task
        _keptHint = BoundControls.Label(task.KeptHint, WpfColors.TextMuted, 13).EnableTextContextMenu();
        _content.AddChild(_keptHint);
    }

    /// <summary>The action row, set apart from the fields: a line above it and more room below it than between fields.</summary>
    private void BuildActions(PlanTaskItemViewModel task)
    {
        var separator = new HSeparator();
        separator.AddThemeStyleboxOverride("separator", new StyleBoxLine { Color = WpfColors.BorderMuted, Thickness = 1 });
        separator.AddThemeConstantOverride("separation", 1);
        _content.AddChild(WithGapAbove(separator, BetweenFields + LabelToField));

        var frame = new MarginContainer();
        frame.AddThemeConstantOverride("margin_top", 8);
        frame.AddThemeConstantOverride("margin_bottom", 8);
        _content.AddChild(frame);
        var actions = new HBoxContainer();
        frame.AddChild(actions);
        ModalFontZoom.Exclude(actions); // the action buttons keep their size at any zoom
        foreach (var action in task.RunActions)
        {
            _controls.AddCommandButton(actions, action.Label, action.Command).TooltipText = action.Hint ?? string.Empty;
        }
        foreach (var action in task.DraftActions)
        {
            var button = _controls.AddCommandButton(actions, action.Label, action.Command);
            button.TooltipText = action.Hint ?? string.Empty;
            _draftButtons.Add(button);
        }
    }

    /// <summary>A field's label, <see cref="BetweenFields"/> below the field before it.</summary>
    private void AddFieldLabel(string text) => _content.AddChild(WithGapAbove(BoundControls.Label(text, WpfColors.TextMuted, 13)));

    /// <summary>
    /// Wraps <paramref name="control"/> so it sits <paramref name="gap"/> below what comes before it (the column's own
    /// separation included).
    /// </summary>
    private static MarginContainer WithGapAbove(Control control, int gap = BetweenFields)
    {
        var margin = new MarginContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        margin.AddThemeConstantOverride("margin_top", Math.Max(0, gap - LabelToField));
        margin.AddChild(control);
        return margin;
    }

    private HBoxContainer AddRow()
    {
        var row = new HBoxContainer();
        _content.AddChild(row);
        return row;
    }
}
