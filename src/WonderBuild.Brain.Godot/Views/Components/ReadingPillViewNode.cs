using System.ComponentModel;
using System.Windows.Input;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// Floating reading pill for the narrator, mirroring the WPF ReadingPill: shown only while something is read,
/// with Pause/Resume (when the voice can pause), Stop and Collapse; collapsed it is a small round button.
/// The node is a click-through overlay that tracks the workspace's rectangle and keeps the pill in its
/// bottom-left corner; only the pill (or the collapsed button) catches the mouse.
/// </summary>
public partial class ReadingPillViewNode : Control
{
    private const float MarginLeft = 16.0f;
    private const float MarginBottom = 26.0f;
    private const float PillHeight = 28.0f;
    private const float ButtonSize = 22.0f;
    private const int PillRadius = 14;
    private const int PillIconSize = 14;

    private ReadingPillViewModel? _viewModel;
    private Control? _workspace;

    private PanelContainer _pill = null!;
    private Label _statusLabel = null!;
    private TextureRect _pausedIcon = null!;
    private Button _pauseBtn = null!;
    private Button _stopBtn = null!;
    private Button _collapseBtn = null!;
    private Button _collapsedBtn = null!;

    public ReadingPillViewNode()
    {
        Name = "ReadingPill";
        MouseFilter = MouseFilterEnum.Ignore;
        Visible = false;
        BuildUi();
    }

    /// <summary>Follows <paramref name="workspace"/>'s rectangle (and visibility) so the pill sits over its bottom-left corner.</summary>
    public void TrackWorkspace(Control workspace)
    {
        DetachWorkspace();
        _workspace = workspace;
        _workspace.ItemRectChanged += SyncToWorkspace;
        _workspace.VisibilityChanged += SyncVisibility;
        SyncToWorkspace();
    }

    public void Bind(ReadingPillViewModel viewModel)
    {
        Unbind();
        _viewModel = viewModel;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        SyncState();
    }

    public void Unbind()
    {
        if (_viewModel != null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel = null;
        }

        SyncVisibility();
    }

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.TopLeft);
        Resized += LayoutPill;
        SyncToWorkspace();
    }

    public override void _ExitTree()
    {
        Unbind();
        DetachWorkspace();
        base._ExitTree();
    }

    private void BuildUi()
    {
        _pill = new PanelContainer
        {
            Name = "Pill",
            MouseFilter = MouseFilterEnum.Stop,
            CustomMinimumSize = new Vector2(0, PillHeight)
        };
        AddChild(_pill);

        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center, MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 4);
        _pill.AddChild(row);

        _pausedIcon = LineIconTextures.Rect(LineIcons.Pause, WpfColors.TextMuted, 12);
        _pausedIcon.Visible = false;
        row.AddChild(_pausedIcon);

        _statusLabel = new Label
        {
            VerticalAlignment = VerticalAlignment.Center,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _statusLabel.AddThemeFontOverride("font", GodotFonts.SemiBold);
        _statusLabel.SetAppFontSize(11);
        row.AddChild(_statusLabel);

        _pauseBtn = CreatePillButton("Pause reading").WithAutomationId("ReadingPill.Pause");
        _pauseBtn.Pressed += () => Run(_viewModel?.TogglePauseCommand);
        row.AddChild(_pauseBtn);

        _stopBtn = CreatePillButton("Stop reading").WithAutomationId("ReadingPill.Stop");
        _stopBtn.Pressed += () => Run(_viewModel?.StopReadingCommand);
        row.AddChild(_stopBtn);

        _collapseBtn = CreatePillButton("Collapse").WithAutomationId("ReadingPill.Collapse");
        _collapseBtn.Pressed += () => Run(_viewModel?.ToggleExpandedCommand);
        row.AddChild(_collapseBtn);

        _collapsedBtn = new Button
        {
            Name = "CollapsedPill",
            TooltipText = "Reading aloud: click for Pause / Stop",
            IconAlignment = HorizontalAlignment.Center,
            CustomMinimumSize = new Vector2(PillHeight, PillHeight),
            FocusMode = FocusModeEnum.None,
            MouseFilter = MouseFilterEnum.Stop
        };
        _collapsedBtn.SetAppFontSize(12);
        _collapsedBtn.Pressed += () => Run(_viewModel?.ToggleExpandedCommand);
        AddChild(_collapsedBtn.WithAutomationId("ReadingPill.Expand"));

        ApplyTheme();

        _pill.MinimumSizeChanged += LayoutPill;
        _collapsedBtn.MinimumSizeChanged += LayoutPill;
    }

    public void ApplyTheme()
    {
        var bg = new Color(WpfColors.ControlDarkBackground, 0.95f);
        var border = new Color(WpfColors.AccentPrimary, 0.6f);
        _pill.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(bg, border, PillRadius, 8, 0));

        ApplyPillButtonTheme(_pauseBtn, WpfColors.BorderSubtle, WpfColors.TextPrimary);
        ApplyPillButtonTheme(_stopBtn, WpfColors.DangerButtonHover, WpfColors.AccentDanger);
        ApplyPillButtonTheme(_collapseBtn, WpfColors.BorderSubtle, WpfColors.TextPrimary);

        // Icons after the button colours: SetButtonIcon copies them into the icon colours. All at one size.
        LineIconTextures.SetButtonIcon(_pauseBtn, LineIcons.Pause, PillIconSize);
        LineIconTextures.SetButtonIcon(_stopBtn, LineIcons.Stop, PillIconSize);
        LineIconTextures.SetButtonIcon(_collapseBtn, LineIcons.ChevronLeft, PillIconSize);
        _pausedIcon.SelfModulate = WpfColors.TextMuted;

        var collapsedNormal = GodotStyleFactory.CreateBox(bg, border, PillRadius, 0, 0);
        var collapsedHover = GodotStyleFactory.CreateBox(WpfColors.BorderSubtle, border, PillRadius, 0, 0);
        GodotStyleFactory.ApplyButtonStates(_collapsedBtn, collapsedNormal, collapsedHover, collapsedHover, collapsedNormal,
            WpfColors.TextPrimary, WpfColors.TextPrimary, WpfColors.TextPrimary);

        SyncState();
    }

    private static Button CreatePillButton(string tooltip)
    {
        var button = new Button
        {
            TooltipText = tooltip,
            IconAlignment = HorizontalAlignment.Center,
            CustomMinimumSize = new Vector2(ButtonSize, ButtonSize),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            FocusMode = FocusModeEnum.None,
            MouseFilter = MouseFilterEnum.Stop
        };
        return button;
    }

    private static void ApplyPillButtonTheme(Button button, Color hoverBg, Color hoverFg)
    {
        var normal = GodotStyleFactory.CreateBox(Colors.Transparent, Colors.Transparent, 4, 0, 0, 0);
        var hover = GodotStyleFactory.CreateBox(hoverBg, Colors.Transparent, 4, 0, 0, 0);
        GodotStyleFactory.ApplyButtonStates(button, normal, hover, hover, normal, WpfColors.TextPrimary, hoverFg, WpfColors.TextPrimary);
    }

    private static void Run(ICommand? command)
    {
        if (command != null && command.CanExecute(null)) command.Execute(null);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e) => SyncState();

    private void SyncState()
    {
        if (_viewModel == null) return;

        bool paused = _viewModel.IsPaused;
        _statusLabel.Text = paused ? "Paused" : SymbolGlyphs.Read + " Reading…";
        _pausedIcon.Visible = paused;
        _statusLabel.AddThemeColorOverride("font_color", paused ? WpfColors.TextMuted : WpfColors.AccentLight);

        _pauseBtn.Visible = _viewModel.CanPause;
        LineIconTextures.SetButtonIcon(_pauseBtn, paused ? LineIcons.Play : LineIcons.Pause, PillIconSize);
        _pauseBtn.TooltipText = paused ? "Resume reading" : "Pause reading";

        // Paused shows the pause icon, reading the lyre, both in the button's text colours.
        LineIconTextures.SetButtonIcon(_collapsedBtn, paused ? LineIcons.Pause : LineIcons.Lyre);

        _pill.Visible = _viewModel.IsExpanded;
        _collapsedBtn.Visible = !_viewModel.IsExpanded;

        SyncVisibility();
        LayoutPill();
    }

    private void SyncVisibility()
    {
        Visible = _viewModel?.IsReading == true && (_workspace == null || _workspace.IsVisibleInTree());
    }

    private void SyncToWorkspace()
    {
        if (_workspace == null || !IsInsideTree() || !_workspace.IsInsideTree()) return;

        GlobalPosition = _workspace.GlobalPosition;
        Size = _workspace.Size;
        SyncVisibility();
        LayoutPill();
    }

    private void LayoutPill()
    {
        Place(_pill);
        Place(_collapsedBtn);
    }

    private void Place(Control control)
    {
        Vector2 size = control.GetCombinedMinimumSize();
        control.Size = size;
        control.Position = new Vector2(MarginLeft, Size.Y - MarginBottom - size.Y);
    }

    private void DetachWorkspace()
    {
        if (_workspace == null) return;
        _workspace.ItemRectChanged -= SyncToWorkspace;
        _workspace.VisibilityChanged -= SyncVisibility;
        _workspace = null;
    }
}
