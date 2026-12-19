using System;
using System.Collections.Generic;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// The one Scope dropdown of the prompt bar, as in WPF: Quick mode; Folders (All = the whole workspace, Every scope = every created scope, and the folder-scope
/// checkboxes, <see cref="AgentConfigViewModel.VisibleScopeRows"/> rows before the list scrolls); Map (the pinned
/// projects and steps, each with x); How (Look around / Only these, the second off with its reason when it cannot be
/// used); and a line saying what the next run will read. A PopupPanel, because a PopupMenu always grows to all its items.
/// </summary>
public sealed partial class ScopePickerPopup : Node
{
    private const float PopupWidth = 290f;
    private const float PopupOffset = 4f;
    private const int RowSeparation = 2;

    private readonly List<Action> _teardowns = new();
    private readonly List<Action> _rowTeardowns = new();
    private Button _anchor = null!;
    private AgentConfigViewModel? _agentConfig;
    private Func<bool> _canConfigure = () => true;
    private PopupPanel _popup = null!;
    private CheckBox _quickMode = null!;
    private VBoxContainer _scopeList = null!;
    private ScrollContainer _scopeScroll = null!;
    private Label _headerLabel = null!;
    private Label _emptyLabel = null!;
    private HSeparator _topDivider = null!;
    private HSeparator _bottomDivider = null!;
    private Button _allButton = null!;
    private Button _resetButton = null!;
    private Control _allResetRow = null!;
    private bool _syncing;

    // Map and How (pinned nodes and their mode) and the run preview.
    private Control _mapSection = null!;
    private VBoxContainer _mapList = null!;
    private Label _mapEmptyLabel = null!;
    private HBoxContainer _focusRow = null!;
    private Label _focusLabel = null!;
    // A field so ApplyTheme restyles it on a theme change.
    private Button _clearFocusButton = null!;
    private Button _clearPinsButton = null!;
    private Control _howSection = null!;
    private CheckBox _lookAround = null!;
    private CheckBox _onlyThese = null!;
    private Label _onlyTheseReason = null!;
    private MarginContainer _onlyTheseNote = null!;
    // The next run's line, then its outline's size (amber over the large-outline threshold, as in WPF).
    private RichTextLabel _previewLabel = null!;
    private readonly List<Label> _sectionHeaders = new();

    /// <summary>Takes over <paramref name="anchor"/> (a toggle button) to open the dropdown above or below it.</summary>
    public void Attach(Button anchor)
    {
        _anchor = anchor ?? throw new ArgumentNullException(nameof(anchor));
        _anchor.ToggleMode = true;
        BuildPopup();
        _anchor.Toggled += OnAnchorToggled;
        _popup.PopupHide += OnPopupHide;
        _teardowns.Add(() =>
        {
            if (GodotObject.IsInstanceValid(_anchor)) _anchor.Toggled -= OnAnchorToggled;
            if (GodotObject.IsInstanceValid(_popup)) _popup.PopupHide -= OnPopupHide;
        });
    }

    public void Bind(AgentConfigViewModel agentConfig, Func<bool> canConfigure)
    {
        _agentConfig = agentConfig ?? throw new ArgumentNullException(nameof(agentConfig));
        _canConfigure = canConfigure ?? throw new ArgumentNullException(nameof(canConfigure));
        if (_popup.Visible) Refresh();
    }

    public void Unbind()
    {
        _agentConfig = null;
        if (GodotObject.IsInstanceValid(_popup)) _popup.Hide();
    }

    /// <summary>Rebuilds the rows while the dropdown is open (scopes loaded, selection or Quick mode changed).</summary>
    public void Refresh()
    {
        if (_agentConfig == null || !GodotObject.IsInstanceValid(_popup) || !_popup.Visible) return;
        RebuildRows();
        Callable.From(Place).CallDeferred();
    }

    /// <summary>Updates only the "next run" line while the dropdown is open.</summary>
    public void RefreshSummary()
    {
        if (_agentConfig == null || !GodotObject.IsInstanceValid(_popup) || !_popup.Visible) return;
        SetPreviewText();
        Callable.From(Place).CallDeferred();
    }

    public void ApplyTheme()
    {
        if (!GodotObject.IsInstanceValid(_popup)) return;
        _popup.Theme = GetWindow()?.Theme;
        _popup.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(WpfColors.SurfaceBackground, WpfColors.BorderDark, 4, 8, 8));
        _headerLabel.AddThemeColorOverride("font_color", WpfColors.AccentLight);
        foreach (var header in _sectionHeaders) header.AddThemeColorOverride("font_color", WpfColors.AccentLight);
        _mapEmptyLabel.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        _onlyTheseReason.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        _focusLabel.AddThemeColorOverride("font_color", WpfColors.PlanAccent);
        _previewLabel.AddThemeColorOverride("default_color", WpfColors.TextSecondary);
        SetPreviewText();
        GodotStyleFactory.ApplyWpfButton(_clearPinsButton, WpfButtonKind.Secondary, 6, 2);
        GodotStyleFactory.ApplyWpfButton(_clearFocusButton, WpfButtonKind.Secondary, 6, 2);
        _emptyLabel.AddThemeColorOverride("font_color", WpfColors.TextMuted);
        foreach (var (label, color) in _themedNotes)
        {
            if (GodotObject.IsInstanceValid(label)) label.AddThemeColorOverride("font_color", color());
        }
        var divider = new StyleBoxLine { Color = WpfColors.BorderDark, Thickness = 1 };
        _topDivider.AddThemeStyleboxOverride("separator", divider);
        _bottomDivider.AddThemeStyleboxOverride("separator", divider);
        GodotStyleFactory.ApplyWpfButton(_allButton, WpfButtonKind.Secondary, 6, 2);
        GodotStyleFactory.ApplyWpfButton(_resetButton, WpfButtonKind.Secondary, 6, 2);
    }

    public override void _ExitTree()
    {
        RunTeardowns(_rowTeardowns);
        RunTeardowns(_teardowns);
        if (GodotObject.IsInstanceValid(_popup)) _popup.Theme = null;
        base._ExitTree();
    }

    private void BuildPopup()
    {
        _popup = new PopupPanel { Name = "ScopePickerPopup", Transparent = true };

        var root = new VBoxContainer { CustomMinimumSize = new Vector2(PopupWidth, 0) };
        root.AddThemeConstantOverride("separation", 6);

        _quickMode = new CheckBox
        {
            Text = SymbolGlyphs.Quick + " Quick mode",
            TooltipText = "Quick Mode: Instructs 1 alternative, Major+ challenges only, and brief answers",
            FocusMode = Control.FocusModeEnum.None
        }.WithAutomationId("Prompt.QuickMode", "Quick mode");
        _quickMode.AddThemeFontOverride("font", GodotFonts.SemiBold);
        _quickMode.SetAppFontSize(11);
        _quickMode.Toggled += OnQuickModeToggled;
        _teardowns.Add(() => { if (GodotObject.IsInstanceValid(_quickMode)) _quickMode.Toggled -= OnQuickModeToggled; });
        root.AddChild(_quickMode);
        _topDivider = GodotStyleFactory.CreateDivider(WpfColors.BorderDark, 0, 0);
        root.AddChild(_topDivider);

        _headerLabel = GodotStyleFactory.CreateLabel("Folders", WpfColors.AccentLight, 11, GodotFonts.Bold);
        root.AddChild(_headerLabel);

        var actions = new HBoxContainer();
        // All = the whole workspace (no folder filter), not every created scope.
        _allButton = CreateActionButton("All", "Prompt.ClearScopes", () => _agentConfig?.ClearAllScopes());
        _allButton.TooltipText = "The whole workspace: every folder, whatever scopes exist (Scope: ALL)";
        _resetButton = CreateActionButton("Every scope", "Prompt.SelectAllScopes", () => _agentConfig?.SelectAllScopes());
        _resetButton.TooltipText = "Ticks every folder scope you created; folders outside them stay out";
        actions.AddChild(_allButton);
        actions.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore });
        actions.AddChild(_resetButton);
        _allResetRow = actions;
        root.AddChild(actions);
        _bottomDivider = GodotStyleFactory.CreateDivider(WpfColors.BorderDark, 0, 0);
        root.AddChild(_bottomDivider);

        _scopeList = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _scopeList.AddThemeConstantOverride("separation", RowSeparation);
        _scopeScroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _scopeScroll.AddChild(_scopeList);
        root.AddChild(_scopeScroll);

        _emptyLabel = GodotStyleFactory.CreateLabel("No folder scopes configured. Define in Settings.", WpfColors.TextMuted, 10);
        root.AddChild(_emptyLabel);

        BuildMapSection(root);
        BuildHowSection(root);

        root.AddChild(GodotStyleFactory.CreateDivider(WpfColors.BorderDark, 0, 0));
        _previewLabel = new RichTextLabel
        {
            BbcodeEnabled = true,
            FitContent = true,
            ScrollActive = false,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            CustomMinimumSize = new Vector2(PopupWidth - 16, 0)
        };
        _previewLabel.AddThemeColorOverride("default_color", WpfColors.TextSecondary);
        _previewLabel.SetAppFontSize("normal_font_size", 10);
        root.AddChild(_previewLabel);

        _popup.AddChild(root);
        AddChild(_popup);
        ApplyTheme();
    }

    private Label SectionHeader(string text)
    {
        var label = GodotStyleFactory.CreateLabel(text, WpfColors.AccentLight, 11, GodotFonts.Bold);
        _sectionHeaders.Add(label);
        return label;
    }

    /// <summary>Map: the pinned nodes (pin them on the Architecture map tab), each with x, and Clear pins.</summary>
    private void BuildMapSection(VBoxContainer root)
    {
        var section = new VBoxContainer();
        section.AddThemeConstantOverride("separation", 4);
        section.AddChild(GodotStyleFactory.CreateDivider(WpfColors.BorderDark, 0, 0));

        var head = new HBoxContainer();
        head.AddChild(SectionHeader("Map"));
        head.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore });
        _clearPinsButton = CreateActionButton("Clear pins", "Prompt.ArchScopeClear", () => _agentConfig?.ArchScope.ClearPinnedArchNodes());
        _clearPinsButton.TooltipText = "Unpins every map node (a focus waiting for the next run stays; it has its own ×)";
        head.AddChild(_clearPinsButton);
        section.AddChild(head);

        _mapList = new VBoxContainer();
        _mapList.AddThemeConstantOverride("separation", RowSeparation);
        section.AddChild(_mapList);

        _mapEmptyLabel = GodotStyleFactory.CreateLabel("Pin projects or steps on the Architecture map tab (Pin as scope).", WpfColors.TextMuted, 10);
        _mapEmptyLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _mapEmptyLabel.CustomMinimumSize = new Vector2(PopupWidth - 16, 0);
        section.AddChild(_mapEmptyLabel);

        // Plan here / Task here: the focus waiting for the next run, with its own × (the pins stay).
        _focusRow = new HBoxContainer();
        _focusLabel = GodotStyleFactory.CreateLabel(string.Empty, WpfColors.PlanAccent, 10);
        _focusLabel.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _focusLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _focusRow.AddChild(_focusLabel);
        _clearFocusButton = CreateActionButton("×", "Prompt.ScopeClearFocus", () => _agentConfig?.ArchScope.ClearPendingFocus());
        _clearFocusButton.TooltipText = "Drops the focus; the next run uses the pins only";
        _focusRow.AddChild(_clearFocusButton);
        section.AddChild(_focusRow);

        _mapSection = section;
        root.AddChild(section);
    }

    /// <summary>How: Look around / Only these for the pinned nodes; Only these is off with its reason when it cannot be used.</summary>
    private void BuildHowSection(VBoxContainer root)
    {
        var section = new VBoxContainer();
        section.AddThemeConstantOverride("separation", 2);
        section.AddChild(GodotStyleFactory.CreateDivider(WpfColors.BorderDark, 0, 0));
        section.AddChild(SectionHeader("How"));

        var group = new ButtonGroup();
        _lookAround = new CheckBox
        {
            Text = ArchScopeChipViewModel.LookAroundLabel,
            ButtonGroup = group,
            FocusMode = Control.FocusModeEnum.None,
            TooltipText = ArchScopeChipViewModel.LookAroundToolTip
        }.WithAutomationId("Prompt.ScopeLookAround", ArchScopeChipViewModel.LookAroundLabel);
        _onlyThese = new CheckBox
        {
            Text = ArchScopeChipViewModel.OnlyTheseLabel,
            ButtonGroup = group,
            FocusMode = Control.FocusModeEnum.None
        }.WithAutomationId("Prompt.ScopeOnlyThese", ArchScopeChipViewModel.OnlyTheseLabel);
        _onlyTheseNote = IndentedNote(string.Empty, () => WpfColors.AccentWarning);
        _lookAround.SetAppFontSize(11);
        _onlyThese.SetAppFontSize(11);
        void OnLookAround(bool on) { if (on && !_syncing && _canConfigure()) _agentConfig?.ArchScope.UseLookAround(); }
        void OnOnlyThese(bool on) { if (on && !_syncing && _canConfigure()) _agentConfig?.ArchScope.UseOnlyThese(); }
        _lookAround.Toggled += OnLookAround;
        _onlyThese.Toggled += OnOnlyThese;
        _teardowns.Add(() =>
        {
            if (GodotObject.IsInstanceValid(_lookAround)) _lookAround.Toggled -= OnLookAround;
            if (GodotObject.IsInstanceValid(_onlyThese)) _onlyThese.Toggled -= OnOnlyThese;
        });
        // What each mode does, on screen under it: they read code very differently (a tooltip is easy to miss).
        section.AddChild(_lookAround);
        section.AddChild(IndentedNote(ArchScopeChipViewModel.LookAroundToolTip, () => WpfColors.TextMuted));
        section.AddChild(_onlyThese);
        section.AddChild(IndentedNote(ArchScopeChipViewModel.OnlyTheseToolTip, () => WpfColors.TextMuted));
        // Pinned files past the full-text cap go in as outlines only: said before the run.
        section.AddChild(_onlyTheseNote);

        // Why Only these is off, in words under it (a disabled option's tooltip is easy to miss).
        _onlyTheseReason = GodotStyleFactory.CreateLabel(string.Empty, WpfColors.TextMuted, 10);
        _onlyTheseReason.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _onlyTheseReason.CustomMinimumSize = new Vector2(PopupWidth - 40, 0);
        var reasonIndent = new MarginContainer();
        reasonIndent.AddThemeConstantOverride("margin_left", 24);
        reasonIndent.AddChild(_onlyTheseReason);
        section.AddChild(reasonIndent);

        _howSection = section;
        root.AddChild(section);
    }

    // The How section's notes with the theme color each takes: ApplyTheme colors them again on a theme change.
    private readonly List<(Label Label, Func<Color> Color)> _themedNotes = new();

    /// <summary>A small wrapped line indented under an option of the How section, recolored by <see cref="ApplyTheme"/>.</summary>
    private MarginContainer IndentedNote(string text, Func<Color> color)
    {
        var label = GodotStyleFactory.CreateLabel(text, color(), 10);
        _themedNotes.Add((label, color));
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        label.CustomMinimumSize = new Vector2(PopupWidth - 40, 0);
        var indent = new MarginContainer();
        indent.AddThemeConstantOverride("margin_left", 24);
        indent.AddChild(label);
        return indent;
    }

    private void RebuildMapRows()
    {
        foreach (Node child in _mapList.GetChildren())
        {
            _mapList.RemoveChild(child);
            child.QueueFree();
        }

        var arch = _agentConfig?.ArchScope;
        bool enabled = arch?.IsArchitectureDagEnabled == true;
        _mapSection.Visible = enabled;
        _howSection.Visible = enabled && arch!.HasPinnedArchNodes;
        if (!enabled) return;

        var pinned = arch!.PinnedItems;
        _mapEmptyLabel.Visible = pinned.Count == 0;
        _clearPinsButton.Visible = pinned.Count > 0;
        _focusLabel.Text = arch.PendingFocusText ?? string.Empty;
        _focusRow.Visible = arch.HasPendingFocus;

        foreach (var item in pinned)
        {
            var row = new HBoxContainer { TooltipText = item.ToolTip };
            row.AddThemeConstantOverride("separation", 6);
            var title = GodotStyleFactory.CreateLabel(item.Label, WpfColors.TextBright, 11);
            title.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            title.ClipText = true;
            title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            title.TooltipText = item.ToolTip;
            title.MouseFilter = Control.MouseFilterEnum.Pass;
            row.AddChild(title);
            row.AddChild(GodotStyleFactory.CreateLabel(item.Kind, WpfColors.TextMuted, 10));
            var unpin = new Button { Text = "\u00D7", Flat = true, FocusMode = Control.FocusModeEnum.None, TooltipText = $"Unpin {item.Label}" }
                .WithAutomationId("Prompt.ScopeUnpin", item.Label);
            unpin.SetAppFontSize(11);
            var command = item.UnpinCommand;
            void OnUnpin()
            {
                if (_canConfigure() && command.CanExecute(null)) command.Execute(null);
            }
            unpin.Pressed += OnUnpin;
            _rowTeardowns.Add(() => { if (GodotObject.IsInstanceValid(unpin)) unpin.Pressed -= OnUnpin; });
            row.AddChild(unpin);
            _mapList.AddChild(row);
        }

        _syncing = true;
        _lookAround.ButtonPressed = arch.IsLookAround;
        _onlyThese.ButtonPressed = arch.IsOnlyThese;
        _syncing = false;
        _onlyThese.Disabled = !arch.CanUseOnlyThese;
        _onlyThese.TooltipText = arch.OnlyTheseHint;
        _onlyTheseReason.Text = arch.OnlyTheseUnavailableReason is { } why ? $"Not available: {why}" : string.Empty;
        _onlyTheseReason.GetParent<Control>().Visible = !arch.CanUseOnlyThese;
        _onlyTheseNote.GetChild<Label>(0).Text = arch.OnlyTheseNote ?? string.Empty;
        _onlyTheseNote.Visible = arch.HasOnlyTheseNote;
    }

    private Button CreateActionButton(string text, string automationId, Action action)
    {
        var button = new Button { Text = text, FocusMode = Control.FocusModeEnum.None }.WithAutomationId(automationId, text);
        GodotStyleFactory.ApplyWpfButton(button, WpfButtonKind.Secondary, 6, 2);
        button.SetAppFontSize(10);
        void OnPressed()
        {
            if (!_canConfigure()) return;
            action();
            RebuildRows();
        }
        button.Pressed += OnPressed;
        _teardowns.Add(() => { if (GodotObject.IsInstanceValid(button)) button.Pressed -= OnPressed; });
        return button;
    }

    private void OnAnchorToggled(bool isOpen)
    {
        if (!isOpen)
        {
            _popup.Hide();
            return;
        }

        if (_agentConfig == null || !_canConfigure())
        {
            _anchor.SetPressedNoSignal(false);
            return;
        }

        _agentConfig.OnScopePickerOpened();
        RebuildRows();
        Place();
    }

    /// <summary>The next run's line and the outline size after it, amber when over the large-outline threshold.</summary>
    private void SetPreviewText()
    {
        if (_agentConfig == null || !GodotObject.IsInstanceValid(_previewLabel)) return;
        string text = Escape(_agentConfig.RunScopePreviewText);
        string size = _agentConfig.OutlineEstimateText;
        if (size.Length > 0)
        {
            text += _agentConfig.IsOutlineEstimateLarge
                ? $"[color=#{WpfColors.AccentWarning.ToHtml(false)}]{Escape(size)}[/color]"
                : Escape(size);
        }
        _previewLabel.Text = text;
    }

    private static string Escape(string text) => text.Replace("[", "[lb]");

    private void OnPopupHide()
    {
        if (GodotObject.IsInstanceValid(_anchor)) _anchor.SetPressedNoSignal(false);
        RunTeardowns(_rowTeardowns);
    }

    private void OnQuickModeToggled(bool on)
    {
        if (_syncing || _agentConfig == null) return;
        if (!_canConfigure())
        {
            SyncQuickMode();
            return;
        }

        _agentConfig.IsQuickMode = on;
    }

    private void SyncQuickMode()
    {
        _syncing = true;
        _quickMode.ButtonPressed = _agentConfig?.IsQuickMode == true;
        _syncing = false;
    }

    private void RebuildRows()
    {
        if (_agentConfig == null) return;

        RunTeardowns(_rowTeardowns);
        foreach (Node child in _scopeList.GetChildren())
        {
            _scopeList.RemoveChild(child);
            child.QueueFree();
        }

        SyncQuickMode();
        var scopes = _agentConfig.AvailableScopes;
        bool hasScopes = scopes.Count > 0;
        _allResetRow.Visible = hasScopes;
        _scopeScroll.Visible = hasScopes;
        _emptyLabel.Visible = !hasScopes;

        RebuildMapRows();
        SetPreviewText();

        foreach (var scope in scopes)
        {
            var row = new CheckBox { Text = scope.Name, ButtonPressed = scope.IsSelected, FocusMode = Control.FocusModeEnum.None }
                .WithAutomationId("Prompt.Scope", scope.Name);
            row.SetAppFontSize(11);
            var item = scope;
            void OnToggled(bool on)
            {
                if (!_canConfigure())
                {
                    row.SetPressedNoSignal(item.IsSelected);
                    return;
                }

                item.IsSelected = on;
            }
            row.Toggled += OnToggled;
            _rowTeardowns.Add(() => { if (GodotObject.IsInstanceValid(row)) row.Toggled -= OnToggled; });
            _scopeList.AddChild(row);
        }

        // INVARIANT: the list shows AgentConfigViewModel.VisibleScopeRows rows and scrolls the rest (as WPF).
        int visible = Math.Min(scopes.Count, AgentConfigViewModel.VisibleScopeRows);
        float rowHeight = scopes.Count > 0 ? ((Control)_scopeList.GetChild(0)).GetCombinedMinimumSize().Y : 0f;
        _scopeScroll.CustomMinimumSize = new Vector2(0, visible * rowHeight + Math.Max(0, visible - 1) * RowSeparation);
    }

    /// <summary>Opens the dropdown above the button (the prompt bar is at the bottom), or below it when there is no room.</summary>
    private void Place()
    {
        Vector2 content = _popup.GetContentsMinimumSize();
        int width = (int)Math.Ceiling(Math.Max(PopupWidth, content.X));
        int height = (int)Math.Ceiling(content.Y);
        Rect2 anchor = _anchor.GetGlobalRect();
        float y = anchor.Position.Y - height - PopupOffset;
        if (y < 0) y = anchor.End.Y + PopupOffset;
        var rect = new Rect2I((int)anchor.Position.X, (int)y, width, height);

        if (_popup.Visible)
        {
            _popup.Position = rect.Position;
            _popup.Size = rect.Size;
        }
        else
        {
            _popup.Popup(rect);
        }
    }

    private static void RunTeardowns(List<Action> teardowns)
    {
        for (int i = 0; i < teardowns.Count; i++) teardowns[i].Invoke();
        teardowns.Clear();
    }
}
