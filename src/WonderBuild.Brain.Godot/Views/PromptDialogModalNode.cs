using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using WonderBuild.Brain.Godot.Common;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Theme-aware modal dialog overlay for confirmations, choices, and instance conflicts,
/// replacing Godot's unstyled native ConfirmationDialog / AcceptDialog popups.
/// </summary>
public sealed partial class PromptDialogModalNode : Control
{
    private const float MinCardWidth = 240f;
    private const float MinBodyHeight = 32f;
    private const float MaxBodyHeightCap = 380f;
    private const int MessageFontSize = 13;

    private readonly List<Action> _buttonTeardowns = new();
    private ColorRect _backdrop = null!;
    private PanelContainer _modalCard = null!;
    private PanelContainer _glyphBadge = null!;
    private Label _glyphLabel = null!;
    private Label _titleLabel = null!;
    private Button _closeBtn = null!;
    private ColorRect _divider = null!;
    private ScrollContainer _messageScroll = null!;
    private Label _messageLabel = null!;

    // A choice's "don't ask again" box, under the message; hidden unless the question has one.
    private CheckBox _checkBox = null!;
    private string? _openCheckLabel;
    private HBoxContainer _footerRow = null!;

    private bool _allowEscape;
    private bool _isWarningStyle;
    private float _preferredWidth = 460f;
    private string _currentMessage = string.Empty;
    private Action? _onEscapeCancel;
    private Action? _onPendingAbort;

    // INVARIANT: a question is answered by the user or by its own cancellation, never by another question. One asked
    // while another is shown waits its turn (WPF stacks its modal windows to the same effect); replacing the shown one
    // answered it "no" for the user, who was never asked.
    private sealed record WaitingDialog(Func<bool> Open, Action Abort);
    private readonly Queue<WaitingDialog> _waiting = new();
    private bool _isShowing;

    public override void _Ready()
    {
        BuildUiHierarchy();
        Resized += OnViewportResized;
    }

    public override void _ExitTree()
    {
        Resized -= OnViewportResized;
        if (_closeBtn != null) _closeBtn.Pressed -= OnClosePressed;
        CancelPending();
        ClearFooterButtons();
        base._ExitTree();
    }

    public override void _Input(InputEvent @event)
    {
        if (!Visible || @event is not InputEventKey { Pressed: true, Echo: false } keyEvent)
        {
            return;
        }

        if (keyEvent.Keycode == Key.Escape)
        {
            GetViewport().SetInputAsHandled();
            if (_allowEscape)
            {
                _onEscapeCancel?.Invoke();
            }
        }
    }

    public Task<bool> ShowConfirmAsync(
        string title,
        string message,
        CancellationToken ct,
        string? confirmText = null,
        string? cancelText = null,
        bool? isDestructive = null,
        string automationId = "ConfirmationDialog")
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(message);

        if (ct.IsCancellationRequested)
        {
            return Task.FromResult(false);
        }

        bool destructive = isDestructive ?? IsDestructiveTitle(title);
        string resolvedConfirm = confirmText ?? InferConfirmVerb(title);
        string resolvedCancel = cancelText ?? "Cancel";

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool shown = false;
        CancellationTokenRegistration registration = default;

        void Resolve(bool accepted)
        {
            if (tcs.Task.IsCompleted) return;
            registration.Dispose();
            tcs.TrySetResult(accepted);
            if (shown) CloseModalState();
        }

        // Registered at once, so a question still waiting its turn is cancelled without ever being shown.
        if (ct.CanBeCanceled)
        {
            registration = ct.Register(() => Callable.From(() => Resolve(false)).CallDeferred());
        }

        bool Open()
        {
            if (tcs.Task.IsCompleted) return false;
            shown = true;
            _onPendingAbort = () => Resolve(false);
            _onEscapeCancel = () => Resolve(false);
            _allowEscape = true;
            _isWarningStyle = destructive;
            _preferredWidth = 460f;

            var descriptors = new ButtonDescriptor[]
            {
                new(resolvedCancel, WpfButtonKind.Secondary, IsDefault: false, () => Resolve(false)),
                new(resolvedConfirm, destructive ? WpfButtonKind.Danger : WpfButtonKind.Primary, IsDefault: true, () => Resolve(true))
            };

            OpenInternal(title, message, automationId, descriptors);
            return true;
        }

        ShowOrQueue(new WaitingDialog(Open, () => Resolve(false)));
        return tcs.Task;
    }

    /// <summary>
    /// <see cref="ShowChoiceAsync"/> with a checkbox under the message (unticked at first): the button chosen and
    /// whether the box was ticked when it was pressed.
    /// </summary>
    public async Task<(int Choice, bool Checked)> ShowChoiceWithCheckAsync(
        string title, string message, IReadOnlyList<string> choices, string checkLabel, CancellationToken ct)
    {
        bool ticked = false;
        int choice = await ShowChoiceAsync(title, message, choices, ct, checkLabel: checkLabel, onChecked: value => ticked = value);
        return (choice, ticked);
    }

    public Task<int> ShowChoiceAsync(
        string title,
        string message,
        IReadOnlyList<string> choices,
        CancellationToken ct,
        bool allowEscape = false,
        bool isWarning = false,
        string automationId = "ChoiceDialog",
        float preferredWidth = 560f,
        string? checkLabel = null,
        Action<bool>? onChecked = null)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(choices);
        if (choices.Count == 0) throw new ArgumentException("A choice dialog needs at least one choice.", nameof(choices));

        if (ct.IsCancellationRequested)
        {
            return Task.FromCanceled<int>(ct);
        }

        int cancelIndex = choices.Count - 1;
        var tcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool shown = false;
        CancellationTokenRegistration registration = default;

        void Resolve(int index)
        {
            if (tcs.Task.IsCompleted) return;
            registration.Dispose();
            // Read before the dialog closes: the box belongs to whichever question is shown next.
            if (shown && checkLabel != null) onChecked?.Invoke(IsInstanceValid(_checkBox) && _checkBox.ButtonPressed);
            tcs.TrySetResult(index);
            if (shown) CloseModalState();
        }

        void Cancel()
        {
            if (tcs.Task.IsCompleted) return;
            registration.Dispose();
            tcs.TrySetCanceled(ct);
            if (shown) CloseModalState();
        }

        // Registered at once, so a question still waiting its turn is cancelled without ever being shown.
        if (ct.CanBeCanceled)
        {
            registration = ct.Register(() => Callable.From(Cancel).CallDeferred());
        }

        bool Open()
        {
            if (tcs.Task.IsCompleted) return false;
            shown = true;
            _openCheckLabel = checkLabel;
            _onPendingAbort = () => Resolve(cancelIndex);
            _onEscapeCancel = () => Resolve(cancelIndex);
            _allowEscape = allowEscape;
            _isWarningStyle = isWarning;
            _preferredWidth = preferredWidth;

            var descriptors = new ButtonDescriptor[choices.Count];
            for (int i = 0; i < choices.Count; i++)
            {
                int captured = i;
                string text = choices[i];
                WpfButtonKind kind;
                if (i == 0)
                {
                    kind = WpfButtonKind.Primary;
                }
                else if (i == cancelIndex && IsDangerChoiceText(text))
                {
                    kind = WpfButtonKind.Danger;
                }
                else
                {
                    kind = WpfButtonKind.Secondary;
                }

                descriptors[i] = new ButtonDescriptor(text, kind, IsDefault: i == 0, () => Resolve(captured));
            }

            OpenInternal(title, message, automationId, descriptors);
            return true;
        }

        ShowOrQueue(new WaitingDialog(Open, () => Resolve(cancelIndex)));
        return tcs.Task;
    }

    public void CancelPending()
    {
        AbortPending();
    }

    /// <summary>Answers the shown question and every waiting one with its cancel answer (the node is leaving the tree).</summary>
    private void AbortPending()
    {
        var waiting = _waiting.ToArray();
        _waiting.Clear();
        var abort = _onPendingAbort;
        _onPendingAbort = null;
        abort?.Invoke();
        foreach (var dialog in waiting) dialog.Abort();
    }

    /// <summary>Shows <paramref name="dialog"/> now, or after the questions asked before it.</summary>
    private void ShowOrQueue(WaitingDialog dialog)
    {
        if (_isShowing)
        {
            _waiting.Enqueue(dialog);
            return;
        }

        _isShowing = dialog.Open();
    }

    private void CloseModalState()
    {
        _onPendingAbort = null;
        _onEscapeCancel = null;
        ClearFooterButtons();
        Visible = false;
        _isShowing = false;
        // The next question that was not cancelled while it waited.
        while (!_isShowing && _waiting.TryDequeue(out var next)) _isShowing = next.Open();
    }

    private void OpenInternal(string title, string message, string automationId, ButtonDescriptor[] descriptors)
    {
        this.WithAutomationId(automationId, title);
        _currentMessage = message;

        ApplyTheme();

        _glyphLabel.Text = _isWarningStyle ? "⚠" : "◈";
        _titleLabel.Text = title;
        _titleLabel.TooltipText = title;
        _closeBtn.Visible = _allowEscape;
        _messageLabel.Text = message;
        // Only the question that opened with a label shows the box, always unticked.
        _checkBox.Visible = !string.IsNullOrWhiteSpace(_openCheckLabel);
        _checkBox.Text = _openCheckLabel ?? string.Empty;
        _checkBox.ButtonPressed = false;
        _openCheckLabel = null;

        Button? defaultButton = BuildFooterButtons(descriptors);
        UpdateResponsiveSizing();

        Visible = true;
        MoveToFront();
        GodotVfxHelper.PlayPopIn(_modalCard, 0.16);
        defaultButton?.GrabFocus();
    }

    private void BuildUiHierarchy()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        Visible = false;

        _backdrop = new ColorRect
        {
            Color = new Color(0.02f, 0.03f, 0.05f, 0.78f),
            MouseFilter = MouseFilterEnum.Ignore,
            Material = GodotVfxHelper.AreEffectsEnabled ? GodotShaderLibrary.CreateSpotlightBackdropMaterial() : null
        };
        AddChild(_backdrop);
        _backdrop.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        var center = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        AddChild(center);
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        _modalCard = new PanelContainer();
        center.AddChild(_modalCard);

        var rootVBox = new VBoxContainer();
        rootVBox.AddThemeConstantOverride("separation", 14);
        _modalCard.AddChild(rootVBox);

        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", 10);
        rootVBox.AddChild(header);

        _glyphBadge = new PanelContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
        _glyphLabel = new Label
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        _glyphLabel.AddThemeFontOverride("font", GodotFonts.Bold);
        _glyphLabel.SetAppFontSize(13);
        _glyphBadge.AddChild(_glyphLabel);
        header.AddChild(_glyphBadge);

        _titleLabel = new Label
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            VerticalAlignment = VerticalAlignment.Center,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        _titleLabel.AddThemeFontOverride("font", GodotFonts.Bold);
        _titleLabel.SetAppFontSize(15);
        header.AddChild(_titleLabel);

        _closeBtn = new Button
        {
            Text = "✕",
            CustomMinimumSize = new Vector2(26, 26),
            FocusMode = FocusModeEnum.None,
            TooltipText = "Cancel (Esc)"
        };
        _closeBtn.Pressed += OnClosePressed;
        header.AddChild(_closeBtn);

        _divider = new ColorRect { CustomMinimumSize = new Vector2(0, 1), MouseFilter = MouseFilterEnum.Ignore };
        rootVBox.AddChild(_divider);

        _messageScroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        rootVBox.AddChild(_messageScroll);

        _messageLabel = new Label
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        _messageLabel.SetAppFontSize(MessageFontSize);
        _messageLabel.AddThemeConstantOverride("line_spacing", 4);
        _messageLabel.EnableTextContextMenu();
        _messageScroll.AddChild(_messageLabel);

        _checkBox = new CheckBox { Visible = false, FocusMode = FocusModeEnum.All, AutowrapMode = TextServer.AutowrapMode.WordSmart }.WithAutomationId("ChoiceDialog.Check");
        _checkBox.SetAppFontSize(MessageFontSize);
        rootVBox.AddChild(_checkBox);

        _footerRow = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        _footerRow.AddThemeConstantOverride("separation", 8);
        rootVBox.AddChild(_footerRow);
    }

    private void ApplyTheme()
    {
        var palette = CelestialThemePalette.Get(UserSettingsManager.Instance.Current.GraphTheme);
        var defaultBorder = GodotStyleFactory.ParseHex(palette.CardBorderColorHex, WpfColors.BorderControl);
        var accentBorder = _isWarningStyle
            ? WpfColors.AccentWarning
            : defaultBorder.Lerp(WpfColors.AccentPrimary, 0.35f);

        var cardStyle = GodotStyleFactory.CreateCardStyle(
            palette,
            bgOverride: WpfColors.PanelBackground,
            borderOverride: accentBorder,
            borderWidth: 1,
            cornerRadius: 8,
            padX: 22,
            padY: 18);
        cardStyle.ShadowColor = new Color(0f, 0f, 0f, 0.55f);
        cardStyle.ShadowSize = 14;
        _modalCard.AddThemeStyleboxOverride("panel", cardStyle);

        var glyphColor = _isWarningStyle ? WpfColors.AccentWarning : WpfColors.AccentPrimary;
        var badgeBg = new Color(glyphColor.R, glyphColor.G, glyphColor.B, 0.14f);
        var badgeBorder = new Color(glyphColor.R, glyphColor.G, glyphColor.B, 0.45f);
        _glyphBadge.AddThemeStyleboxOverride("panel", GodotStyleFactory.CreateBadgeStyle(badgeBg, badgeBorder, cornerRadius: 5, padX: 7, padY: 2));
        _glyphLabel.AddThemeColorOverride("font_color", glyphColor);

        _titleLabel.AddThemeColorOverride("font_color", WpfColors.TextBright);
        GodotStyleFactory.ApplyWpfButton(_closeBtn, WpfButtonKind.Ghost, padX: 0, padY: 0, cornerRadius: 4, fontSize: 12, font: GodotFonts.Bold);

        _divider.Color = WpfColors.BorderSubtle;
        _messageLabel.AddThemeColorOverride("font_color", WpfColors.TextSecondary);
    }

    /// <summary>Builds the footer; returns the button that takes the focus when the dialog opens.</summary>
    private Button? BuildFooterButtons(ButtonDescriptor[] descriptors)
    {
        ClearFooterButtons();
        Button? defaultButton = null;
        Button? safeButton = null;
        bool defaultIsDanger = false;

        var focusStyle = GodotStyleFactory.CreateBox(Colors.Transparent, WpfColors.AccentLight, cornerRadius: 4, padX: 16, padY: 6, borderWidth: 1);

        for (int i = 0; i < descriptors.Length; i++)
        {
            var desc = descriptors[i];
            var btn = new Button
            {
                Text = desc.Text,
                CustomMinimumSize = new Vector2(92, 32)
            };
            GodotStyleFactory.ApplyWpfButton(
                btn,
                desc.Kind,
                padX: 16,
                padY: 6,
                cornerRadius: 4,
                fontSize: 12,
                font: desc.IsDefault ? GodotFonts.Bold : GodotFonts.SemiBold);
            btn.AddThemeStyleboxOverride("focus", focusStyle);

            void OnPressed() => desc.OnPressed();
            btn.Pressed += OnPressed;
            Action vfxTeardown = GodotVfxHelper.AttachButtonJuice(btn);
            _buttonTeardowns.Add(() =>
            {
                if (GodotObject.IsInstanceValid(btn))
                {
                    btn.Pressed -= OnPressed;
                }
                vfxTeardown();
            });

            _footerRow.AddChild(btn);
            if (desc.IsDefault)
            {
                defaultButton = btn;
                defaultIsDanger = desc.Kind == WpfButtonKind.Danger;
            }
            else if (safeButton == null && desc.Kind != WpfButtonKind.Danger)
            {
                safeButton = btn;
            }
        }

        // A destructive confirm stays the default (bold) but does not take the focus: a stray Enter or Space keeps the data.
        return defaultIsDanger && safeButton != null ? safeButton : defaultButton;
    }

    private void ClearFooterButtons()
    {
        for (int i = 0; i < _buttonTeardowns.Count; i++)
        {
            _buttonTeardowns[i].Invoke();
        }
        _buttonTeardowns.Clear();

        if (_footerRow == null) return;
        foreach (Node child in _footerRow.GetChildren())
        {
            _footerRow.RemoveChild(child);
            child.QueueFree();
        }
    }

    private void UpdateResponsiveSizing()
    {
        Vector2 viewportSize = GetViewportRect().Size;
        if (viewportSize.X <= 0f || viewportSize.Y <= 0f) return;

        float cardWidth = Math.Clamp(viewportSize.X - 32f, MinCardWidth, _preferredWidth);
        float maxBodyHeight = Math.Clamp(viewportSize.Y * 0.45f, 96f, MaxBodyHeightCap);

        _modalCard.CustomMinimumSize = new Vector2(cardWidth, 0f);

        Font font = _messageLabel.GetThemeFont("font") ?? ThemeDB.FallbackFont;
        int fontSize = _messageLabel.GetThemeFontSize("font_size");
        if (fontSize <= 0) fontSize = MessageFontSize;
        float textWidth = Math.Max(160f, cardWidth - 48f);
        Vector2 measured = font.GetMultilineStringSize(_currentMessage, HorizontalAlignment.Left, textWidth, fontSize);
        float lineHeight = Math.Max(1f, font.GetHeight(fontSize));
        int lines = Math.Max(1, (int)Math.Ceiling(measured.Y / lineHeight));
        float estimatedHeight = Math.Clamp(measured.Y + ((lines - 1) * 4f) + 12f, MinBodyHeight, maxBodyHeight);
        _messageScroll.CustomMinimumSize = new Vector2(0f, estimatedHeight);

        Callable.From(FitBodyHeight).CallDeferred();
    }

    private void FitBodyHeight()
    {
        if (!Visible || !IsInstanceValid(_messageLabel) || !IsInstanceValid(_messageScroll)) return;
        if (_messageLabel.Size.X < 100f) return;

        Vector2 viewportSize = GetViewportRect().Size;
        float maxBodyHeight = Math.Clamp(viewportSize.Y * 0.45f, 96f, MaxBodyHeightCap);
        float targetHeight = Math.Clamp(_messageLabel.GetCombinedMinimumSize().Y + 4f, MinBodyHeight, maxBodyHeight);
        _messageScroll.CustomMinimumSize = new Vector2(0f, targetHeight);
    }

    private void OnViewportResized()
    {
        if (Visible)
        {
            UpdateResponsiveSizing();
        }
    }

    private void OnClosePressed()
    {
        if (_allowEscape)
        {
            _onEscapeCancel?.Invoke();
        }
    }

    private static bool IsDestructiveTitle(string title) =>
        title.Contains("Exit", StringComparison.OrdinalIgnoreCase) ||
        title.Contains("Delete", StringComparison.OrdinalIgnoreCase) ||
        title.Contains("Revert", StringComparison.OrdinalIgnoreCase) ||
        title.Contains("Discard", StringComparison.OrdinalIgnoreCase) ||
        title.Contains("Reset", StringComparison.OrdinalIgnoreCase) ||
        title.Contains("Clear", StringComparison.OrdinalIgnoreCase) ||
        title.Contains("Remove", StringComparison.OrdinalIgnoreCase) ||
        title.Contains("Overwrite", StringComparison.OrdinalIgnoreCase) ||
        title.Contains("Cancel", StringComparison.OrdinalIgnoreCase);

    private static string InferConfirmVerb(string title)
    {
        if (title.Contains("Exit", StringComparison.OrdinalIgnoreCase)) return "Exit";
        if (title.Contains("Delete", StringComparison.OrdinalIgnoreCase)) return "Delete";
        if (title.Contains("Revert", StringComparison.OrdinalIgnoreCase)) return "Revert";
        if (title.Contains("Discard", StringComparison.OrdinalIgnoreCase)) return "Discard";
        if (title.Contains("Reset", StringComparison.OrdinalIgnoreCase)) return "Reset";
        if (title.Contains("Clear", StringComparison.OrdinalIgnoreCase)) return "Clear";
        return "Confirm";
    }

    private static bool IsDangerChoiceText(string text) =>
        text.Contains("Exit", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("Quit", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("Delete", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("Discard", StringComparison.OrdinalIgnoreCase);

    private readonly record struct ButtonDescriptor(string Text, WpfButtonKind Kind, bool IsDefault, Action OnPressed);
}
