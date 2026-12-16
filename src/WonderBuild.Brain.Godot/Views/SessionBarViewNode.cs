using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Input;
using Godot;
using Serilog;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Brain.Godot.Views.Components;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Godot top header bar for Kairos Session Management, workspace indicator, inline session rename,
/// and workspace filtering. Implements strict lifecycle event symmetry.
/// </summary>
public partial class SessionBarViewNode : PanelContainer
{

    private const int SessionMenuRenameId = 1;
    private const int SessionMenuDeleteId = 2;
    private const int SessionMenuWorkspaceFilterId = 3;
    private const int SessionMenuManageId = 4;
    private const int ToolsMenuQuickAskId = 1;
    private const int ToolsMenuCommitId = 2;
    private const int ToolsMenuCompactJournalId = 3;
    private const int ToolsMenuPushId = 4;
    private const int AppIconMipBaseSize = 96;

    // The coloured session buttons: (background, border, text) for the dark themes and for the light one.
    private static readonly (string Bg, string Border, string Text) CommitDark = ("#1E4620", "#4EC9B0", "#A5D6A7"), CommitLight = ("#DCFCE7", "#16A34A", "#166534");
    private static readonly (string Bg, string Border, string Text) CancelDark = ("#3A2323", "#E06C75", "#FFB4BA"), CancelLight = ("#FEE2E2", "#DC2626", "#991B1B");
    private static readonly (string Bg, string Border, string Text) NewDark = ("#1C2D42", "#38BDF8", "#E6EDF3"), NewLight = ("#E0F2FE", "#0284C7", "#075985");

    private readonly BoundControls _headerCommands = new();
    private readonly List<Action> _vfxTeardowns = new();
    private SessionHistoryViewModel? _viewModel;
    private ICommand? _openQuickAskCommand;
    private ICommand? _commitAllChangesCommand;
    private ICommand? _pushChangesCommand;
    private ICommand? _compactJournalCommand;
    private PopupMenu? _sessionMenuPopup;
    private PopupMenu? _toolsMenuPopup;
    private bool _suppressSelectionCallback;
    private bool _wasRenaming;
    private bool _isPinned;
    private PinGlyph? _pinGlyph;
    private string? _lastWorkspaceName;

    [Export] private PanelContainer _workspaceBadgePanel = null!;
    [Export] private TextureRect _workspaceGlyph = null!;
    [Export] private Label _workspaceBadgeLabel = null!;
    [Export] private Label _sessionTitleLabel = null!;
    [Export] private OptionButton _sessionOptionButton = null!;
    [Export] private HBoxContainer _renameContainer = null!;
    [Export] private LineEdit _renameLineEdit = null!;
    [Export] private Button _commitRenameButton = null!;
    [Export] private Button _cancelRenameButton = null!;
    [Export] private Button _newSessionButton = null!;
    [Export] private MenuButton _sessionMenuButton = null!;
    [Export] private MenuButton _toolsMenuButton = null!;
    [Export] private Button _settingsButton = null!;
    [Export] private VSeparator _separator = null!;
    [Export] private Button _pinButton = null!;
    [Export] private SessionWindowControlsNode _windowControls = null!;

    public override void _Ready()
    {
        ValidateAndWireExportedNodes();
    }

    public void Bind(SessionHistoryViewModel viewModel, ICommand openQuickAsk, ICommand openSettings, ICommand? compactJournal = null)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(openQuickAsk);
        ArgumentNullException.ThrowIfNull(openSettings);
        Unbind();

        _headerCommands.BindCommand(_settingsButton, openSettings);
        _openQuickAskCommand = openQuickAsk;
        _commitAllChangesCommand = viewModel.CommitAllChangesCommand;
        _pushChangesCommand = viewModel.PushChangesCommand;
        _openQuickAskCommand.CanExecuteChanged += OnToolsCommandCanExecuteChanged;
        _commitAllChangesCommand.CanExecuteChanged += OnToolsCommandCanExecuteChanged;
        _pushChangesCommand.CanExecuteChanged += OnToolsCommandCanExecuteChanged;
        _compactJournalCommand = compactJournal;
        if (_compactJournalCommand != null) _compactJournalCommand.CanExecuteChanged += OnToolsCommandCanExecuteChanged;
        _toolsMenuButton.Disabled = false;

        _viewModel = viewModel;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.AvailableSessions.CollectionChanged += OnAvailableSessionsChanged;

        RefreshAll();
    }

    public void Unbind()
    {
        _headerCommands.Clear();
        if (_openQuickAskCommand != null)
        {
            _openQuickAskCommand.CanExecuteChanged -= OnToolsCommandCanExecuteChanged;
            _openQuickAskCommand = null;
        }
        if (_commitAllChangesCommand != null)
        {
            _commitAllChangesCommand.CanExecuteChanged -= OnToolsCommandCanExecuteChanged;
            _commitAllChangesCommand = null;
        }
        if (_pushChangesCommand != null)
        {
            _pushChangesCommand.CanExecuteChanged -= OnToolsCommandCanExecuteChanged;
            _pushChangesCommand = null;
        }
        if (_compactJournalCommand != null)
        {
            _compactJournalCommand.CanExecuteChanged -= OnToolsCommandCanExecuteChanged;
            _compactJournalCommand = null;
        }
        if (_toolsMenuButton != null)
        {
            _toolsMenuButton.Disabled = true;
        }
        if (_viewModel != null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.AvailableSessions.CollectionChanged -= OnAvailableSessionsChanged;
            _viewModel = null;
        }

        RefreshToolsMenuState();
        RefreshSessionMenuState();
    }

    public override void _ExitTree()
    {
        Unbind();
        TeardownUiEvents();
        base._ExitTree();
    }

    private void ValidateAndWireExportedNodes()
    {
        ArgumentNullException.ThrowIfNull(_workspaceBadgePanel);
        ArgumentNullException.ThrowIfNull(_workspaceGlyph);
        ArgumentNullException.ThrowIfNull(_workspaceBadgeLabel);
        ArgumentNullException.ThrowIfNull(_sessionTitleLabel);
        ArgumentNullException.ThrowIfNull(_sessionOptionButton);
        ArgumentNullException.ThrowIfNull(_renameContainer);
        ArgumentNullException.ThrowIfNull(_renameLineEdit);
        ArgumentNullException.ThrowIfNull(_commitRenameButton);
        ArgumentNullException.ThrowIfNull(_cancelRenameButton);
        ArgumentNullException.ThrowIfNull(_newSessionButton);
        ArgumentNullException.ThrowIfNull(_sessionMenuButton);
        ArgumentNullException.ThrowIfNull(_toolsMenuButton);
        ArgumentNullException.ThrowIfNull(_pinButton);
        ArgumentNullException.ThrowIfNull(_settingsButton);
        ArgumentNullException.ThrowIfNull(_separator);
        ArgumentNullException.ThrowIfNull(_windowControls);

        _sessionMenuButton.FocusMode = FocusModeEnum.None;
        _toolsMenuButton.FocusMode = FocusModeEnum.None;
        _settingsButton.FocusMode = FocusModeEnum.None;
        _pinButton.FocusMode = FocusModeEnum.None;

        _sessionOptionButton.ItemSelected += OnSessionOptionSelected;
        _renameLineEdit.TextChanged += OnRenameTextChanged;
        _renameLineEdit.TextSubmitted += OnRenameTextSubmitted;
        _renameLineEdit.GuiInput += OnRenameGuiInput;

        WireButton(_commitRenameButton, OnCommitRenamePressed);
        WireButton(_cancelRenameButton, OnCancelRenamePressed);
        WireButton(_newSessionButton, OnNewSessionPressed);
        WireSessionMenu();
        WireToolsMenu();

        _pinButton.Text = string.Empty;
        _pinGlyph = new PinGlyph { Name = "PinGlyph" };
        _pinButton.AddChild(_pinGlyph);
        _pinButton.Toggled += OnPinToggled;
        _vfxTeardowns.Add(GodotVfxHelper.AttachButtonJuice(_pinButton));

        ApplyTheme();
        EnsureAppIconTexture();
        _vfxTeardowns.Add(GodotVfxHelper.AttachButtonJuice(_settingsButton));

        _workspaceBadgePanel.CustomMinimumSize = new Vector2(36, 0);
        _sessionOptionButton.CustomMinimumSize = new Vector2(64, 24);
        if (_workspaceBadgePanel.GetParent() is HBoxContainer row)
        {
            if (row.GetNodeOrNull<Control>("Spacer") is { } spacer)
            {
                spacer.CustomMinimumSize = Vector2.Zero;
            }
            int start = _workspaceBadgePanel.GetIndex();
            int end = _toolsMenuButton.GetIndex();
            if (end > start)
            {
                ClipHorizontalContainer.WrapRowSlice(row, start, end - start, "SessionLeftClip");
            }
        }
    }

    /// <summary>
    /// Ensures the top-left app icon is loaded (falling back to the PNG on disk when running from source before import)
    /// and downscaled with Lanczos + mipmaps so it renders smoothly at 24x24 instead of aliasing.
    /// </summary>
    private void EnsureAppIconTexture()
    {
        var iconRect = GetNodeOrNull<TextureRect>("Row/AppIconPanel/AppIcon");
        if (iconRect == null) return;

        Image? image = iconRect.Texture?.GetImage();
        if (image == null || image.IsEmpty())
        {
            string path = ProjectSettings.GlobalizePath("res://Assets/wb-icon.png");
            if (!System.IO.File.Exists(path)) return;
            image = Image.LoadFromFile(path);
        }

        if (image == null || image.IsEmpty()) return;

        if (image.IsCompressed())
        {
            image.Decompress();
        }

        if (image.GetWidth() > AppIconMipBaseSize || image.GetHeight() > AppIconMipBaseSize)
        {
            image.Resize(AppIconMipBaseSize, AppIconMipBaseSize, Image.Interpolation.Lanczos);
        }

        image.GenerateMipmaps();
        iconRect.Texture = ImageTexture.CreateFromImage(image);
        iconRect.TextureFilter = TextureFilterEnum.LinearWithMipmapsAnisotropic;
    }

    private void WireSessionMenu()
    {
        _sessionMenuPopup = _sessionMenuButton.GetPopup()
            ?? throw new InvalidOperationException("SessionMenuButton has no PopupMenu.");
        _sessionMenuPopup.Clear();
        _sessionMenuPopup.HideOnCheckableItemSelection = false;

        AddMenuItem(_sessionMenuPopup, "✎  Rename session", SessionMenuRenameId, "RenameSession", "Rename the active session");
        AddMenuItem(_sessionMenuPopup, "✕  Delete session", SessionMenuDeleteId, "DeleteSession", "Delete current session and its history");
        AddMenuItem(_sessionMenuPopup, "☰  Manage sessions…", SessionMenuManageId, "ManageSessions", "List every session, sort them and delete several at once");
        _sessionMenuPopup.AddSeparator();
        _sessionMenuPopup.AddCheckItem("Only current workspace", SessionMenuWorkspaceFilterId);
        int filterIndex = _sessionMenuPopup.GetItemIndex(SessionMenuWorkspaceFilterId);
        _sessionMenuPopup.SetItemMetadata(filterIndex, "WorkspaceFilter");
        _sessionMenuPopup.SetItemTooltip(filterIndex, "When checked, only sessions belonging to the active IDE workspace are listed.");

        _sessionMenuPopup.AboutToPopup += RefreshSessionMenuState;
        _sessionMenuPopup.IdPressed += OnSessionMenuIdPressed;
        _vfxTeardowns.Add(GodotVfxHelper.AttachButtonJuice(_sessionMenuButton));
    }

    private void WireToolsMenu()
    {
        _toolsMenuPopup = _toolsMenuButton.GetPopup()
            ?? throw new InvalidOperationException("ToolsMenuButton has no PopupMenu.");
        _toolsMenuPopup.Clear();

        AddMenuItem(_toolsMenuPopup, "?  Quick Ask  (Ctrl+Shift+Q)", ToolsMenuQuickAskId, "OpenQuickAsk", "Quick Ask: a question on the side, not saved (Ctrl+Shift+Q)");
        AddMenuItem(_toolsMenuPopup, "◆  Commit All Changes…", ToolsMenuCommitId, "CommitWorkspaceChanges", "Commit every change in the workspace folder to the current branch");
        AddMenuItem(_toolsMenuPopup, "↑  Git Push…", ToolsMenuPushId, "PushWorkspaceChanges", "Push committed changes on the current branch to its upstream remote");
        AddMenuItem(_toolsMenuPopup, "≡  Compact Journal…", ToolsMenuCompactJournalId, "HeaderCompactJournal",
            "Summarise this session's earlier runs into a short journal summary for later prompts (asks first)");

        _toolsMenuPopup.AboutToPopup += RefreshToolsMenuState;
        _toolsMenuPopup.IdPressed += OnToolsMenuIdPressed;
        _vfxTeardowns.Add(GodotVfxHelper.AttachButtonJuice(_toolsMenuButton));
    }

    private static void AddMenuItem(PopupMenu popup, string label, int id, string automationId, string tooltip)
    {
        popup.AddItem(label, id);
        int index = popup.GetItemIndex(id);
        popup.SetItemMetadata(index, automationId);
        popup.SetItemTooltip(index, tooltip);
    }

    private void WireButton(Button btn, Action onPressed)
    {
        btn.Pressed += onPressed;
        _vfxTeardowns.Add(GodotVfxHelper.AttachButtonJuice(btn));
    }

    /// <summary>
    /// Colours the bar for the active theme (<see cref="WpfColors.CurrentTheme"/>): its own title-bar tone, a step off the
    /// shell surface, and theme-aware buttons and labels. Safe to call again on every theme change.
    /// </summary>
    /// <summary>Installs the window's frame (SessionWindowControlsNode.InstallWindowFrame).</summary>
    public void InstallWindowFrame() => _windowControls.InstallWindowFrame();

    /// <summary>The Windows native frame is on (SessionWindowControlsNode.HasNativeFrame).</summary>
    public bool HasNativeFrame => _windowControls.HasNativeFrame;

    public void ApplyTheme()
    {
        var brushes = StagingGraphBrushSet.Get(WpfColors.CurrentTheme);
        bool light = WpfColors.IsLightTheme;

        AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = brushes.TitleBarBackground,
            BorderColor = WpfColors.BorderMuted,
            BorderWidthBottom = 1,
            ContentMarginLeft = 12,
            ContentMarginRight = 12,
            ContentMarginTop = 6,
            ContentMarginBottom = 6
        });
        _workspaceBadgePanel.AddThemeStyleboxOverride("panel",
            GodotStyleFactory.CreateBadgeStyle(WpfColors.SurfaceBackground, WpfColors.BorderMuted, cornerRadius: 3, padX: 6, padY: 2));
        _workspaceGlyph.Texture = LineIconTextures.Get(LineIcons.ScrollCase);
        _workspaceGlyph.SelfModulate = WpfColors.AccentWarning;
        _workspaceBadgeLabel.AddThemeColorOverride("font_color", WpfColors.AccentLight);
        _sessionTitleLabel.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        ApplyRenameFieldStyle();

        ApplyColoredButton(_commitRenameButton, light ? CommitLight : CommitDark);
        ApplyColoredButton(_cancelRenameButton, light ? CancelLight : CancelDark);
        ApplyColoredButton(_newSessionButton, light ? NewLight : NewDark);
        GodotStyleFactory.ApplyWpfButton(_sessionOptionButton, WpfButtonKind.Secondary, 8, 2, cornerRadius: 4);
        if (_sessionOptionButton.GetPopup() is { } sessionDropdownPopup)
        {
            GodotStyleFactory.ApplyPopupMenuStyle(sessionDropdownPopup);
        }
        GodotStyleFactory.ApplyWpfButton(_sessionMenuButton, WpfButtonKind.Secondary, 0, 0, cornerRadius: 4, font: GodotFonts.Bold);
        GodotStyleFactory.ApplyWpfButton(_toolsMenuButton, WpfButtonKind.Secondary, 0, 0, cornerRadius: 4, font: GodotFonts.Bold);
        if (_sessionMenuPopup != null)
        {
            GodotStyleFactory.ApplyPopupMenuStyle(_sessionMenuPopup);
            _sessionMenuPopup.MinSize = new Vector2I(205, 0);
        }
        if (_toolsMenuPopup != null)
        {
            GodotStyleFactory.ApplyPopupMenuStyle(_toolsMenuPopup);
            _toolsMenuPopup.MinSize = new Vector2I(225, 0);
        }
        GodotStyleFactory.ApplyWpfButton(_settingsButton, WpfButtonKind.Secondary, 0, 0, cornerRadius: 4);
        LineIconTextures.SetButtonIcon(_settingsButton, LineIcons.Gear, maxWidth: 16);
        _separator.AddThemeStyleboxOverride("separator", new StyleBoxLine
        {
            Color = WpfColors.BorderDark,
            Thickness = 1,
            Vertical = true
        });
        ApplyPinStyle(_isPinned);
        _windowControls.ApplyTheme();
    }

    private static void ApplyColoredButton(Button btn, (string Bg, string Border, string Text) colors) =>
        GodotStyleFactory.ApplyButtonTheme(btn, GodotStyleFactory.ParseHex(colors.Bg), GodotStyleFactory.ParseHex(colors.Border),
            GodotStyleFactory.ParseHex(colors.Text), cornerRadius: 4, padX: 8, padY: 3);

    private void TeardownUiEvents()
    {
        for (int i = 0; i < _vfxTeardowns.Count; i++)
        {
            _vfxTeardowns[i].Invoke();
        }
        _vfxTeardowns.Clear();

        if (_sessionOptionButton != null) _sessionOptionButton.ItemSelected -= OnSessionOptionSelected;
        if (_renameLineEdit != null)
        {
            _renameLineEdit.TextChanged -= OnRenameTextChanged;
            _renameLineEdit.TextSubmitted -= OnRenameTextSubmitted;
            _renameLineEdit.GuiInput -= OnRenameGuiInput;
        }
        if (_commitRenameButton != null) _commitRenameButton.Pressed -= OnCommitRenamePressed;
        if (_cancelRenameButton != null) _cancelRenameButton.Pressed -= OnCancelRenamePressed;
        if (_newSessionButton != null) _newSessionButton.Pressed -= OnNewSessionPressed;
        if (_sessionMenuPopup != null)
        {
            _sessionMenuPopup.AboutToPopup -= RefreshSessionMenuState;
            _sessionMenuPopup.IdPressed -= OnSessionMenuIdPressed;
        }
        if (_toolsMenuPopup != null)
        {
            _toolsMenuPopup.AboutToPopup -= RefreshToolsMenuState;
            _toolsMenuPopup.IdPressed -= OnToolsMenuIdPressed;
        }
        if (_pinButton != null) _pinButton.Toggled -= OnPinToggled;
    }

    private void ApplyRenameFieldStyle()
    {
        var background = WpfColors.CanvasBackground;
        var border = WpfColors.AccentPrimary;
        var style = GodotStyleFactory.CreateBadgeStyle(background, border, cornerRadius: 2, padX: 4, padY: 0);
        _renameLineEdit.AddThemeStyleboxOverride("normal", style);
        _renameLineEdit.AddThemeStyleboxOverride("focus", GodotStyleFactory.CreateBadgeStyle(background, border.Lightened(0.2f), cornerRadius: 2, padX: 4, padY: 0));
        _renameLineEdit.AddThemeColorOverride("font_color", WpfColors.TextPrimary);
        _renameLineEdit.AddThemeColorOverride("caret_color", WpfColors.TextPrimary);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_viewModel == null || !IsInsideTree()) return;

        switch (e.PropertyName)
        {
            case nameof(SessionHistoryViewModel.SelectedSession):
            case nameof(SessionHistoryViewModel.AvailableSessions):
            case null:
            case "":
                RefreshAll();
                break;
            default:
                RefreshStates();
                break;
        }
    }

    private void OnAvailableSessionsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RefreshSessionsDropdown();
    }

    private void RefreshAll()
    {
        if (_viewModel == null || !IsInsideTree()) return;

        RefreshStates();
        RefreshSessionsDropdown();
    }

    private void RefreshStates()
    {
        if (_viewModel == null) return;

        RefreshWorkspaceBadge(_viewModel.WorkspaceName ?? "Standalone Workspace");

        bool isRenaming = _viewModel.IsRenamingSession;
        _sessionOptionButton.Visible = !isRenaming;
        _sessionOptionButton.Disabled = !_viewModel.CanSwitchSession;
        _renameContainer.Visible = isRenaming;
        _newSessionButton.Visible = !isRenaming;
        _sessionMenuButton.Visible = !isRenaming;

        if (isRenaming && _renameLineEdit.Text != _viewModel.EditingSessionTitle)
        {
            int caret = _renameLineEdit.CaretColumn;
            _renameLineEdit.Text = _viewModel.EditingSessionTitle ?? string.Empty;
            _renameLineEdit.CaretColumn = Math.Min(caret, _renameLineEdit.Text.Length);
        }

        if (isRenaming && !_wasRenaming)
        {
            Callable.From(FocusRenameField).CallDeferred();
        }
        _wasRenaming = isRenaming;

        _commitRenameButton.Disabled = !_viewModel.CanCommitRenameSession;
        _newSessionButton.Disabled = !_viewModel.CanCreateSession;
        RefreshSessionMenuState();
        RefreshToolsMenuState();
    }

    private void RefreshWorkspaceBadge(string workspaceName)
    {
        if (string.Equals(_lastWorkspaceName, workspaceName, StringComparison.Ordinal)) return;

        _lastWorkspaceName = workspaceName;
        _workspaceBadgeLabel.Text = workspaceName;
        _workspaceBadgeLabel.TooltipText = workspaceName;
    }

    private void FocusRenameField()
    {
        if (!IsInsideTree() || _viewModel?.IsRenamingSession != true) return;
        _renameLineEdit.GrabFocus();
        _renameLineEdit.SelectAll();
    }

    private void OnRenameGuiInput(InputEvent @event)
    {
        if (@event is InputEventKey { Pressed: true, Keycode: Key.Escape })
        {
            _renameLineEdit.AcceptEvent();
            OnCancelRenamePressed();
        }
    }

    private void RefreshSessionsDropdown()
    {
        if (_viewModel == null || !IsInsideTree()) return;

        _suppressSelectionCallback = true;
        try
        {
            _sessionOptionButton.Clear();
            int selectedIdx = -1;
            var sessions = _viewModel.AvailableSessions;

            for (int i = 0; i < sessions.Count; i++)
            {
                var session = sessions[i];
                string label = $"{session.Title} ({session.TaskCount})";
                _sessionOptionButton.AddItem(label, i);
                if (_viewModel.SelectedSession != null && session.Id == _viewModel.SelectedSession.Id)
                {
                    selectedIdx = i;
                }
            }

            if (selectedIdx >= 0)
            {
                _sessionOptionButton.Select(selectedIdx);
            }
            _sessionOptionButton.TooltipText = selectedIdx >= 0
                ? _sessionOptionButton.GetItemText(selectedIdx)
                : string.Empty;
        }
        finally
        {
            _suppressSelectionCallback = false;
        }
    }

    private void OnSessionOptionSelected(long index)
    {
        if (_suppressSelectionCallback || _viewModel == null) return;
        int idx = (int)index;
        if (idx >= 0 && idx < _viewModel.AvailableSessions.Count)
        {
            _viewModel.SelectedSession = _viewModel.AvailableSessions[idx];
        }
    }

    private void OnRenameTextChanged(string newText)
    {
        if (_viewModel == null) return;
        _viewModel.EditingSessionTitle = newText;
    }

    private void OnRenameTextSubmitted(string _)
    {
        OnCommitRenamePressed();
    }

    private void OnCommitRenamePressed()
    {
        if (_viewModel?.CommitRenameSessionCommand.CanExecute(null) == true)
        {
            _viewModel.CommitRenameSessionCommand.Execute(null);
        }
    }

    private void OnCancelRenamePressed()
    {
        if (_viewModel?.CancelRenameSessionCommand.CanExecute(null) == true)
        {
            _viewModel.CancelRenameSessionCommand.Execute(null);
        }
    }

    private void OnNewSessionPressed()
    {
        if (_viewModel?.CreateNewSessionCommand.CanExecute(null) == true)
        {
            _viewModel.CreateNewSessionCommand.Execute(null);
            GodotVfxHelper.SpawnParticleBurst(
                this,
                _newSessionButton.Position + (_newSessionButton.Size / 2.0f),
                GodotStyleFactory.ParseHex("#38BDF8"),
                GodotStyleFactory.ParseHex("#4EC9B0"),
                18,
                0.55f);
        }
    }

    private void RefreshSessionMenuState()
    {
        if (_sessionMenuPopup == null || !IsInstanceValid(_sessionMenuPopup)) return;

        SetMenuItemDisabled(_sessionMenuPopup, SessionMenuRenameId, _viewModel?.CanStartRenameSession != true);
        SetMenuItemDisabled(_sessionMenuPopup, SessionMenuDeleteId, _viewModel?.CanDeleteCurrentSession != true);
        SetMenuItemDisabled(_sessionMenuPopup, SessionMenuManageId, _viewModel?.CanManageSessions != true);
        SetMenuItemDisabled(_sessionMenuPopup, SessionMenuWorkspaceFilterId, _viewModel == null);

        int filterIndex = _sessionMenuPopup.GetItemIndex(SessionMenuWorkspaceFilterId);
        if (filterIndex >= 0)
        {
            _sessionMenuPopup.SetItemChecked(filterIndex, _viewModel?.FilterByWorkspace == true);
        }
    }

    private void RefreshToolsMenuState()
    {
        if (_toolsMenuPopup == null || !IsInstanceValid(_toolsMenuPopup)) return;

        SetMenuItemDisabled(_toolsMenuPopup, ToolsMenuQuickAskId, _openQuickAskCommand?.CanExecute(null) != true);
        SetMenuItemDisabled(_toolsMenuPopup, ToolsMenuCommitId, _commitAllChangesCommand?.CanExecute(null) != true);
        SetMenuItemDisabled(_toolsMenuPopup, ToolsMenuPushId, _pushChangesCommand?.CanExecute(null) != true);
        SetMenuItemDisabled(_toolsMenuPopup, ToolsMenuCompactJournalId, _compactJournalCommand?.CanExecute(null) != true);
    }

    private static void SetMenuItemDisabled(PopupMenu popup, int id, bool disabled)
    {
        int index = popup.GetItemIndex(id);
        if (index >= 0)
        {
            popup.SetItemDisabled(index, disabled);
        }
    }

    private void OnToolsCommandCanExecuteChanged(object? sender, EventArgs e)
    {
        RefreshToolsMenuState();
    }

    private void OnSessionMenuIdPressed(long id)
    {
        if (_viewModel == null) return;

        switch ((int)id)
        {
            case SessionMenuRenameId:
                if (_viewModel.StartRenameSessionCommand.CanExecute(null))
                {
                    _viewModel.StartRenameSessionCommand.Execute(null);
                }
                break;
            case SessionMenuDeleteId:
                if (_viewModel.DeleteCurrentSessionCommand.CanExecute(null))
                {
                    _viewModel.DeleteCurrentSessionCommand.Execute(null);
                }
                break;
            case SessionMenuManageId:
                if (_viewModel.ManageSessionsCommand.CanExecute(null))
                {
                    _viewModel.ManageSessionsCommand.Execute(null);
                }
                break;
            case SessionMenuWorkspaceFilterId:
                _viewModel.FilterByWorkspace = !_viewModel.FilterByWorkspace;
                RefreshSessionMenuState();
                break;
        }
    }

    private void OnToolsMenuIdPressed(long id)
    {
        ICommand? command = (int)id switch
        {
            ToolsMenuQuickAskId => _openQuickAskCommand,
            ToolsMenuCommitId => _commitAllChangesCommand,
            ToolsMenuPushId => _pushChangesCommand,
            ToolsMenuCompactJournalId => _compactJournalCommand,
            _ => null
        };

        if (command?.CanExecute(null) == true)
        {
            command.Execute(null);
        }
    }

    private void OnPinToggled(bool isPinned)
    {
        try
        {
            DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.AlwaysOnTop, isPinned);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "[SessionBar] Failed to set AlwaysOnTop flag.");
        }

        _isPinned = isPinned;
        ApplyPinStyle(isPinned);
    }

    private void ApplyPinStyle(bool isPinned)
    {
        if (_pinButton == null) return;
        _pinGlyph?.QueueRedraw();

        if (isPinned)
        {
            bool light = WpfColors.IsLightTheme;
            Color bg = GodotStyleFactory.ParseHex(light ? "#E0F2FE" : "#13273D");
            Color hoverBg = GodotStyleFactory.ParseHex(light ? "#BAE6FD" : "#1B3857");
            Color border = GodotStyleFactory.ParseHex(light ? "#0284C7" : "#00D2FF");
            Color hoverBorder = GodotStyleFactory.ParseHex(light ? "#0369A1" : "#38E1FF");
            Color shadow = light ? new Color(0.01f, 0.52f, 0.78f, 0.35f) : new Color(0f, 0.82f, 1f, 0.85f);
            Color hoverShadow = light ? new Color(0.01f, 0.41f, 0.63f, 0.50f) : new Color(0f, 0.9f, 1f, 1.0f);
            Color fg = GodotStyleFactory.ParseHex(light ? "#0369A1" : "#00F0FF");
            Color hoverFg = GodotStyleFactory.ParseHex(light ? "#0284C7" : "#66F5FF");

            var normal = new StyleBoxFlat
            {
                BgColor = bg,
                BorderColor = border,
                CornerRadiusTopLeft = 4,
                CornerRadiusTopRight = 4,
                CornerRadiusBottomLeft = 4,
                CornerRadiusBottomRight = 4,
                BorderWidthLeft = 1,
                BorderWidthTop = 1,
                BorderWidthRight = 1,
                BorderWidthBottom = 1,
                ShadowColor = shadow,
                ShadowSize = 8,
                ContentMarginLeft = 0,
                ContentMarginRight = 0,
                ContentMarginTop = 0,
                ContentMarginBottom = 0
            };

            var hover = new StyleBoxFlat
            {
                BgColor = hoverBg,
                BorderColor = hoverBorder,
                CornerRadiusTopLeft = 4,
                CornerRadiusTopRight = 4,
                CornerRadiusBottomLeft = 4,
                CornerRadiusBottomRight = 4,
                BorderWidthLeft = 1,
                BorderWidthTop = 1,
                BorderWidthRight = 1,
                BorderWidthBottom = 1,
                ShadowColor = hoverShadow,
                ShadowSize = 12,
                ContentMarginLeft = 0,
                ContentMarginRight = 0,
                ContentMarginTop = 0,
                ContentMarginBottom = 0
            };

            _pinButton.AddThemeStyleboxOverride("normal", normal);
            _pinButton.AddThemeStyleboxOverride("hover", hover);
            _pinButton.AddThemeStyleboxOverride("pressed", normal);
            _pinButton.AddThemeStyleboxOverride("hover_pressed", hover);
            _pinButton.AddThemeStyleboxOverride("focus", GodotStyleFactory.EmptyStyle);
            _pinButton.AddThemeColorOverride("font_color", fg);
            _pinButton.AddThemeColorOverride("font_hover_color", hoverFg);
            _pinButton.MouseDefaultCursorShape = CursorShape.PointingHand;
            _pinButton.TooltipText = "Unpin (Disable Always on Top)";
        }
        else
        {
            GodotStyleFactory.ApplyWpfButton(_pinButton, WpfButtonKind.Secondary, 0, 0, cornerRadius: 4);
            _pinButton.TooltipText = "Pin (Always on Top)";
        }
    }
}
