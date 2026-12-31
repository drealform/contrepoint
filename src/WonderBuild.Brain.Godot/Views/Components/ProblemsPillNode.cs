using System.ComponentModel;
using Godot;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// The errors pill of the prompt's bottom row, mirroring the WPF one: a copy segment (red dot, "Errors", count) and a
/// "Warns" toggle, then ↻ where the editor can restart its language server, shown only while the view model has something to copy (Ctrl+Shift+E goes through the intent router);
/// then the language-index warning, shown while the editor has not loaded every project. Each part shows on its own.
/// </summary>
public partial class ProblemsPillNode : HBoxContainer
{
    private ProblemsPillViewModel? _viewModel;
    private readonly PanelContainer _pill;
    private readonly PanelContainer _indexBadge;
    private readonly Label _indexIcon;
    private readonly Label _indexText;
    private readonly Button _copyBtn;
    private readonly HBoxContainer _content;
    private readonly Label _dot;
    private readonly Label _caption;
    private readonly Label _count;
    private readonly WarnsToggle _warnsToggle;
    private readonly VSeparator _restartDivider;
    private readonly Button _restartBtn;
    private bool _signalsWired;

    public ProblemsPillNode()
    {
        Name = "ProblemsPill";
        Visible = false;
        SizeFlagsVertical = SizeFlags.ShrinkCenter;
        AddThemeConstantOverride("separation", 6);

        _pill = new PanelContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter, CustomMinimumSize = new Vector2(0, 26), Visible = false };
        AddChild(_pill);
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 0);
        _pill.AddChild(row);

        _copyBtn = new Button
        {
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = new Vector2(0, 24),
            MouseDefaultCursorShape = CursorShape.PointingHand
        };
        _content = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.Center };
        _content.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _content.OffsetLeft = 8;
        _content.OffsetRight = -7;
        _content.AddThemeConstantOverride("separation", 5);
        _dot = CreateLabel("●", 8);
        _caption = CreateLabel("Errors", 11);
        _count = CreateLabel("0", 11);
        _count.AddThemeFontOverride("font", GodotFonts.MonoBold);
        _content.AddChild(_dot);
        _content.AddChild(_caption);
        _content.AddChild(_count);
        _copyBtn.AddChild(_content);
        row.AddChild(_copyBtn);

        row.AddChild(CreateDivider());

        _warnsToggle = new WarnsToggle();
        row.AddChild(_warnsToggle);

        _restartDivider = CreateDivider();
        row.AddChild(_restartDivider);
        _restartBtn = new Button
        {
            Name = "RestartLanguageServer",
            Text = "↻",
            TooltipText = ProblemsPillViewModel.RestartToolTip,
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = new Vector2(26, 24),
            MouseDefaultCursorShape = CursorShape.PointingHand
        };
        _restartBtn.SetAppFontSize(13);
        row.AddChild(_restartBtn);

        _indexBadge = new PanelContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter, CustomMinimumSize = new Vector2(0, 26), Visible = false };
        var badgeRow = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        badgeRow.AddThemeConstantOverride("separation", 6);
        _indexIcon = CreateLabel("\u26A0", 11);
        _indexText = CreateLabel(string.Empty, 11);
        badgeRow.AddChild(_indexIcon);
        badgeRow.AddChild(_indexText);
        _indexBadge.AddChild(badgeRow);
        AddChild(_indexBadge);

        ApplyTheme();
    }

    public void Bind(ProblemsPillViewModel viewModel)
    {
        Unbind();
        _viewModel = viewModel;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.RestartLanguageServerCommand.CanExecuteChanged += OnCanRestartChanged;
        Sync();
    }

    public void Unbind()
    {
        if (_viewModel != null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.RestartLanguageServerCommand.CanExecuteChanged -= OnCanRestartChanged;
            _viewModel = null;
        }

        Visible = false;
    }

    public void ApplyTheme()
    {
        _pill.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(WpfColors.ControlDarkBackground, WpfColors.BorderMuted, 4, 0, 0));
        ApplyIndexBadgeStyle();
        GodotStyleFactory.ApplyWpfButton(_copyBtn, WpfButtonKind.PillSegment, 0);
        GodotStyleFactory.ApplyWpfButton(_restartBtn, WpfButtonKind.PillSegment, 0);
        _dot.AddThemeColorOverride("font_color", WpfColors.AccentDanger);
        _caption.AddThemeColorOverride("font_color", WpfColors.TextPrimary);
        _count.AddThemeColorOverride("font_color", WpfColors.AccentDanger);
        _warnsToggle.ApplyTheme();
    }

    public override void _EnterTree()
    {
        base._EnterTree();
        if (_signalsWired) return;
        _content.MinimumSizeChanged += OnContentMinimumSizeChanged;
        _copyBtn.Pressed += OnCopyPressed;
        _warnsToggle.Toggled += OnWarnsToggled;
        _restartBtn.Pressed += OnRestartPressed;
        _signalsWired = true;
        OnContentMinimumSizeChanged();
    }

    public override void _ExitTree()
    {
        if (_signalsWired)
        {
            _content.MinimumSizeChanged -= OnContentMinimumSizeChanged;
            _copyBtn.Pressed -= OnCopyPressed;
            _warnsToggle.Toggled -= OnWarnsToggled;
            _restartBtn.Pressed -= OnRestartPressed;
            _signalsWired = false;
        }
        Unbind();
        base._ExitTree();
    }

    private void OnContentMinimumSizeChanged() =>
        _copyBtn.CustomMinimumSize = new Vector2(_content.GetCombinedMinimumSize().X + 15, 24);

    private void OnCopyPressed()
    {
        if (_viewModel?.CopyToPromptCommand.CanExecute(null) == true) _viewModel.CopyToPromptCommand.Execute(null);
    }

    private void OnRestartPressed()
    {
        if (_viewModel?.RestartLanguageServerCommand.CanExecute(null) == true) _viewModel.RestartLanguageServerCommand.Execute(null);
    }

    private void OnWarnsToggled(bool pressed)
    {
        if (_viewModel != null && _viewModel.IncludeWarnings != pressed) _viewModel.IncludeWarnings = pressed;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e) => Sync();

    private void OnCanRestartChanged(object? sender, EventArgs e) => SyncRestart();

    private void SyncRestart() => _restartBtn.Disabled = _viewModel?.RestartLanguageServerCommand.CanExecute(null) != true;

    /// <summary>A warning (amber, ⚠) while many projects are missing; a neutral note (gray, ℹ) when only a few are.</summary>
    private void ApplyIndexBadgeStyle()
    {
        bool minor = _viewModel?.IsIndexWarningMinor == true;
        Color accent = minor ? WpfColors.BorderMuted : WpfColors.AccentWarning;
        var badgeBox = GodotStyleFactory.CreateBox(WpfColors.ControlDarkBackground, accent, 4, 0, 0);
        badgeBox.ContentMarginLeft = 8;
        badgeBox.ContentMarginRight = 8;
        _indexBadge.AddThemeStyleboxOverride("panel", badgeBox);
        _indexIcon.Text = minor ? "\u2139" : "\u26A0";
        _indexIcon.AddThemeColorOverride("font_color", minor ? WpfColors.TextMuted : WpfColors.AccentWarning);
        _indexText.AddThemeColorOverride("font_color", minor ? WpfColors.TextSecondary : WpfColors.TextPrimary);
    }

    private void Sync()
    {
        if (_viewModel == null) return;
        _pill.Visible = _viewModel.IsVisible;
        _indexBadge.Visible = _viewModel.HasIndexWarning;
        _indexText.Text = _viewModel.IndexWarningText;
        _indexBadge.TooltipText = _viewModel.IndexWarningToolTip;
        ApplyIndexBadgeStyle();
        Visible = _pill.Visible || _indexBadge.Visible;
        _count.Text = _viewModel.ErrorCount.ToString();
        _copyBtn.TooltipText = _viewModel.ToolTipText;
        _warnsToggle.SetPressedNoSignal(_viewModel.IncludeWarnings);
        _warnsToggle.TooltipText = $"Also copy warnings ({_viewModel.WarningCount} in the Problems list)";
        _restartDivider.Visible = _restartBtn.Visible = _viewModel.CanRestartLanguageServer;
        SyncRestart();
        OnContentMinimumSizeChanged();
    }

    private static VSeparator CreateDivider()
    {
        var divider = new VSeparator { MouseFilter = MouseFilterEnum.Ignore };
        divider.AddThemeConstantOverride("separation", 1);
        return divider;
    }

    private static Label CreateLabel(string text, int fontSize)
    {
        var label = new Label { Text = text, VerticalAlignment = VerticalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore };
        label.SetAppFontSize(fontSize);
        return label;
    }

    /// <summary>"Warns" with a 10px rounded box drawn left of the text; amber with a tick when on.</summary>
    private sealed partial class WarnsToggle : Button
    {
        private const float BoxSize = 10f;
        private const float PadLeft = 7f;
        private readonly Vector2[] _tick = new Vector2[3];
        private StyleBoxFlat _offBox = null!;
        private StyleBoxFlat _hoverBox = null!;
        private StyleBoxFlat _onBox = null!;
        private bool _hoverWired;

        public WarnsToggle()
        {
            Name = "WarnsToggle";
            Text = "Warns";
            ToggleMode = true;
            FocusMode = FocusModeEnum.None;
            MouseDefaultCursorShape = CursorShape.PointingHand;
            this.SetAppFontSize(11);
            var pad = new StyleBoxEmpty { ContentMarginLeft = PadLeft + BoxSize + 5, ContentMarginRight = 8 };
            foreach (string state in new[] { "normal", "hover", "pressed", "hover_pressed", "disabled", "focus" })
            {
                AddThemeStyleboxOverride(state, pad);
            }
            ApplyTheme();
        }

        public override void _EnterTree()
        {
            base._EnterTree();
            if (_hoverWired) return;
            MouseEntered += QueueRedraw;
            MouseExited += QueueRedraw;
            _hoverWired = true;
        }

        public override void _ExitTree()
        {
            if (_hoverWired)
            {
                MouseEntered -= QueueRedraw;
                MouseExited -= QueueRedraw;
                _hoverWired = false;
            }
            base._ExitTree();
        }

        public void ApplyTheme()
        {
            _offBox = GodotStyleFactory.CreateBox(Colors.Transparent, WpfColors.BorderMuted, 3, 0, 0);
            _hoverBox = GodotStyleFactory.CreateBox(Colors.Transparent, WpfColors.AccentWarning, 3, 0, 0);
            _onBox = GodotStyleFactory.CreateBox(WpfColors.AccentWarning, WpfColors.AccentWarning, 3, 0, 0);
            ApplyTextColor();
            QueueRedraw();
        }

        public override void _Toggled(bool toggledOn)
        {
            ApplyTextColor();
            QueueRedraw();
        }

        public override void _Draw()
        {
            var rect = new Rect2(PadLeft, (Size.Y - BoxSize) / 2f, BoxSize, BoxSize);
            DrawStyleBox(ButtonPressed ? _onBox : IsHovered() ? _hoverBox : _offBox, rect);
            if (!ButtonPressed) return;

            Vector2 o = rect.Position;
            _tick[0] = o + new Vector2(2.2f, 5.2f);
            _tick[1] = o + new Vector2(4.2f, 7.2f);
            _tick[2] = o + new Vector2(7.9f, 3.0f);
            DrawPolyline(_tick, WpfColors.ControlDarkBackground, 1.6f, true);
        }

        private void ApplyTextColor()
        {
            Color fg = ButtonPressed ? WpfColors.AccentWarning : WpfColors.TextMuted;
            Color hover = ButtonPressed ? WpfColors.AccentWarning : WpfColors.TextBright;
            AddThemeColorOverride("font_color", fg);
            AddThemeColorOverride("font_pressed_color", fg);
            AddThemeColorOverride("font_hover_color", hover);
            AddThemeColorOverride("font_hover_pressed_color", hover);
            AddThemeColorOverride("font_focus_color", fg);
        }
    }
}
