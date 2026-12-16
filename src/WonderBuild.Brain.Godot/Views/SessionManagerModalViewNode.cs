using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Input;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Session manager overlay: every stored session with workspace, last activity and task count; check sessions, sort
/// them and delete them in one go. Binds to <see cref="SessionManagerViewModel"/>; closing it any way resolves the dialog.
/// </summary>
public partial class SessionManagerModalViewNode : Control
{
    private const float WorkspaceColumnWidth = 150f;
    private const float LastActiveColumnWidth = 120f;
    private const float TasksColumnWidth = 56f;
    private const float CheckColumnWidth = 28f;
    private const float TitleMaxWidth = 320f;

    private readonly List<Action> _uiTeardowns = new();
    private readonly List<Action> _rowTeardowns = new();
    private SessionManagerViewModel? _viewModel;
    private bool _rebuildQueued;
    private CelestialThemeDescriptor _palette = CelestialThemePalette.Get(CelestialGraphTheme.CopernicanHeliocentric);

    private ColorRect _backdrop = null!;
    private PanelContainer _modalCard = null!;
    private Label _glyphLabel = null!;
    private Label _headerLabel = null!;
    private Label _sortCaption = null!;
    private OptionButton _sortPicker = null!;
    private Label _workspaceCaption = null!;
    private OptionButton _workspacePicker = null!;
    private HBoxContainer _columnTitles = null!;
    private PanelContainer _listPanel = null!;
    private VBoxContainer _rows = null!;
    private Button _selectAllBtn = null!;
    private Button _selectNoneBtn = null!;
    private Button _selectOldestBtn = null!;
    private SpinBox _selectOldestCount = null!;
    private Label _selectionLabel = null!;
    private Label _statusLabel = null!;
    private Button _closeBtn = null!;
    private Button _deleteBtn = null!;

    public override void _Ready()
    {
        this.WithAutomationId("SessionManager", "Manage sessions");
        BuildUiHierarchy();
    }

    public void OpenModal(SessionManagerViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        Unbind();

        _viewModel = viewModel;
        _viewModel.RequestClose += CloseModal;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.Items.CollectionChanged += OnItemsChanged;

        Visible = true;
        MoveToFront();
        _palette = CelestialThemePalette.Get(UserSettingsManager.Instance.Current.GraphTheme);
        ApplyPalette();

        _sortPicker.Select(viewModel.SelectedSortIndex);
        _workspacePicker.Clear();
        foreach (string option in viewModel.WorkspaceOptions) _workspacePicker.AddItem(option);
        _workspacePicker.Select(viewModel.SelectedWorkspaceIndex);
        RebuildRows();
        RefreshFromViewModel();
        GodotVfxHelper.PlayPopIn(_modalCard, 0.18);
    }

    public void CloseModal()
    {
        Unbind();
        Visible = false;
    }

    /// <summary>Detaches the dialog; one still open resolves as closed (NotifyClosed is a no-op once resolved).</summary>
    public void Unbind()
    {
        ClearRows();
        if (_viewModel == null) return;

        var viewModel = _viewModel;
        _viewModel = null;
        viewModel.RequestClose -= CloseModal;
        viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        viewModel.Items.CollectionChanged -= OnItemsChanged;
        viewModel.NotifyClosed();
    }

    public override void _Input(InputEvent @event)
    {
        if (!Visible || _viewModel == null || @event is not InputEventKey { Pressed: true, Echo: false } keyEvent)
        {
            return;
        }

        if (keyEvent.Keycode == Key.Escape)
        {
            GetViewport().SetInputAsHandled();
            var renaming = FindRenamingItem();
            if (renaming != null) _viewModel.CancelRenameCommand.Execute(renaming);
            else ExecuteIfAllowed(_viewModel.CloseCommand);
        }
    }

    public override void _ExitTree()
    {
        Unbind();
        for (int i = 0; i < _uiTeardowns.Count; i++)
        {
            _uiTeardowns[i].Invoke();
        }
        _uiTeardowns.Clear();

        base._ExitTree();
    }

    private void BuildUiHierarchy()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        Visible = false;

        _backdrop = new ColorRect
        {
            Color = new Color(0.02f, 0.03f, 0.05f, 0.85f),
            MouseFilter = MouseFilterEnum.Ignore,
            Material = GodotVfxHelper.AreEffectsEnabled ? GodotShaderLibrary.CreateSpotlightBackdropMaterial() : null
        };
        AddChild(_backdrop);
        _backdrop.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        var centerContainer = new CenterContainer();
        AddChild(centerContainer);
        centerContainer.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        _modalCard = new PanelContainer();
        centerContainer.AddChild(_modalCard);
        var cardBody = ModalCardFit.Attach(_modalCard, new Vector2(760, 540));

        var mainVBox = new VBoxContainer();
        mainVBox.AddThemeConstantOverride("separation", 10);
        ModalCardFit.AddContent(cardBody, mainVBox);

        mainVBox.AddChild(BuildHeader());
        mainVBox.AddChild(BuildList());
        mainVBox.AddChild(BuildSelectionRow());

        _statusLabel = CreateLabel(string.Empty, 11).WithAutomationId("SessionManager.Status");
        _statusLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _statusLabel.HorizontalAlignment = HorizontalAlignment.Right;
        mainVBox.AddChild(_statusLabel);

        mainVBox.AddChild(BuildFooter());
    }

    private Control BuildHeader()
    {
        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", 8);
        _glyphLabel = CreateLabel("☰", 16);
        header.AddChild(_glyphLabel);
        _headerLabel = CreateLabel(string.Empty, 16);
        _headerLabel.AddThemeFontOverride("font", GodotFonts.Bold);
        _headerLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(_headerLabel);

        // Workspace filter: its options come with each dialog (OpenModal).
        _workspaceCaption = CreateLabel("Workspace", 12);
        _workspaceCaption.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        header.AddChild(_workspaceCaption);
        _workspacePicker = new OptionButton { CustomMinimumSize = new Vector2(160, 0), FocusMode = FocusModeEnum.None }
            .WithAutomationId("SessionManager.Workspace", "Workspace");
        _workspacePicker.SetAppFontSize(12);
        _workspacePicker.ItemSelected += OnWorkspaceSelected;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_workspacePicker)) _workspacePicker.ItemSelected -= OnWorkspaceSelected; });
        header.AddChild(_workspacePicker);
        header.AddChild(Spacer(8));

        _sortCaption = CreateLabel("Sort by", 12);
        _sortCaption.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        header.AddChild(_sortCaption);

        _sortPicker = new OptionButton { CustomMinimumSize = new Vector2(200, 0), FocusMode = FocusModeEnum.None }
            .WithAutomationId("SessionManager.Sort", "Sort by");
        foreach (string label in SessionManagerViewModel.SortOptionLabels) _sortPicker.AddItem(label);
        _sortPicker.SetAppFontSize(12);
        _sortPicker.ItemSelected += OnSortSelected;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_sortPicker)) _sortPicker.ItemSelected -= OnSortSelected; });
        header.AddChild(_sortPicker);
        return header;
    }

    private Control BuildList()
    {
        _listPanel = new PanelContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 4);
        _listPanel.AddChild(box);

        _columnTitles = CreateRowLayout();
        _columnTitles.AddChild(Spacer(CheckColumnWidth));
        _columnTitles.AddChild(Column(CreateLabel("Session", 11), 0f, expand: true));
        _columnTitles.AddChild(Column(CreateLabel("Workspace", 11), WorkspaceColumnWidth));
        _columnTitles.AddChild(Column(CreateLabel("Last active", 11), LastActiveColumnWidth));
        var tasksTitle = CreateLabel("Tasks", 11);
        tasksTitle.HorizontalAlignment = HorizontalAlignment.Right;
        _columnTitles.AddChild(Column(tasksTitle, TasksColumnWidth));
        box.AddChild(_columnTitles);

        var scroll = new ScrollContainer
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        box.AddChild(scroll);

        _rows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill }.WithAutomationId("SessionManager.List");
        _rows.AddThemeConstantOverride("separation", 2);
        scroll.AddChild(_rows);
        return _listPanel;
    }

    private Control BuildSelectionRow()
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 6);
        _selectAllBtn = CreateWiredButton("Select all", () => ExecuteIfAllowed(_viewModel?.SelectAllCommand)).WithAutomationId("SessionManager.SelectAll");
        row.AddChild(_selectAllBtn);
        _selectNoneBtn = CreateWiredButton("Select none", () => ExecuteIfAllowed(_viewModel?.SelectNoneCommand)).WithAutomationId("SessionManager.SelectNone");
        row.AddChild(_selectNoneBtn);

        // Select oldest N: the least recently active shown sessions, whatever the sort.
        row.AddChild(Spacer(8));
        _selectOldestBtn = CreateWiredButton("Select oldest", () => ExecuteIfAllowed(_viewModel?.SelectOldestCommand)).WithAutomationId("SessionManager.SelectOldest");
        _selectOldestBtn.TooltipText = "Check the N least recently active sessions shown (never the current one)";
        row.AddChild(_selectOldestBtn);
        _selectOldestCount = new SpinBox { MinValue = 1, MaxValue = 999, Step = 1, Rounded = true, Value = 5, CustomMinimumSize = new Vector2(76, 0) }
            .WithAutomationId("SessionManager.SelectOldestCount", "How many to select");
        _selectOldestCount.ValueChanged += OnSelectOldestCountChanged;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(_selectOldestCount)) _selectOldestCount.ValueChanged -= OnSelectOldestCountChanged; });
        row.AddChild(_selectOldestCount);

        _selectionLabel = CreateLabel(string.Empty, 12).WithAutomationId("SessionManager.Selection");
        _selectionLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _selectionLabel.HorizontalAlignment = HorizontalAlignment.Right;
        _selectionLabel.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        row.AddChild(_selectionLabel);
        return row;
    }

    private Control BuildFooter()
    {
        var footer = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        footer.AddThemeConstantOverride("separation", 8);

        _closeBtn = CreateWiredButton("Close", () => ExecuteIfAllowed(_viewModel?.CloseCommand)).WithAutomationId("SessionManager.Close");
        _closeBtn.TooltipText = "Close (Esc)";
        footer.AddChild(_closeBtn);

        _deleteBtn = CreateWiredButton("Delete selected", () => ExecuteIfAllowed(_viewModel?.DeleteSelectedCommand)).WithAutomationId("SessionManager.Delete");
        footer.AddChild(_deleteBtn);
        return footer;
    }

    private void ApplyPalette()
    {
        var border = GodotStyleFactory.ParseHex(_palette.CardBorderColorHex);
        var panelBg = GodotStyleFactory.ParseHex(_palette.CardBackgroundHex);
        var textBright = GodotStyleFactory.ParseHex(_palette.PrimaryTextHex);
        var textSecondary = GodotStyleFactory.ParseHex(_palette.SecondaryTextHex);
        var textMuted = GodotStyleFactory.ParseHex(_palette.MutedTextHex);
        var accent = GodotStyleFactory.ParseHex(_palette.PrimaryAccentHex);
        var secondaryBg = GodotStyleFactory.ParseHex(_palette.CardHeaderBackgroundHex);

        _modalCard.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateCardStyle(
            _palette,
            bgOverride: GodotStyleFactory.ParseHex(_palette.CanvasBackgroundHex),
            cornerRadius: 6,
            padX: 18,
            padY: 18));
        _listPanel.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(panelBg, border, cornerRadius: 4, padX: 6, padY: 6));

        _glyphLabel.AddThemeColorOverride("font_color", accent);
        _headerLabel.AddThemeColorOverride("font_color", textBright);
        _sortCaption.AddThemeColorOverride("font_color", textMuted);
        _workspaceCaption.AddThemeColorOverride("font_color", textMuted);
        foreach (Node child in _columnTitles.GetChildren())
        {
            if (child is Label label) label.AddThemeColorOverride("font_color", textMuted);
        }
        _selectionLabel.AddThemeColorOverride("font_color", textSecondary);
        _statusLabel.AddThemeColorOverride("font_color", textMuted);

        GodotStyleFactory.ApplyButtonTheme(_sortPicker, secondaryBg, border, textSecondary, cornerRadius: 3, padX: 8, padY: 3);
        GodotStyleFactory.ApplyPopupMenuStyle(_sortPicker.GetPopup());
        GodotStyleFactory.ApplyButtonTheme(_workspacePicker, secondaryBg, border, textSecondary, cornerRadius: 3, padX: 8, padY: 3);
        GodotStyleFactory.ApplyPopupMenuStyle(_workspacePicker.GetPopup());
        GodotStyleFactory.ApplyButtonTheme(_selectAllBtn, secondaryBg, border, textSecondary, cornerRadius: 3, padX: 10, padY: 3);
        GodotStyleFactory.ApplyButtonTheme(_selectNoneBtn, secondaryBg, border, textSecondary, cornerRadius: 3, padX: 10, padY: 3);
        GodotStyleFactory.ApplyButtonTheme(_selectOldestBtn, secondaryBg, border, textSecondary, cornerRadius: 3, padX: 10, padY: 3);
        GodotStyleFactory.ApplyButtonTheme(_closeBtn, secondaryBg, border, textSecondary, cornerRadius: 3, padX: 14, padY: 4);
        GodotStyleFactory.ApplyWpfButton(_deleteBtn, WpfButtonKind.Danger, padX: 14, padY: 4, cornerRadius: 3, fontSize: 12);
    }

    private void RebuildRows()
    {
        _rebuildQueued = false;
        ClearRows();
        if (_viewModel == null) return;

        var rowBg = GodotStyleFactory.ParseHex(_palette.CardHeaderBackgroundHex);
        var border = GodotStyleFactory.ParseHex(_palette.CardBorderColorHex);
        var rowStyle = GodotStyleFactory.CreateBadgeStyle(rowBg, border, cornerRadius: 3, padX: 6, padY: 3);
        foreach (var item in _viewModel.Items)
        {
            _rows.AddChild(CreateRow(item, rowStyle));
        }
    }

    private Control CreateRow(SessionManagerItemViewModel item, StyleBoxFlat rowStyle)
    {
        var textBright = GodotStyleFactory.ParseHex(_palette.PrimaryTextHex);
        var textSecondary = GodotStyleFactory.ParseHex(_palette.SecondaryTextHex);
        var accent = GodotStyleFactory.ParseHex(_palette.PrimaryAccentHex);

        var panel = new PanelContainer { TooltipText = item.ToolTip, MouseFilter = MouseFilterEnum.Pass };
        panel.AddThemeStyleboxOverride("panel", rowStyle);
        var row = CreateRowLayout();
        panel.AddChild(row);

        var check = new CheckBox
        {
            ButtonPressed = item.IsSelected,
            Disabled = !item.CanSelect,
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = new Vector2(CheckColumnWidth, 0)
        }.WithAutomationId("SessionManager.Select", item.Title);
        // A disabled CheckBox looks enabled in this theme: dim it, as WPF greys out the current session's box.
        if (!item.CanSelect) check.Modulate = new Color(1f, 1f, 1f, 0.35f);
        row.AddChild(check);

        // The title keeps its own width (up to the WPF view's 320 px) so the badge sits right after it.
        var titleBox = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        titleBox.AddThemeConstantOverride("separation", 8);
        var title = CreateLabel(item.Title, 12);
        title.AddThemeColorOverride("font_color", textBright);
        title.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        GodotStyleFactory.FitLabelWidth(title, TitleMaxWidth);
        titleBox.AddChild(title);
        if (item.IsCurrent)
        {
            var badge = new PanelContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
            badge.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(Colors.Transparent, accent, cornerRadius: 8, padX: 6, padY: 0));
            var badgeLabel = CreateLabel("current", 10);
            badgeLabel.AddThemeColorOverride("font_color", accent);
            badge.AddChild(badgeLabel);
            titleBox.AddChild(badge);
        }

        var renameBtn = new Button { Text = "✎", FocusMode = FocusModeEnum.None, TooltipText = "Rename this session", SizeFlagsVertical = SizeFlags.ShrinkCenter }
            .WithAutomationId("SessionManager.Rename", "Rename");
        renameBtn.SetAppFontSize(11);
        GodotStyleFactory.ApplyButtonTheme(renameBtn, GodotStyleFactory.ParseHex(_palette.CardHeaderBackgroundHex),
            GodotStyleFactory.ParseHex(_palette.CardBorderColorHex), textSecondary, cornerRadius: 3, padX: 5, padY: 0);
        titleBox.AddChild(renameBtn);

        // The editor replaces the title line while renaming: Enter saves, Esc cancels (see _Input), leaving it saves.
        var editor = new LineEdit { Visible = false, SizeFlagsHorizontal = SizeFlags.ExpandFill, SelectAllOnFocus = true }
            .WithAutomationId("SessionManager.RenameInput", "Session name");
        editor.SetAppFontSize(12);
        row.AddChild(titleBox);
        row.AddChild(editor);

        row.AddChild(Column(SecondaryLabel(item.WorkspaceLabel, textSecondary), WorkspaceColumnWidth));
        var lastActive = SecondaryLabel(item.LastActiveText, textSecondary);
        lastActive.AddThemeFontOverride("font", GodotFonts.Mono);
        row.AddChild(Column(lastActive, LastActiveColumnWidth));
        var tasks = SecondaryLabel(item.TaskCount.ToString(), textSecondary);
        tasks.HorizontalAlignment = HorizontalAlignment.Right;
        row.AddChild(Column(tasks, TasksColumnWidth));

        void OnToggled(bool pressed) => item.IsSelected = pressed;
        void OnRenamePressed() => _viewModel?.StartRenameCommand.Execute(item);
        void OnEditorChanged(string text) => item.EditingTitle = text;
        void OnEditorSubmitted(string text) => _viewModel?.CommitRenameCommand.Execute(item);
        void OnEditorFocusExited()
        {
            if (item.IsRenaming) _viewModel?.CommitRenameCommand.Execute(item);
        }

        void ApplyItem()
        {
            if (!GodotObject.IsInstanceValid(check)) return;
            check.SetPressedNoSignal(item.IsSelected);
            title.Text = item.Title;
            GodotStyleFactory.FitLabelWidth(title, TitleMaxWidth);
            lastActive.Text = item.LastActiveText;
            panel.TooltipText = item.ToolTip;
            bool showEditor = item.IsRenaming;
            if (showEditor == editor.Visible) return;

            titleBox.Visible = !showEditor;
            editor.Visible = showEditor;
            if (showEditor)
            {
                editor.Text = item.EditingTitle;
                editor.GrabFocus();
                editor.SelectAll();
            }
        }

        // A rename finishes after an await: apply item changes on the main thread.
        void OnItemChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(SessionManagerItemViewModel.EditingTitle)) Callable.From(ApplyItem).CallDeferred();
        }

        check.Toggled += OnToggled;
        renameBtn.Pressed += OnRenamePressed;
        editor.TextChanged += OnEditorChanged;
        editor.TextSubmitted += OnEditorSubmitted;
        editor.FocusExited += OnEditorFocusExited;
        item.PropertyChanged += OnItemChanged;
        var juiceTeardown = GodotVfxHelper.AttachButtonJuice(renameBtn);
        _rowTeardowns.Add(() =>
        {
            item.PropertyChanged -= OnItemChanged;
            juiceTeardown();
            if (GodotObject.IsInstanceValid(check)) check.Toggled -= OnToggled;
            if (GodotObject.IsInstanceValid(renameBtn)) renameBtn.Pressed -= OnRenamePressed;
            if (GodotObject.IsInstanceValid(editor))
            {
                editor.TextChanged -= OnEditorChanged;
                editor.TextSubmitted -= OnEditorSubmitted;
                editor.FocusExited -= OnEditorFocusExited;
            }
        });

        // Measured again once the row is in the tree: before that the label measures with the fallback font.
        Callable.From(() =>
        {
            if (GodotObject.IsInstanceValid(title)) GodotStyleFactory.FitLabelWidth(title, TitleMaxWidth);
        }).CallDeferred();
        return panel;
    }

    private void ClearRows()
    {
        for (int i = 0; i < _rowTeardowns.Count; i++)
        {
            _rowTeardowns[i].Invoke();
        }
        _rowTeardowns.Clear();

        if (_rows == null) return;
        foreach (Node child in _rows.GetChildren())
        {
            _rows.RemoveChild(child);
            child.QueueFree();
        }
    }

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // Sorting moves every row and a delete may finish off the main thread: rebuild once, on the main thread.
        if (_rebuildQueued) return;
        _rebuildQueued = true;
        Callable.From(RebuildRows).CallDeferred();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        Callable.From(RefreshFromViewModel).CallDeferred();
    }

    private void RefreshFromViewModel()
    {
        if (!GodotObject.IsInstanceValid(this) || _viewModel == null) return;

        _headerLabel.Text = _viewModel.HeaderText;
        _selectionLabel.Text = _viewModel.SelectionSummary;
        _statusLabel.Text = _viewModel.StatusText;
        _statusLabel.Visible = !string.IsNullOrEmpty(_viewModel.StatusText);
        _sortPicker.Disabled = _viewModel.IsDeleting;
        _workspacePicker.Disabled = _viewModel.IsDeleting;
        _selectAllBtn.Disabled = !_viewModel.SelectAllCommand.CanExecute(null);
        _selectNoneBtn.Disabled = !_viewModel.SelectNoneCommand.CanExecute(null);
        _selectOldestBtn.Disabled = !_viewModel.SelectOldestCommand.CanExecute(null);
        _selectOldestCount.SetValueNoSignal(_viewModel.SelectOldestCount);
        _deleteBtn.Disabled = !_viewModel.DeleteSelectedCommand.CanExecute(null);
    }

    private void OnSelectOldestCountChanged(double value)
    {
        if (_viewModel != null) _viewModel.SelectOldestCount = (int)value;
    }

    private SessionManagerItemViewModel? FindRenamingItem()
    {
        if (_viewModel == null) return null;
        foreach (var item in _viewModel.Items)
        {
            if (item.IsRenaming) return item;
        }
        return null;
    }

    private void OnWorkspaceSelected(long index)
    {
        if (_viewModel != null) _viewModel.SelectedWorkspaceIndex = (int)index;
    }

    private void OnSortSelected(long index)
    {
        if (_viewModel != null) _viewModel.SelectedSortIndex = (int)index;
    }

    private static void ExecuteIfAllowed(ICommand? command)
    {
        if (command?.CanExecute(null) == true)
        {
            command.Execute(null);
        }
    }

    private Button CreateWiredButton(string text, Action onPressed)
    {
        var btn = new Button { Text = text, FocusMode = FocusModeEnum.None };
        btn.SetAppFontSize(12);
        btn.Pressed += onPressed;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(btn)) btn.Pressed -= onPressed; });
        _uiTeardowns.Add(GodotVfxHelper.AttachButtonJuice(btn));
        return btn;
    }

    private static HBoxContainer CreateRowLayout()
    {
        var row = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", 8);
        return row;
    }

    private static Control Column(Label label, float width, bool expand = false)
    {
        label.CustomMinimumSize = new Vector2(width, 0);
        label.SizeFlagsHorizontal = expand ? SizeFlags.ExpandFill : SizeFlags.Fill;
        label.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        label.ClipText = true;
        label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        return label;
    }

    private static Control Spacer(float width) => new Control { CustomMinimumSize = new Vector2(width, 0), MouseFilter = MouseFilterEnum.Ignore };

    private static Label SecondaryLabel(string text, Color color)
    {
        var label = CreateLabel(text, 12);
        label.AddThemeColorOverride("font_color", color);
        return label;
    }

    private static Label CreateLabel(string text, int fontSize)
    {
        var label = new Label { Text = text };
        label.SetAppFontSize(fontSize);
        return label;
    }
}
