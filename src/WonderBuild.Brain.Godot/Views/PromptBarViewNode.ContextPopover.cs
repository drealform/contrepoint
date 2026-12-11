using System;
using System.ComponentModel;
using System.Windows.Input;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Context window card of the prompt bar's ring: a tooltip on hover, and pinned by a click on the ring, where it also
/// has the buttons that step through earlier prompts (Left, Right and End do the same; Esc or a click outside closes it).
/// </summary>
public partial class PromptBarViewNode
{
    private const int ContextCardWidth = 262;
    private const int ContextCardPadX = 14;
    private const int ContextCardPadY = 12;
    private const int ContextCardOffset = 6;
    // A click on the ring that closes the pinned card (a click outside it) must not open it again.
    private const ulong ContextReopenGuardMs = 200;

    private ContextWindowViewModel? _contextWindow;
    private PopupPanel? _contextPopup;
    private VBoxContainer? _contextPinnedHeader;
    private VBoxContainer? _contextPinnedBody;
    private Control? _contextPinnedPromptLine;
    private Label? _contextPinnedPromptName;
    private Label? _contextPinnedPromptPosition;
    private Button? _contextPreviousBtn;
    private Button? _contextNextBtn;
    private Button? _contextLatestBtn;
    private string _contextRingTooltipText = string.Empty;
    private ulong _contextPopupHiddenAtMs;

    private Control? BuildContextWindowPopover()
    {
        if (_tokenBudget == null || _contextWindow == null) return null;

        var panel = new PanelContainer { CustomMinimumSize = new Vector2(ContextCardWidth, 0) };
        panel.AddThemeStyleboxOverride("panel", CreateContextCardBox());
        var stack = CreateContextStack();
        stack.AddChild(BuildContextHeader(_contextWindow));
        if (_contextWindow.HasPromptLine)
        {
            stack.AddChild(BuildContextPromptLabels(_contextWindow.PromptName, _contextWindow.PromptPosition, out _, out _));
        }

        stack.AddChild(BuildContextBody(_contextWindow, _tokenBudget));
        panel.AddChild(stack);
        return panel;
    }

    private static StyleBoxFlat CreateContextCardBox() =>
        GodotStyleFactory.CreateBox(PopoverBg, PopoverBorder, 8, ContextCardPadX, ContextCardPadY);

    private static VBoxContainer CreateContextStack()
    {
        var stack = new VBoxContainer();
        stack.AddThemeConstantOverride("separation", 6);
        return stack;
    }

    private static Control BuildContextHeader(ContextWindowViewModel contextWindow)
    {
        var stack = CreateContextStack();
        stack.AddChild(CreateMetricRow("Context window", PopoverTitle, GodotFonts.SemiBold, 12, contextWindow.UsageDisplay, PopoverMuted, GodotFonts.Mono));
        stack.AddChild(CreateUsageBar((float)contextWindow.BarFillWidth));
        return stack;
    }

    private static Control CreateUsageBar(float fillWidth)
    {
        var track = new Panel { CustomMinimumSize = new Vector2(0, 6), MouseFilter = MouseFilterEnum.Ignore };
        track.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(PopoverTrack, PopoverTrack, 3, 0, 0, 0));
        if (fillWidth > 0.0f)
        {
            var fill = new Panel { Position = Vector2.Zero, Size = new Vector2(fillWidth, 6), MouseFilter = MouseFilterEnum.Ignore };
            fill.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(PopoverFill, PopoverFill, 3, 0, 0, 0));
            track.AddChild(fill);
        }

        return track;
    }

    private static VBoxContainer BuildContextPromptLabels(string name, string position, out Label nameLabel, out Label positionLabel)
    {
        var labels = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        labels.AddThemeConstantOverride("separation", 0);
        nameLabel = GodotStyleFactory.CreateLabel(name, PopoverValue, 11, GodotFonts.SemiBold);
        nameLabel.ClipText = true;
        nameLabel.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        positionLabel = GodotStyleFactory.CreateLabel(position, PopoverMuted, 10);
        positionLabel.ClipText = true;
        positionLabel.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        labels.AddChild(nameLabel);
        labels.AddChild(positionLabel);
        return labels;
    }

    private static Control BuildContextBody(ContextWindowViewModel contextWindow, TokenBudgetViewModel tokenBudget)
    {
        var stack = CreateContextStack();
        var rows = contextWindow.Rows;
        for (int i = 0; i < rows.Count; i++)
        {
            var row = CreateMetricRow(rows[i].Name, PopoverMuted, null, 11, rows[i].ValueDisplay, PopoverValue, GodotFonts.MonoBold);
            var dot = new Panel { CustomMinimumSize = new Vector2(7, 7), SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore };
            Color tierColor = GodotStyleFactory.ParseHex(rows[i].ColorHex);
            dot.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBox(tierColor, tierColor, 4, 0, 0, 0));
            row.AddChild(dot);
            row.MoveChild(dot, 0);
            stack.AddChild(row);
        }

        if (!contextWindow.HasPrompt)
        {
            var empty = GodotStyleFactory.CreateLabel("Run a prompt to see what fills its context window.", PopoverEmpty, 10, GodotFonts.Italic);
            empty.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            stack.AddChild(empty);
        }

        stack.AddChild(GodotStyleFactory.CreateDivider(PopoverDivider, 2, 0));
        stack.AddChild(CreateMetricRow("Prefix cache ratio", PopoverMuted, null, 11, contextWindow.CacheRatioDisplay, PopoverTitle, GodotFonts.MonoBold));
        if (contextWindow.HasRunPeak)
        {
            stack.AddChild(CreateMetricRow("Largest in run", PopoverMuted, null, 11, contextWindow.RunPeakDisplay, PopoverTitle, GodotFonts.MonoBold));
        }

        if (tokenBudget.HasProviderUsage)
        {
            stack.AddChild(CreateMetricRow("Usage limits", PopoverMuted, null, 11, tokenBudget.ProviderUsageDisplay, GodotStyleFactory.ParseHex(tokenBudget.ProviderUsageColor), GodotFonts.MonoBold));
        }

        return stack;
    }

    private static HBoxContainer CreateMetricRow(string caption, Color captionColor, Font? captionFont, int captionSize, string value, Color valueColor, Font valueFont)
    {
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 8);
        var captionLabel = GodotStyleFactory.CreateLabel(caption, captionColor, captionSize, captionFont);
        captionLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        captionLabel.ClipText = true;
        captionLabel.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        row.AddChild(captionLabel);
        var valueLabel = GodotStyleFactory.CreateLabel(value, valueColor, 11, valueFont);
        valueLabel.HorizontalAlignment = HorizontalAlignment.Right;
        row.AddChild(valueLabel);
        return row;
    }

    private void BuildContextPopup()
    {
        _contextPopup = new PopupPanel { Name = "ContextWindowPopup", Transparent = true };
        var root = CreateContextStack();
        root.CustomMinimumSize = new Vector2(ContextCardWidth - (2 * ContextCardPadX), 0);

        _contextPinnedHeader = CreateContextStack();
        _contextPinnedBody = CreateContextStack();

        var promptLine = new HBoxContainer();
        promptLine.AddThemeConstantOverride("separation", 4);
        promptLine.AddChild(BuildContextPromptLabels(string.Empty, string.Empty, out var nameLabel, out var positionLabel));
        _contextPinnedPromptName = nameLabel;
        _contextPinnedPromptPosition = positionLabel;
        _contextPreviousBtn = CreateContextStepButton("‹", "Earlier prompt (Left)", "ContextWindow.Previous", "Earlier prompt");
        _contextNextBtn = CreateContextStepButton("›", "Later prompt (Right)", "ContextWindow.Next", "Later prompt");
        _contextLatestBtn = CreateContextStepButton("»", "Newest prompt (End)", "ContextWindow.Latest", "Newest prompt");
        promptLine.AddChild(_contextPreviousBtn);
        promptLine.AddChild(_contextNextBtn);
        promptLine.AddChild(_contextLatestBtn);
        _contextPinnedPromptLine = promptLine;

        root.AddChild(_contextPinnedHeader);
        root.AddChild(promptLine);
        root.AddChild(_contextPinnedBody);
        _contextPopup.AddChild(root);
        AddChild(_contextPopup);

        _contextPopup.PopupHide += OnContextPopupHide;
        _contextPopup.WindowInput += OnContextPopupInput;
        _contextPreviousBtn.Pressed += OnContextPreviousPressed;
        _contextNextBtn.Pressed += OnContextNextPressed;
        _contextLatestBtn.Pressed += OnContextLatestPressed;
        ApplyContextPopupTheme();
    }

    private static Button CreateContextStepButton(string text, string tooltip, string automationId, string accessibleName) =>
        new Button
        {
            Text = text,
            TooltipText = tooltip,
            CustomMinimumSize = new Vector2(20, 20),
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        }.WithAutomationId(automationId, accessibleName);

    private void DisposeContextPopup()
    {
        if (_contextPopup == null) return;

        _contextPopup.PopupHide -= OnContextPopupHide;
        _contextPopup.WindowInput -= OnContextPopupInput;
        _contextPreviousBtn!.Pressed -= OnContextPreviousPressed;
        _contextNextBtn!.Pressed -= OnContextNextPressed;
        _contextLatestBtn!.Pressed -= OnContextLatestPressed;
        if (_contextPopup.Visible) RestoreContextRingTooltip();
        _contextPopup.QueueFree();
        _contextPopup = null;
    }

    /// <summary>Colours the pinned card for the active <see cref="WpfColors"/> theme.</summary>
    private void ApplyContextPopupTheme()
    {
        if (_contextPopup == null) return;

        _contextPopup.Theme = GetWindow()?.Theme;
        _contextPopup.AddThemeStyleboxOverride("panel", CreateContextCardBox());
        _contextPinnedPromptName!.AddThemeColorOverride("font_color", PopoverValue);
        _contextPinnedPromptPosition!.AddThemeColorOverride("font_color", PopoverMuted);
        GodotStyleFactory.ApplyWpfButton(_contextPreviousBtn!, WpfButtonKind.Secondary, 0, 0);
        GodotStyleFactory.ApplyWpfButton(_contextNextBtn!, WpfButtonKind.Secondary, 0, 0);
        GodotStyleFactory.ApplyWpfButton(_contextLatestBtn!, WpfButtonKind.Secondary, 0, 0);
        if (_contextPopup.Visible) RefreshContextPopup();
    }

    private void OnContextRingPressed()
    {
        if (_contextWindow == null || _tokenBudget == null) return;
        if (_contextPopup is { Visible: true })
        {
            _contextPopup.Hide();
            return;
        }

        if (Time.GetTicksMsec() - _contextPopupHiddenAtMs < ContextReopenGuardMs) return;

        if (_contextPopup == null) BuildContextPopup();
        _contextRingTooltipText = _contextRing.TooltipText;
        _contextRing.TooltipText = string.Empty;
        RefreshContextPopup();
    }

    private void OnContextPopupHide()
    {
        _contextPopupHiddenAtMs = Time.GetTicksMsec();
        RestoreContextRingTooltip();
    }

    // The hover card is off while the pinned one is open: an empty tooltip text shows none.
    private void RestoreContextRingTooltip()
    {
        if (_contextRingTooltipText.Length == 0) return;
        _contextRing.TooltipText = _contextRingTooltipText;
        _contextRingTooltipText = string.Empty;
    }

    private void OnContextWindowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_contextPopup is { Visible: true }) RefreshContextPopup();
    }

    /// <summary>Fills the pinned card from the view model and places it above the ring (showing it when it is hidden).</summary>
    private void RefreshContextPopup()
    {
        if (_contextPopup == null || _contextWindow == null || _tokenBudget == null) return;

        ReplaceContextChildren(_contextPinnedHeader!, BuildContextHeader(_contextWindow));
        _contextPinnedPromptLine!.Visible = _contextWindow.HasPromptLine;
        _contextPinnedPromptName!.Text = _contextWindow.PromptName;
        _contextPinnedPromptPosition!.Text = _contextWindow.PromptPosition;
        _contextPreviousBtn!.Disabled = !_contextWindow.CanShowPrevious;
        _contextNextBtn!.Disabled = !_contextWindow.CanShowNext;
        _contextLatestBtn!.Disabled = !_contextWindow.CanShowNext;
        ReplaceContextChildren(_contextPinnedBody!, BuildContextBody(_contextWindow, _tokenBudget));

        Vector2 contentSize = _contextPopup.GetContentsMinimumSize();
        Rect2 anchor = _contextRing.GetGlobalRect();
        int width = (int)Math.Ceiling(Math.Max(ContextCardWidth, contentSize.X));
        int height = (int)Math.Ceiling(contentSize.Y);
        var rect = new Rect2I((int)anchor.Position.X, (int)(anchor.Position.Y - height - ContextCardOffset), width, height);
        if (_contextPopup.Visible)
        {
            _contextPopup.Position = rect.Position;
            _contextPopup.Size = rect.Size;
        }
        else
        {
            _contextPopup.Popup(rect);
        }
    }

    private static void ReplaceContextChildren(VBoxContainer container, Control content)
    {
        for (int i = container.GetChildCount() - 1; i >= 0; i--)
        {
            Node child = container.GetChild(i);
            container.RemoveChild(child);
            child.QueueFree();
        }

        container.AddChild(content);
    }

    private void OnContextPopupInput(InputEvent @event)
    {
        if (_contextWindow == null || @event is not InputEventKey { Pressed: true } keyEvent) return;

        ICommand? command = keyEvent.Keycode switch
        {
            Key.Left => _contextWindow.ShowPreviousCommand,
            Key.Right => _contextWindow.ShowNextCommand,
            Key.End => _contextWindow.ShowLatestCommand,
            _ => null
        };
        if (command == null) return;

        _contextPopup?.SetInputAsHandled();
        RunContextCommand(command);
    }

    private void OnContextPreviousPressed() => RunContextCommand(_contextWindow?.ShowPreviousCommand);

    private void OnContextNextPressed() => RunContextCommand(_contextWindow?.ShowNextCommand);

    private void OnContextLatestPressed() => RunContextCommand(_contextWindow?.ShowLatestCommand);

    private static void RunContextCommand(ICommand? command)
    {
        if (command != null && command.CanExecute(null)) command.Execute(null);
    }
}
