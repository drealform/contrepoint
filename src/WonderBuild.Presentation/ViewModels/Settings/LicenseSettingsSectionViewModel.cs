using System;
using System.Linq;
using System.Threading.Tasks;
using Serilog;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Licensing;
using WonderBuild.Presentation.Services;

namespace WonderBuild.Presentation.ViewModels.Settings;

/// <summary>
/// Settings › Licence, the same in both shells: where the licence stands, the key box, Get a key (the Polar checkout,
/// pay what you want, $0 included) and what a key unlocks. A key copied to the clipboard is picked up when the window
/// gets focus (<see cref="PickUpCopiedKeyAsync"/>); it is registered only when the user presses Register.
/// </summary>
[GenViewModel]
public sealed partial class LicenseSettingsSectionViewModel : ViewModelBase, ISettingsSectionViewModel
{
    private readonly LicenseService _license;
    private readonly IExternalBrowserService _browser;
    private readonly IClipboardService? _clipboard;
    private readonly IUiDispatcher? _dispatcher;

    public LicenseSettingsSectionViewModel(
        LicenseService license,
        IExternalBrowserService? browser = null,
        IClipboardService? clipboard = null,
        IUiDispatcher? dispatcher = null)
    {
        _license = license ?? throw new ArgumentNullException(nameof(license));
        _browser = browser ?? new SafeExternalBrowserService();
        _clipboard = clipboard;
        _dispatcher = dispatcher;
        _license.Changed += OnLicenseChanged;
    }

    public string SectionTitle => "Licence";

    /// <summary>The key typed or pasted; Register checks it with Polar.</summary>
    [GenProp]
    private string _keyInput = string.Empty;

    /// <summary>What the last Register or Remove did, or why it could not; empty when there is nothing to say.</summary>
    [GenProp]
    [AlsoNotify(nameof(HasMessage))]
    private string _message = string.Empty;

    [GenProp]
    private bool _isBusy;

    public bool HasMessage => !string.IsNullOrEmpty(Message);

    public bool IsLicensed => _license.IsLicensed;

    public bool IsNotLicensed => !_license.IsLicensed;

    public string StatusTitle => _license.Status switch
    {
        LicenseStatus.Licensed => $"Registered (key …{_license.KeyTail})",
        LicenseStatus.Trial => _license.TrialDaysLeft == 1 ? "Trial: 1 day left" : $"Trial: {_license.TrialDaysLeft} days left",
        _ => "Trial over"
    };

    public string StatusDetail => _license.Status switch
    {
        LicenseStatus.Licensed => "Thank you. The key benefits are unlocked on this install, for good: the key is not checked again.",
        LicenseStatus.Trial => "Everything works during the trial. A key, $0 included, unlocks the key benefits and ends the reminder that follows the trial.",
        _ => "Everything still works: nothing in your work is ever locked. A key, $0 included, unlocks the key benefits and ends the reminder."
    };

    /// <summary>What any key unlocks, named as the theme pickers name it.</summary>
    public string KeyBenefitsText =>
        $"Key benefits: the {Join(KeyBenefits.GraphThemes.Select(t => CelestialThemePalette.Get(t).DisplayName))} themes " +
        $"and the {Join(KeyBenefits.SoundThemes.Select(t => SettingPropertyInspector.Humanize(t.ToString())))} sounds.";

    public string PricingText =>
        "Pay what you want: suggested $15, $0 is fine. A payment supports Contrepoint's development; it does not buy " +
        "support or guaranteed fixes and updates. Only the key is sent to Polar, once, when you register it.";

    [GenCommand(Name = "GetKeyCommand")]
    private void GetKey() => _browser.OpenUrl(PolarLicenseValidator.CheckoutUrl);

    [GenCommand(Name = "RegisterCommand")]
    private async Task RegisterAsync()
    {
        if (IsBusy) return;
        if (!LicenseService.LooksLikeKey(KeyInput))
        {
            Message = "That is not a Contrepoint licence key: it starts with CONTREPOINT- (copy it from your order email or Polar's customer portal).";
            return;
        }

        IsBusy = true;
        Message = "Checking the key with Polar…";
        try
        {
            var result = await _license.RegisterAsync(KeyInput);
            await OnUiAsync(() =>
            {
                Message = result switch
                {
                    LicenseActivation.Registered => "Registered. The key benefits are unlocked; pick them in General and Audio.",
                    LicenseActivation.Rejected => "Polar does not know this key, or it was revoked. Check it against your order email.",
                    LicenseActivation.Unreachable => "Polar could not be reached. Nothing changed; try again when you are online.",
                    _ => "That is not a Contrepoint licence key."
                };
                if (result == LicenseActivation.Registered) KeyInput = string.Empty;
                RefreshStatus();
            });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[License] Registering a key failed.");
            await OnUiAsync(() => Message = "The key could not be registered. Nothing changed; try again.");
        }
        finally
        {
            await OnUiAsync(() => IsBusy = false);
        }
    }

    [GenCommand(Name = "RemoveKeyCommand")]
    private async Task RemoveKeyAsync()
    {
        await _license.RemoveKeyAsync();
        await OnUiAsync(() =>
        {
            Message = "The key was removed from this install. The key benefits are back to the free themes.";
            RefreshStatus();
        });
    }

    /// <summary>
    /// The window got focus: a Contrepoint key on the clipboard fills the empty key box (not registered until Register).
    /// Only text shaped like a key is taken; anything else on the clipboard is left alone and never kept.
    /// </summary>
    public async Task PickUpCopiedKeyAsync()
    {
        if (_clipboard == null || IsLicensed || IsBusy || !string.IsNullOrWhiteSpace(KeyInput)) return;
        string text;
        try
        {
            text = (await _clipboard.GetTextAsync())?.Trim() ?? string.Empty;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "[License] The clipboard could not be read.");
            return;
        }

        if (!LicenseService.LooksLikeKey(text)) return;
        await OnUiAsync(() =>
        {
            KeyInput = text;
            Message = "A licence key was found on the clipboard. Press Register to check it.";
        });
    }

    public void LoadFrom(UserSettings settings) => RefreshStatus();

    public void SaveTo(UserSettings settings)
    {
    }

    public void ResetToDefaults()
    {
        // The licence is not a setting: Reset leaves a registered key and the trial alone.
    }

    private void OnLicenseChanged() => _ = OnUiAsync(RefreshStatus);

    private void RefreshStatus()
    {
        OnPropertyChanged(nameof(IsLicensed));
        OnPropertyChanged(nameof(IsNotLicensed));
        OnPropertyChanged(nameof(StatusTitle));
        OnPropertyChanged(nameof(StatusDetail));
    }

    private Task OnUiAsync(Action action) => _dispatcher?.InvokeAsync(action) ?? RunNow(action);

    private static Task RunNow(Action action)
    {
        action();
        return Task.CompletedTask;
    }

    private static string Join(System.Collections.Generic.IEnumerable<string> names)
    {
        var list = names.ToList();
        return list.Count <= 1 ? string.Concat(list) : string.Join(", ", list.Take(list.Count - 1)) + " and " + list[^1];
    }
}
