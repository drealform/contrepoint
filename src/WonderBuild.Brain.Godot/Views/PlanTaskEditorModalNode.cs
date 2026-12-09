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
    private CheckBox? _craftCheck;
    private bool _builtShowCraftStub;
    private bool _craftStubDirty;
    private VBoxContainer _content = null!;
    private bool _dirty;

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

        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        card.AddChild(scroll);
        _content = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        _content.AddThemeConstantOverride("separation", 6);
        scroll.AddChild(_content);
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
        if (_craftStubDirty && !_dirty && _watchedTask != null) UpdateCraftStub(_watchedTask);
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
        else if (Array.IndexOf(CraftStubProperties, e.PropertyName) >= 0) _craftStubDirty = true;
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
        _craftCheck = null;
        _builtShowCraftStub = false;
        _craftStubDirty = false;
        _controls.Clear();
        foreach (var child in _content.GetChildren()) child.QueueFree();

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
        foreach (string cause in task.StaleCauses) _content.AddChild(BoundControls.Label($"{SymbolGlyphs.Stale} {cause}", WpfColors.AccentDanger, 13).EnableTextContextMenu());
        foreach (string warning in task.Warnings) _content.AddChild(BoundControls.Label($"⚠ {warning}", WpfColors.AccentWarning, 13).EnableTextContextMenu());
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

        _content.AddChild(BoundControls.Label("Prompt", WpfColors.TextMuted, 13));
        var prompt = _controls.AddTextEdit(_content, task.Prompt, task.IsReadOnly, 110, text => task.Prompt = text).WithAutomationId("PlannedTaskEditor.Prompt", "Prompt");
        prompt.ScrollFitContentHeight = false;
        prompt.SizeFlagsVertical = SizeFlags.ExpandFill;
        _content.AddChild(BoundControls.Label("Expected files (one per line; an estimate)", WpfColors.TextMuted, 13));
        var files = _controls.AddTextEdit(_content, task.FilesText, task.IsReadOnly, 56, text => task.FilesText = text)
            .WithAutomationId("PlannedTaskEditor.Files", "Expected files");
        files.AddThemeFontOverride("font", GodotFonts.Mono);
        if (task.HasNewFiles) _content.AddChild(BoundControls.Label(task.NewFilesText, WpfColors.AccentSuccess, 12).EnableTextContextMenu());
        return titleInput;
    }

    private void BuildNeeds(PlanTaskItemViewModel task)
    {
        _content.AddChild(BoundControls.Label("Needs", WpfColors.TextMuted, 13));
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
        var line = AddRow();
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
        _content.AddChild(BoundControls.Label("Note for the next re-plan about this task", WpfColors.TextMuted, 13));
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

    private void BuildActions(PlanTaskItemViewModel task)
    {
        var actions = AddRow();
        ModalFontZoom.Exclude(actions); // the action buttons keep their size at any zoom
        foreach (var action in task.RunActions.Concat(task.DraftActions))
        {
            _controls.AddCommandButton(actions, action.Label, action.Command).TooltipText = action.Hint ?? string.Empty;
        }
    }

    private HBoxContainer AddRow()
    {
        var row = new HBoxContainer();
        _content.AddChild(row);
        return row;
    }
}
