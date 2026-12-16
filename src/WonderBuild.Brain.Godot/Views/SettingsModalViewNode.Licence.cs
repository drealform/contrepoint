using System.ComponentModel;
using Godot;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels.Settings;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Settings › Licence (<see cref="LicenseSettingsSectionViewModel"/>, the same as the WPF tab): where the licence
/// stands, the key box with Register, Get a key, Remove, and what a key unlocks. Built in code, before About. A key
/// copied to the clipboard is picked up when the tab is shown or the app gets focus.
/// </summary>
public partial class SettingsModalViewNode : Control
{
    private const string LicencePageName = "Licence";

    private VBoxContainer? _licenceStack;
    private Label? _licenceStatusTitle;
    private Label? _licenceStatusDetail;
    private Label? _licenceMessage;
    private LineEdit? _licenceKeyInput;
    private Control? _licenceRegisterRow;
    private Button? _licenceRegisterButton;
    private Control? _licenceRemoveRow;
    private LicenseSettingsSectionViewModel? _licenceSection;

    /// <summary>Adds the Licence page before About (once, from _Ready).</summary>
    private void CreateLicenceTab()
    {
        if (_tabs.GetNodeOrNull<Control>(LicencePageName) != null) return;

        var page = new ScrollContainer { Name = LicencePageName, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        var margin = new MarginContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        margin.AddThemeConstantOverride("margin_left", 24);
        margin.AddThemeConstantOverride("margin_right", 24);
        margin.AddThemeConstantOverride("margin_top", 16);
        margin.AddThemeConstantOverride("margin_bottom", 16);
        _licenceStack = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _licenceStack.AddThemeConstantOverride("separation", 10);
        margin.AddChild(_licenceStack);
        page.AddChild(margin);

        _tabs.AddChild(page);
        if (_tabs.GetNodeOrNull<Control>("About") is { } about) _tabs.MoveChild(page, about.GetIndex());
        _tabs.TabChanged += OnLicenceTabMaybeShown;
    }

    private void OnLicenceTabMaybeShown(long tab)
    {
        if (_tabs.GetTabControl((int)tab)?.Name == LicencePageName) PickUpCopiedKey();
    }

    public override void _Notification(int what)
    {
        base._Notification(what);
        if (what == NotificationApplicationFocusIn && Visible && _tabs.GetCurrentTabControl()?.Name == LicencePageName)
        {
            PickUpCopiedKey();
        }
    }

    /// <summary>Opens on the page the caller asked for (its name, e.g. Licence from the licence reminder).</summary>
    private void SelectStartTab(string? startTab)
    {
        if (string.IsNullOrEmpty(startTab) || _tabs.GetNodeOrNull<Control>(startTab) is not { } page) return;
        if (_tabs.CurrentTab != page.GetIndex()) _tabs.CurrentTab = page.GetIndex();
        else if (startTab == LicencePageName) PickUpCopiedKey();
    }

    private void PickUpCopiedKey()
    {
        if (_licenceSection != null) _ = _licenceSection.PickUpCopiedKeyAsync();
    }

    private void PopulateLicenceTab()
    {
        ClearLicenceSubscription();
        if (_licenceStack == null) return;
        foreach (var child in _licenceStack.GetChildren())
        {
            _licenceStack.RemoveChild(child);
            child.QueueFree();
        }

        var page = _tabs.GetNodeOrNull<Control>(LicencePageName);
        _licenceSection = _viewModel?.LicenseSection;
        if (page != null) _tabs.SetTabHidden(page.GetIndex(), _licenceSection == null);
        if (_licenceSection == null) return;

        var title = new Label { Text = "Licence" };
        title.AddThemeFontOverride("font", GodotFonts.Bold);
        title.AddThemeColorOverride("font_color", WpfColors.TextBright);
        title.SetAppFontSize(18);
        _licenceStack.AddChild(title);

        // Where the licence stands: an accent bar on the left, like the About tab's manifesto card.
        var statusCard = new PanelContainer();
        var cardStyle = GodotStyleFactory.CreateBox(WpfColors.PanelBackground, WpfColors.AccentPrimary, 4, 14, 10, 0);
        cardStyle.BorderWidthLeft = 2;
        statusCard.AddThemeStyleboxOverride("panel", cardStyle);
        var statusBox = new VBoxContainer();
        statusBox.AddThemeConstantOverride("separation", 4);
        _licenceStatusTitle = Wrapped(string.Empty, WpfColors.TextBright, 14, GodotFonts.SemiBold);
        _licenceStatusDetail = Wrapped(string.Empty, WpfColors.TextSecondary, 12);
        statusBox.AddChild(_licenceStatusTitle);
        statusBox.AddChild(_licenceStatusDetail);
        statusCard.AddChild(statusBox);
        _licenceStack.AddChild(statusCard);

        // Register a key (hidden once one is registered).
        var registerBox = new VBoxContainer();
        registerBox.AddThemeConstantOverride("separation", 6);
        registerBox.AddChild(Wrapped("Licence key", WpfColors.TextSecondary, 14));
        var keyRow = new HBoxContainer();
        keyRow.AddThemeConstantOverride("separation", 8);
        _licenceKeyInput = new LineEdit
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            PlaceholderText = "CONTREPOINT-…"
        };
        _licenceKeyInput.AddThemeFontOverride("font", GodotFonts.Mono);
        _licenceKeyInput.TextChanged += text =>
        {
            if (_licenceSection != null && _licenceSection.KeyInput != text) _licenceSection.KeyInput = text;
        };
        // Enter in the key box registers, as the button does (the view model ignores a second press while busy).
        _licenceKeyInput.TextSubmitted += _ => _licenceSection?.RegisterCommand.Execute(null);
        keyRow.AddChild(_licenceKeyInput);
        _licenceRegisterButton = CommandButton("Register", WpfButtonKind.Primary, () => _licenceSection?.RegisterCommand.Execute(null));
        keyRow.AddChild(_licenceRegisterButton);
        registerBox.AddChild(keyRow);
        var getKeyRow = new HBoxContainer();
        getKeyRow.AddChild(CommandButton("Get a key (pay what you want)", WpfButtonKind.Secondary, () => _licenceSection?.GetKeyCommand.Execute(null)));
        registerBox.AddChild(getKeyRow);
        _licenceRegisterRow = registerBox;
        _licenceStack.AddChild(registerBox);

        // Remove the key (shown once one is registered).
        var removeRow = new HBoxContainer();
        removeRow.AddChild(CommandButton("Remove the key from this install", WpfButtonKind.Secondary, () => _licenceSection?.RemoveKeyCommand.Execute(null)));
        _licenceRemoveRow = removeRow;
        _licenceStack.AddChild(removeRow);

        _licenceMessage = Wrapped(string.Empty, WpfColors.AccentPrimary, 12, GodotFonts.SemiBold);
        _licenceStack.AddChild(_licenceMessage);

        _licenceStack.AddChild(Wrapped(_licenceSection.KeyBenefitsText, WpfColors.TextPrimary, 12));
        _licenceStack.AddChild(Wrapped(_licenceSection.PricingText, WpfColors.TextMuted, 11));

        _licenceSection.PropertyChanged += OnLicenceSectionChanged;
        RefreshLicenceTab();
    }

    private void OnLicenceSectionChanged(object? sender, PropertyChangedEventArgs e) =>
        Callable.From(RefreshLicenceTab).CallDeferred();

    private void RefreshLicenceTab()
    {
        if (_licenceSection == null || !IsInstanceValid(this)) return;
        if (_licenceStatusTitle != null && IsInstanceValid(_licenceStatusTitle)) _licenceStatusTitle.Text = _licenceSection.StatusTitle;
        if (_licenceStatusDetail != null && IsInstanceValid(_licenceStatusDetail)) _licenceStatusDetail.Text = _licenceSection.StatusDetail;
        if (_licenceMessage != null && IsInstanceValid(_licenceMessage))
        {
            _licenceMessage.Text = _licenceSection.Message;
            _licenceMessage.Visible = _licenceSection.HasMessage;
        }
        if (_licenceKeyInput != null && IsInstanceValid(_licenceKeyInput) && _licenceKeyInput.Text != _licenceSection.KeyInput)
        {
            _licenceKeyInput.Text = _licenceSection.KeyInput;
        }
        if (_licenceRegisterRow != null && IsInstanceValid(_licenceRegisterRow)) _licenceRegisterRow.Visible = _licenceSection.IsNotLicensed;
        if (_licenceRegisterButton != null && IsInstanceValid(_licenceRegisterButton)) _licenceRegisterButton.Disabled = _licenceSection.IsBusy;
        if (_licenceRemoveRow != null && IsInstanceValid(_licenceRemoveRow)) _licenceRemoveRow.Visible = _licenceSection.IsLicensed;
    }

    private void ClearLicenceSubscription()
    {
        if (_licenceSection != null) _licenceSection.PropertyChanged -= OnLicenceSectionChanged;
        _licenceSection = null;
    }

    private static Label Wrapped(string text, Color color, int fontSize, Font? font = null)
    {
        var label = new Label { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        label.AddThemeColorOverride("font_color", color);
        if (font != null) label.AddThemeFontOverride("font", font);
        label.SetAppFontSize(fontSize);
        return label;
    }

    private static Button CommandButton(string text, WpfButtonKind kind, System.Action onPressed)
    {
        var button = new Button { Text = text, FocusMode = FocusModeEnum.None };
        GodotStyleFactory.ApplyWpfButton(button, kind, padX: 12, padY: 4, fontSize: 12);
        button.Pressed += onPressed;
        return button;
    }
}
