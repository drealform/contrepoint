using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows.Input;
using Godot;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Brain.Godot.Views.Components;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Diagnostics Console &amp; Raw Plan / Code Inspector for Godot.
/// Displays live token budget metrics, context usage, and auto-scrolling log output.
/// </summary>
public partial class DiagnosticsConsoleViewNode : VBoxContainer
{
    private const string DefaultContextColorHex = "#4EC9B0";

    private readonly List<Action> _vfxTeardowns = new();
    private readonly List<HealthCommandBinding> _commandBindings = new();
    private readonly Action<UserSettings> _settingsChangedHandler;
    private readonly Callable _restoreLogPlaceCallable;
    private readonly Callable _applyThemeCallable;

    // Where the reader was in the raw log before this frame's first text change, put back once at the end of the frame.
    // Setting the text moves the caret and the view to line 0 at once, so a second change in the same frame (a stream
    // of updates) must not read the place again.
    private bool _logPlacePending;
    private bool _logFollowsEnd;
    private double _logScrollVertical;
    private int _logScrollHorizontal;
    private bool _logHadSelection;
    private int _logFromLine, _logFromColumn, _logToLine, _logToColumn;
    // Lines cut from the top since the place was read: past 32 KB the log shows its end, so new lines push old ones out.
    private int _logLinesDropped;

    private DiagnosticConsoleViewModel? _viewModel;
    // INVARIANT: while its workspace tab is hidden the page is not rebuilt, only marked stale; it is rebuilt once when shown.
    private bool _staleWhileHidden;
    private TokenBudgetViewModel? _subscribedTokenBudget;
    private CelestialGraphTheme _appliedTheme;
    private bool _isThemeApplied;
    private bool _isSettingsSubscribed;

    [Export] private CheckBox _logViewCheck = null!;
    [Export] private CheckBox _rawPlanCheck = null!;
    [Export] private Button _copyBtn = null!;
    [Export] private Button _clearBtn = null!;
    [Export] private Label _tokenUsageLabel = null!;
    [Export] private PanelContainer _contextBadge = null!;
    [Export] private Label _contextCaptionLabel = null!;
    [Export] private Label _contextUsageLabel = null!;
    [Export] private CodeEdit _logTextEdit = null!;

    public DiagnosticsConsoleViewNode()
    {
        _settingsChangedHandler = OnSettingsChanged;
        _restoreLogPlaceCallable = Callable.From(RestoreLogPlace);
        _applyThemeCallable = Callable.From(ApplyCurrentTheme);
    }

    public override void _Ready()
    {
        ValidateAndWireExportedNodes();
        ApplyCurrentTheme();
        VisibilityChanged += OnVisibilityChanged;
    }

    private void OnVisibilityChanged()
    {
        if (_staleWhileHidden && IsVisibleInTree()) RefreshAll();
    }

    public override void _EnterTree()
    {
        if (!_isSettingsSubscribed)
        {
            UserSettingsManager.Instance.SettingsChanged += _settingsChangedHandler;
            _isSettingsSubscribed = true;
        }
    }

    public void Bind(DiagnosticConsoleViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        Unbind();

        _viewModel = viewModel;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;

        if (_viewModel.TokenBudget != null)
        {
            _subscribedTokenBudget = _viewModel.TokenBudget;
            _subscribedTokenBudget.PropertyChanged += OnTokenBudgetPropertyChanged;
        }

        BindCommand(_copyBtn, _viewModel.CopyDiagnosticsLogCommand);
        BindCommand(_clearBtn, _viewModel.ClearDiagnosticsLogCommand);

        RefreshAll();
    }

    public void Unbind()
    {
        for (int i = 0; i < _commandBindings.Count; i++)
        {
            _commandBindings[i].Dispose();
        }
        _commandBindings.Clear();

        if (_subscribedTokenBudget != null)
        {
            _subscribedTokenBudget.PropertyChanged -= OnTokenBudgetPropertyChanged;
            _subscribedTokenBudget = null;
        }

        if (_viewModel != null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel = null;
        }
    }

    public override void _ExitTree()
    {
        if (_isSettingsSubscribed)
        {
            UserSettingsManager.Instance.SettingsChanged -= _settingsChangedHandler;
            _isSettingsSubscribed = false;
        }

        Unbind();
        for (int i = 0; i < _vfxTeardowns.Count; i++)
        {
            _vfxTeardowns[i].Invoke();
        }
        _vfxTeardowns.Clear();

        if (_logViewCheck != null) _logViewCheck.Toggled -= OnLogViewToggled;
        if (_rawPlanCheck != null) _rawPlanCheck.Toggled -= OnRawPlanToggled;
        if (_rawLogCheck != null) _rawLogCheck.Toggled -= OnRawLogToggled;
        if (_searchEdit != null) _searchEdit.TextChanged -= OnSearchChanged;
        if (_copyBtn != null) _copyBtn.Pressed -= OnCopyPressed;
        if (_clearBtn != null) _clearBtn.Pressed -= OnClearPressed;

        base._ExitTree();
    }

    private void ValidateAndWireExportedNodes()
    {
        ArgumentNullException.ThrowIfNull(_logViewCheck);
        ArgumentNullException.ThrowIfNull(_rawPlanCheck);
        ArgumentNullException.ThrowIfNull(_copyBtn);
        ArgumentNullException.ThrowIfNull(_clearBtn);
        ArgumentNullException.ThrowIfNull(_tokenUsageLabel);
        ArgumentNullException.ThrowIfNull(_contextBadge);
        ArgumentNullException.ThrowIfNull(_contextCaptionLabel);
        ArgumentNullException.ThrowIfNull(_contextUsageLabel);
        ArgumentNullException.ThrowIfNull(_logTextEdit);

        _logViewCheck.Toggled += OnLogViewToggled;
        _rawPlanCheck.Toggled += OnRawPlanToggled;
        BuildEntriesView();

        _copyBtn.Pressed += OnCopyPressed;
        _clearBtn.Pressed += OnClearPressed;
        _vfxTeardowns.Add(GodotVfxHelper.AttachButtonJuice(_copyBtn));
        _vfxTeardowns.Add(GodotVfxHelper.AttachButtonJuice(_clearBtn));

        _tokenUsageLabel.MouseFilter = MouseFilterEnum.Stop;

        if (_logViewCheck.GetParent() is Control toolbar)
        {
            ClipHorizontalContainer.Wrap(toolbar, "ToolbarClip");
        }
    }

    private void OnSettingsChanged(UserSettings settings)
    {
        if (settings == null || (_isThemeApplied && settings.GraphTheme == _appliedTheme)) return;
        _applyThemeCallable.CallDeferred();
    }

    private void ApplyCurrentTheme()
    {
        if (!IsInstanceValid(this) || !IsInsideTree()) return;

        var theme = UserSettingsManager.Instance.Current.GraphTheme;
        if (_isThemeApplied && theme == _appliedTheme) return;
        _appliedTheme = theme;
        _isThemeApplied = true;
        var palette = CelestialThemePalette.Get(theme);


        ApplyToolbarTheme(palette);
        ApplyContextBadgeTheme(palette);
        ApplyLogViewerTheme(palette);
        ApplyEntriesTheme(palette);
    }

    private void ApplyToolbarTheme(CelestialThemeDescriptor palette)
    {
        var textPrimary = GodotStyleFactory.ParseHex(palette.PrimaryTextHex);
        var textSecondary = GodotStyleFactory.ParseHex(palette.SecondaryTextHex);
        var textMuted = GodotStyleFactory.ParseHex(palette.MutedTextHex);
        var controlBg = GodotStyleFactory.ParseHex(palette.CardHeaderBackgroundHex);
        var borderMuted = GodotStyleFactory.ParseHex(palette.CardBorderColorHex);

        ApplyModeRadioTheme(_logViewCheck, textPrimary, textMuted);
        ApplyModeRadioTheme(_rawPlanCheck, textPrimary, textMuted);

        ApplyToolbarButtonTheme(_copyBtn, controlBg, borderMuted, textSecondary);
        ApplyToolbarButtonTheme(_clearBtn, controlBg, borderMuted, textSecondary);

        _tokenUsageLabel.AddThemeColorOverride("font_color", textMuted);
        _tokenUsageLabel.AddThemeFontOverride("font", GodotFonts.Mono);
        _tokenUsageLabel.SetAppFontSize(11);
    }

    private void ApplyModeRadioTheme(CheckBox radio, Color selectedColor, Color idleColor)
    {
        radio.AddThemeFontOverride("font", GodotFonts.SemiBold);
        radio.SetAppFontSize(11);
        radio.AddThemeColorOverride("font_color", idleColor);
        radio.AddThemeColorOverride("font_hover_color", selectedColor.Darkened(0.1f));
        radio.AddThemeColorOverride("font_pressed_color", selectedColor);
        radio.AddThemeColorOverride("font_hover_pressed_color", selectedColor);
        radio.AddThemeColorOverride("font_focus_color", selectedColor);
    }

    private static void ApplyToolbarButtonTheme(Button button, Color bg, Color border, Color foreground)
    {
        GodotStyleFactory.ApplyButtonTheme(button, bg, border, foreground, cornerRadius: 3, padX: 8, padY: 2);
        button.SetAppFontSize(10);
        button.MouseDefaultCursorShape = CursorShape.PointingHand;
    }

    private void ApplyContextBadgeTheme(CelestialThemeDescriptor palette)
    {
        _contextBadge.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(
            GodotStyleFactory.ParseHex(palette.CardBackgroundHex),
            GodotStyleFactory.ParseHex(palette.CardBorderColorHex),
            cornerRadius: 3,
            padX: 6,
            padY: 2));

        _contextCaptionLabel.AddThemeColorOverride("font_color", GodotStyleFactory.ParseHex(palette.MutedTextHex));
        _contextCaptionLabel.SetAppFontSize(11);
        _contextUsageLabel.AddThemeFontOverride("font", GodotFonts.MonoSemiBold);
        _contextUsageLabel.SetAppFontSize(11);
    }

    private void ApplyLogViewerTheme(CelestialThemeDescriptor palette)
    {
        var canvas = GodotStyleFactory.ParseHex(palette.CanvasBackgroundHex);
        var textPrimary = GodotStyleFactory.ParseHex(palette.PrimaryTextHex);
        var border = GodotStyleFactory.ParseHex(palette.GridLineColorHex);
        var accent = GodotStyleFactory.ParseHex(palette.SecondaryAccentHex);

        var boxStyle = GodotStyleFactory.CreateBadgeStyle(canvas, border, cornerRadius: 0, padX: 8, padY: 8);
        _logTextEdit.AddThemeStyleboxOverride("normal", boxStyle);
        _logTextEdit.AddThemeStyleboxOverride("read_only", boxStyle);
        _logTextEdit.AddThemeStyleboxOverride("focus", GodotStyleFactory.CreateBadgeStyle(canvas, new Color(accent, 0.55f), cornerRadius: 0, padX: 8, padY: 8));
        _logTextEdit.AddThemeColorOverride("background_color", canvas);
        _logTextEdit.AddThemeColorOverride("font_color", textPrimary);
        _logTextEdit.AddThemeColorOverride("font_readonly_color", textPrimary);
        _logTextEdit.AddThemeColorOverride("line_number_color", GodotStyleFactory.ParseHex(palette.MutedTextHex));
        _logTextEdit.AddThemeColorOverride("current_line_color", GodotStyleFactory.ParseHex(palette.CardBackgroundHex));
        _logTextEdit.AddThemeColorOverride("selection_color", new Color(accent, 0.30f));
        _logTextEdit.AddThemeFontOverride("font", GodotFonts.Mono);
        _logTextEdit.SetAppFontSize(12);
    }

    private void BindCommand(Button button, ICommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        _commandBindings.Add(new HealthCommandBinding(button, command, null));
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        RefreshAll();
    }

    private void OnTokenBudgetPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        RefreshTokenBudget();
    }

    private void RefreshAll()
    {
        if (_viewModel == null || !IsInsideTree()) return;
        // The log text is copied and laid out only when the page is shown.
        _staleWhileHidden = !IsVisibleInTree();
        if (_staleWhileHidden) return;

        _logViewCheck.SetPressedNoSignal(_viewModel.IsLogViewSelected);
        _rawPlanCheck.SetPressedNoSignal(_viewModel.IsRawPlanViewSelected);

        // The text box holds the raw log and the raw plan; the structured log is the entries tree.
        // As the box keeps it: a TextEdit drops every '\r', and the log has "\r\n" on Windows. Compared with the raw
        // text, no update ever counted as appended (each reset the box and followed the end) and none as unchanged.
        string newText = _viewModel.IsTextViewSelected
            ? (_viewModel.DisplayedDiagnosticsText ?? string.Empty).Replace("\r", string.Empty)
            : string.Empty;
        string oldText = _logTextEdit.Text;
        if (oldText != newText)
        {
            // New lines follow only while the end is in view; someone reading or selecting above keeps their place.
            // Past 32 KB the shown end slides: the old text is no longer a prefix, but its end is still in the new text.
            bool appended = oldText.Length > 0 && newText.StartsWith(oldText, StringComparison.Ordinal);
            int? dropped = appended ? 0 : LinesSlidOut(oldText, newText);
            if (!_logPlacePending)
            {
                _logPlacePending = true;
                _logFollowsEnd = dropped == null || _logTextEdit.GetLastFullVisibleLine() >= _logTextEdit.GetLineCount() - 2;
                _logLinesDropped = dropped ?? 0;
                _logScrollVertical = _logTextEdit.ScrollVertical;
                _logScrollHorizontal = _logTextEdit.ScrollHorizontal;
                _logHadSelection = _logTextEdit.HasSelection();
                _logFromLine = _logTextEdit.GetSelectionOriginLine();
                _logFromColumn = _logTextEdit.GetSelectionOriginColumn();
                _logToLine = _logTextEdit.GetCaretLine();
                _logToColumn = _logTextEdit.GetCaretColumn();
                _restoreLogPlaceCallable.CallDeferred();
            }
            else if (dropped == null)
            {
                _logFollowsEnd = true; // replaced, not appended (another view): the old place means nothing
            }
            else
            {
                _logLinesDropped += dropped.Value;
            }

            _logTextEdit.Text = newText;
        }

        RefreshEntriesView();

        RefreshTokenBudget();
    }

    private void RestoreLogPlace()
    {
        _logPlacePending = false;
        if (!IsInstanceValid(this) || !IsInstanceValid(_logTextEdit)) return;
        if (_logFollowsEnd)
        {
            ScrollLogToEnd();
            return;
        }

        // The same lines moved up by what was cut from the top; a selection cut off at its start begins at line 0.
        int fromLine = _logFromLine - _logLinesDropped, toLine = _logToLine - _logLinesDropped;
        if (_logHadSelection && Math.Max(fromLine, toLine) >= 0)
        {
            int fromColumn = fromLine < 0 ? 0 : _logFromColumn, toColumn = toLine < 0 ? 0 : _logToColumn;
            _logTextEdit.Select(Math.Max(0, fromLine), fromColumn, Math.Max(0, toLine), toColumn);
        }
        _logTextEdit.ScrollVertical = Math.Max(0, _logScrollVertical - _logLinesDropped);
        _logTextEdit.ScrollHorizontal = _logScrollHorizontal;
    }

    /// <summary>
    /// How many lines left the top (negative: came in above) when <paramref name="newText"/> is <paramref name="oldText"/>'s window slid on (its
    /// end found again, followed by new lines); null when it is not (another view, a cleared log).
    /// </summary>
    internal static int? LinesSlidOut(string oldText, string newText)
    {
        if (oldText.Length == 0) return null;
        // The end of the old text, long enough to be unique: each log line starts with its time.
        string tail = oldText.Length > 512 ? oldText[^512..] : oldText;
        int found = newText.IndexOf(tail, StringComparison.Ordinal);
        if (found < 0) return null;
        // Negative when lines came in above instead (the "Showing the end of the log" notice, once the log passes 32 KB).
        return CountLines(oldText, oldText.Length) - CountLines(newText, found + tail.Length);
    }

    private static int CountLines(string text, int end)
    {
        int count = 0;
        for (int i = 0; i < end; i++)
        {
            if (text[i] == '\n') count++;
        }
        return count;
    }

    private void ScrollLogToEnd()
    {
        if (!IsInstanceValid(this) || !IsInstanceValid(_logTextEdit)) return;

        int lastLine = Math.Max(0, _logTextEdit.GetLineCount() - 1);
        _logTextEdit.SetCaretLine(lastLine);
        _logTextEdit.SetCaretColumn(_logTextEdit.GetLine(lastLine).Length);
        _logTextEdit.ScrollVertical = _logTextEdit.GetVScrollBar().MaxValue;
    }

    private void RefreshTokenBudget()
    {
        if (_viewModel?.TokenBudget == null || !IsInsideTree()) return;

        var tb = _viewModel.TokenBudget;
        _tokenUsageLabel.Text = tb.TokenUsageDisplay ?? string.Empty;
        _tokenUsageLabel.TooltipText = tb.RuntimeTokenUsageDisplay ?? string.Empty;
        _contextUsageLabel.Text = tb.ContextUsageDisplay ?? "--";
        _contextBadge.TooltipText = tb.ContextUsageTooltip ?? string.Empty;
        _contextUsageLabel.AddThemeColorOverride(
            "font_color",
            GodotStyleFactory.ParseHex(tb.ContextUsageColor, GodotStyleFactory.ParseHex(DefaultContextColorHex)));
    }

    private void OnLogViewToggled(bool pressed)
    {
        if (_viewModel != null && pressed)
        {
            _viewModel.IsLogViewSelected = true;
        }
    }

    private void OnRawPlanToggled(bool pressed)
    {
        if (_viewModel != null && pressed)
        {
            _viewModel.IsRawPlanViewSelected = true;
        }
    }

    private void OnCopyPressed() => ExecuteCommand(_viewModel?.CopyDiagnosticsLogCommand);

    private void OnClearPressed() => ExecuteCommand(_viewModel?.ClearDiagnosticsLogCommand);


    private static void ExecuteCommand(ICommand? command)
    {
        if (command?.CanExecute(null) == true)
        {
            command.Execute(null);
        }
    }
}
