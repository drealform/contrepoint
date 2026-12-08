using System.ComponentModel;
using Godot;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// The licence reminder strip (<see cref="LicenseReminderViewModel"/>, the same as WPF's): after the trial, without a
/// key, a quiet row under the historical-task banner with Get a key and Dismiss. Built in code next to that banner.
/// </summary>
public partial class BrainGodotRoot
{
    private PanelContainer? _licenceReminder;
    private Label? _licenceReminderText;
    private Button[] _licenceReminderButtons = System.Array.Empty<Button>();
    private LicenseReminderViewModel? _subscribedReminder;

    private void BindLicenceReminder(LicenseReminderViewModel? reminder)
    {
        UnbindLicenceReminder();
        if (reminder == null) return;

        EnsureLicenceReminderStrip(reminder);
        _subscribedReminder = reminder;
        _subscribedReminder.PropertyChanged += OnLicenceReminderChanged;
        SyncLicenceReminder();
    }

    private void UnbindLicenceReminder()
    {
        if (_subscribedReminder != null) _subscribedReminder.PropertyChanged -= OnLicenceReminderChanged;
        _subscribedReminder = null;
        if (_licenceReminder != null && IsInstanceValid(_licenceReminder)) _licenceReminder.Visible = false;
    }

    private void OnLicenceReminderChanged(object? sender, PropertyChangedEventArgs e) =>
        Callable.From(SyncLicenceReminder).CallDeferred();

    private void SyncLicenceReminder()
    {
        if (_licenceReminder == null || !IsInstanceValid(_licenceReminder)) return;
        _licenceReminder.Visible = _subscribedReminder?.IsVisible == true;
    }

    private void EnsureLicenceReminderStrip(LicenseReminderViewModel reminder)
    {
        if (_licenceReminder != null && IsInstanceValid(_licenceReminder)) return;

        var strip = new PanelContainer { Name = "LicenceReminder", Visible = false };

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 6);
        var text = new Label
        {
            Text = reminder.Text,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            VerticalAlignment = VerticalAlignment.Center
        };
        text.SetAppFontSize(12);
        row.AddChild(text);
        var getKey = ReminderButton("Get a key", "LicenceReminder.GetKey", () => _subscribedReminder?.GetKeyCommand.Execute(null));
        var dismiss = ReminderButton("Dismiss", "LicenceReminder.Dismiss", () => _subscribedReminder?.DismissCommand.Execute(null));
        row.AddChild(getKey);
        row.AddChild(dismiss);
        strip.AddChild(row);

        // Right under the historical-task banner, in the same column.
        _historicalBanner.AddSibling(strip);
        _licenceReminder = strip;
        _licenceReminderText = text;
        _licenceReminderButtons = new[] { getKey, dismiss };
        ApplyLicenceReminderTheme();
    }

    /// <summary>Colours from the current theme (when built and on every theme switch, from ApplyShellTheme).</summary>
    private void ApplyLicenceReminderTheme()
    {
        if (_licenceReminder == null || !IsInstanceValid(_licenceReminder)) return;

        // A light accent tint over the panel, so the strip stands out from the task strip without shouting.
        var tint = WpfColors.PanelBackground.Lerp(WpfColors.AccentPrimary, 0.14f);
        var edge = WpfColors.PanelBackground.Lerp(WpfColors.AccentPrimary, 0.45f);
        var style = GodotStyleFactory.CreateBox(tint, edge, 0, 12, 5, 0);
        style.BorderWidthBottom = 1;
        _licenceReminder.AddThemeStyleboxOverride("panel", style);

        if (_licenceReminderText != null && IsInstanceValid(_licenceReminderText))
        {
            _licenceReminderText.AddThemeColorOverride("font_color", WpfColors.TextPrimary);
        }
        foreach (var button in _licenceReminderButtons)
        {
            if (IsInstanceValid(button)) GodotStyleFactory.ApplyWpfButton(button, WpfButtonKind.Secondary, padX: 10, padY: 1, fontSize: 11);
        }
    }

    private static Button ReminderButton(string text, string automationId, System.Action onPressed)
    {
        var button = new Button { Text = text, FocusMode = Control.FocusModeEnum.None, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
        button.SetMeta("automation_id", automationId);
        button.Pressed += onPressed;
        return button;
    }
}
