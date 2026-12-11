using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels.Settings;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>Agent Profiles tab request controls and number-row construction.</summary>
public partial class SettingsModalViewNode : Control
{
    /// <summary>
    /// Shows the profile's request preset and the flags a preset sets; called after any of them changes, since a preset
    /// writes several flags at once and a flag can change the preset shown.
    /// </summary>
    private void RefreshRequestControls(AgentProfileItemViewModel sel)
    {
        if (_viewModel == null) return;

        bool wasSuppressed = _suppressCallbacks;
        _suppressCallbacks = true;
        try
        {
            var section = _viewModel.ProfilesSection;

            _requestPresetDropdown.Clear();
            var presets = section.AvailableProviderPresets;
            for (int i = 0; i < presets.Count; i++)
            {
                _requestPresetDropdown.AddItem(presets[i], i);
                if (string.Equals(presets[i], sel.ProviderPresetName, StringComparison.OrdinalIgnoreCase))
                {
                    _requestPresetDropdown.Select(i);
                }
            }
            _requestPresetHint.Text = sel.ProviderPresetDescription;

            _advancedRequestFold.Folded = !sel.ShowAdvancedRequestOptions;

            _supportsForcedToolChoiceCheck.SetPressedNoSignal(sel.SupportsForcedToolChoice);
            _toolsOnlyWithoutReasoningCheck.SetPressedNoSignal(sel.ForcedToolChoiceOnlyWithoutReasoning);
            _toolsOnlyWithoutReasoningCheck.Disabled = !sel.SupportsForcedToolChoice;
            _strictJsonCheck.SetPressedNoSignal(sel.UseStrictJsonSchema);
            _sendJsonSchemaInPromptCheck.SetPressedNoSignal(sel.SendJsonSchemaInPrompt);
            _sendJsonSchemaInPromptCheck.Disabled = !sel.UseStrictJsonSchema;

            _keepProxyChatsCheck.SetPressedNoSignal(sel.KeepProxyChats);
            _cacheRunContextCheck.SetPressedNoSignal(sel.CacheRunContext);
            _cacheDiscoveryOutlineCheck.SetPressedNoSignal(sel.CacheDiscoveryOutline);
            _cacheDiscoveryOutlineCheck.Disabled = sel.KeepProxyChats;
            _warmRunContextCacheCheck.SetPressedNoSignal(sel.WarmRunContextCache);
            // A preset sets these too (a chosen one, or the one detected for a new provider or base URL).
            _streamingCheck.SetPressedNoSignal(sel.UseStreaming);
            _passReasoningEffortCheck.SetPressedNoSignal(sel.PassReasoningEffort);
            _hasNoneCheck.SetPressedNoSignal(sel.HasNone);
            _hasMinimalCheck.SetPressedNoSignal(sel.HasMinimal);
            FillThinkingLevelDropdowns(sel);
            UpdateChatConcurrencyWarning(sel);
            UpdateCacheShapeNote(sel);
        }
        finally
        {
            _suppressCallbacks = wasSuppressed;
        }
    }

    private void BuildProfileNumberRows()
    {
        // The profile form column itself; the proxy-chats check sits in the folded advanced options.
        var column = _streamingCheck.GetParent<VBoxContainer>()
            ?? throw new InvalidOperationException("The profile form column was not found.");

        // The label leaves a fixed slot for the warning icon, so showing it does not move the spin box.
        var concurrencyRow = AddProfileNumberRow(column, "Max Concurrent Requests:", "Settings.MaxConcurrentRequests", 1, 16, 1,
            "How many code generation requests this profile sends at once. 1 sends them one after another, for endpoints that object to bursts (e.g. a local proxy).",
            p => p.MaxConcurrentRequests, (p, v) => p.MaxConcurrentRequests = (int)v, labelWidth: 240 - ChatWarningSlotWidth);
        var warningSlot = new CenterContainer { CustomMinimumSize = new Vector2(ChatWarningSlotWidth, 0) };
        _chatConcurrencyWarningIcon = new TextureRect
        {
            Texture = CreateTabIcon(SettingsTabIcons.About),
            CustomMinimumSize = new Vector2((float)SettingsTabIcons.Size, (float)SettingsTabIcons.Size),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            SelfModulate = WpfColors.AccentWarning,
            MouseFilter = MouseFilterEnum.Stop,
            TooltipText = AgentProfileItemViewModel.ChatConcurrencyWarning,
            Visible = false
        };
        warningSlot.AddChild(_chatConcurrencyWarningIcon.WithAutomationId("Settings.ChatConcurrencyWarning", "Chat reuse warning"));
        concurrencyRow.AddChild(warningSlot);
        concurrencyRow.MoveChild(warningSlot, 1);
        AddProfileNumberRow(column, "Stall Timeout (s, 0 = off):", "Settings.StallTimeout", 0, 600, 1,
            "Streaming only: when nothing arrives within this many seconds, the attempt fails and the stage switches to the fallback profile.",
            p => p.StallTimeoutSeconds, (p, v) => p.StallTimeoutSeconds = (int)v);

        // Latency thresholds fold away like the advanced request options; they are rarely changed.
        _latencyFold = new FoldableContainer { Title = "Latency thresholds", Folded = true };
        var latencyCol = new VBoxContainer();
        _latencyFold.AddChild(latencyCol);
        column.AddChild(_latencyFold.WithAutomationId("Settings.LatencyThresholds", "Latency thresholds"));

        var header = new Label
        {
            Text = "Seconds after which the health gauge turns to warning and danger for this profile's calls.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(1, 0)
        };
        header.AddThemeColorOverride("font_color", FoldHintColor);
        header.AddThemeFontSizeOverride("font_size", 11);
        latencyCol.AddChild(header);

        // One row per pass, warning and danger side by side (as in WPF).
        var grid = new GridContainer { Columns = 3 };
        grid.AddThemeConstantOverride("h_separation", 8);
        grid.AddThemeConstantOverride("v_separation", 4);
        latencyCol.AddChild(grid);

        Label GridLabel(string text, bool expand)
        {
            var label = new Label
            {
                Text = text,
                SizeFlagsHorizontal = expand ? SizeFlags.ExpandFill : SizeFlags.Fill,
                VerticalAlignment = VerticalAlignment.Center
            };
            label.AddThemeColorOverride("font_color", expand ? ProfileRowLabelColor : FoldHintColor);
            label.AddThemeFontSizeOverride("font_size", expand ? 12 : 11);
            return label;
        }

        grid.AddChild(GridLabel(string.Empty, expand: true));
        grid.AddChild(GridLabel("Warning", expand: false));
        grid.AddChild(GridLabel("Danger", expand: false));

        void AddLatencyRow(string pass, string id,
            Func<AgentProfileItemViewModel, double> readWarning, Action<AgentProfileItemViewModel, double> writeWarning,
            Func<AgentProfileItemViewModel, double> readDanger, Action<AgentProfileItemViewModel, double> writeDanger)
        {
            grid.AddChild(GridLabel(pass, expand: true));
            foreach (var (kind, read, write) in new[] { ("warning", readWarning, writeWarning), ("danger", readDanger, writeDanger) })
            {
                var spin = CreateProfileSpin($"{pass} {kind}", $"Settings.Latency.{id}{char.ToUpperInvariant(kind[0])}{kind[1..]}",
                    1, 600, 1, null, read, write);
                spin.CustomMinimumSize = new Vector2(90, 28);
                grid.AddChild(spin);
            }
        }

        AddLatencyRow("Hydration (Phase 0)", "Phase0",
            p => p.Phase0LatencyWarningSeconds, (p, v) => p.Phase0LatencyWarningSeconds = v,
            p => p.Phase0LatencyDangerSeconds, (p, v) => p.Phase0LatencyDangerSeconds = v);
        AddLatencyRow("Design (Phase 1)", "Phase1",
            p => p.Phase1LatencyWarningSeconds, (p, v) => p.Phase1LatencyWarningSeconds = v,
            p => p.Phase1LatencyDangerSeconds, (p, v) => p.Phase1LatencyDangerSeconds = v);
        AddLatencyRow("Coding (Phase 2)", "Phase2",
            p => p.Phase2LatencyWarningSeconds, (p, v) => p.Phase2LatencyWarningSeconds = v,
            p => p.Phase2LatencyDangerSeconds, (p, v) => p.Phase2LatencyDangerSeconds = v);
        AddLatencyRow("Asks and other calls", "General",
            p => p.GeneralLatencyWarningSeconds, (p, v) => p.GeneralLatencyWarningSeconds = v,
            p => p.GeneralLatencyDangerSeconds, (p, v) => p.GeneralLatencyDangerSeconds = v);

        ApplyFoldStyle(_advancedRequestFold);
        ApplyFoldStyle(_latencyFold);
    }

    private static readonly Color FoldHintColor = new(0.580392f, 0.639216f, 0.721569f);

    private const float ChatWarningSlotWidth = 22;

    /// <summary>The folded profile sections sit on the theme's darkest background, header and body alike.</summary>
    private static void ApplyFoldStyle(FoldableContainer fold)
    {
        StyleBoxFlat Box(Color background, bool roundBottom)
        {
            int bottom = roundBottom ? 4 : 0;
            return new StyleBoxFlat
            {
                BgColor = background,
                CornerRadiusTopLeft = 4,
                CornerRadiusTopRight = 4,
                CornerRadiusBottomLeft = bottom,
                CornerRadiusBottomRight = bottom,
                ContentMarginLeft = 8,
                ContentMarginRight = 8,
                ContentMarginTop = 6,
                ContentMarginBottom = 6
            };
        }

        Color canvas = WpfColors.CanvasBackground;
        Color hover = WpfColors.SurfaceBackground;
        var panel = Box(canvas, roundBottom: true);
        panel.CornerRadiusTopLeft = 0;
        panel.CornerRadiusTopRight = 0;
        fold.AddThemeStyleboxOverride("panel", panel);
        fold.AddThemeStyleboxOverride("title_panel", Box(canvas, roundBottom: false));
        fold.AddThemeStyleboxOverride("title_hover_panel", Box(hover, roundBottom: false));
        fold.AddThemeStyleboxOverride("title_collapsed_panel", Box(canvas, roundBottom: true));
        fold.AddThemeStyleboxOverride("title_collapsed_hover_panel", Box(hover, roundBottom: true));
    }

    private static readonly Color ProfileRowLabelColor = new(0.796078f, 0.835294f, 0.882353f);

    private HBoxContainer AddProfileNumberRow(
        VBoxContainer column,
        string label,
        string automationId,
        double min,
        double max,
        double step,
        string? tooltip,
        Func<AgentProfileItemViewModel, double> read,
        Action<AgentProfileItemViewModel, double> write,
        float labelWidth = 240)
    {
        var row = new HBoxContainer();
        var text = new Label { Text = label, CustomMinimumSize = new Vector2(labelWidth, 0), TooltipText = tooltip ?? string.Empty };
        text.AddThemeColorOverride("font_color", ProfileRowLabelColor);
        text.AddThemeFontSizeOverride("font_size", 12);
        row.AddChild(text);

        var spin = CreateProfileSpin(label.TrimEnd(':'), automationId, min, max, step, tooltip, read, write);
        spin.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(spin);
        column.AddChild(row);
        return row;
    }

    /// <summary>A spin box bound to one number of the selected profile, refreshed with the profile form.</summary>
    private SpinBox CreateProfileSpin(
        string accessibleName,
        string automationId,
        double min,
        double max,
        double step,
        string? tooltip,
        Func<AgentProfileItemViewModel, double> read,
        Action<AgentProfileItemViewModel, double> write)
    {
        var spin = new SpinBox
        {
            MinValue = min,
            MaxValue = max,
            Step = step,
            CustomMinimumSize = new Vector2(0, 28),
            TooltipText = tooltip ?? string.Empty
        };
        spin.WithAutomationId(automationId, accessibleName);
        // Until a profile is selected (a new install has none) the field shows what a new profile gets, not its minimum.
        _defaultProfileForBlankForm ??= new AgentProfileItemViewModel(new WonderBuild.Core.Llm.ModelProviderConfig());
        spin.SetValueNoSignal(read(_defaultProfileForBlankForm));

        void OnValueChanged(double val)
        {
            if (!_suppressCallbacks && _viewModel?.ProfilesSection.SelectedProfile is { } selected)
            {
                write(selected, val);
                UpdateChatConcurrencyWarning(selected);
            }
        }
        spin.ValueChanged += OnValueChanged;
        _uiTeardowns.Add(() => { if (GodotObject.IsInstanceValid(spin)) spin.ValueChanged -= OnValueChanged; });
        _profileNumberRows.Add((spin, read));
        return spin;
    }

    /// <summary>Shows which phase settings keep the selected profile's prompt caches from holding; hidden when none do.</summary>
    private void UpdateCacheShapeNote(AgentProfileItemViewModel sel)
    {
        if (!GodotObject.IsInstanceValid(_cacheShapeNote)) return;
        string text = string.Join("\n", WonderBuild.Core.Llm.PromptCacheShape.SettingsNotes(sel.ToConfig()));
        _cacheShapeNote.Text = text;
        _cacheShapeNote.Visible = text.Length > 0;
    }

    private void UpdateChatConcurrencyWarning(AgentProfileItemViewModel sel)
    {
        if (GodotObject.IsInstanceValid(_chatConcurrencyWarningIcon))
        {
            _chatConcurrencyWarningIcon.Visible = sel.ShowsChatConcurrencyWarning;
        }
    }
}
