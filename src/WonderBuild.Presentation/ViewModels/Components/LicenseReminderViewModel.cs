using System;
using WonderBuild.Core.Attributes;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Licensing;

namespace WonderBuild.Presentation.ViewModels.Components;

/// <summary>
/// The reminder after the 14-day trial, without a key: a quiet strip with Get a key and Dismiss. Dismiss hides it for a
/// day; it never blocks anything and never shows during the trial or with a key.
/// </summary>
[GenViewModel]
public sealed partial class LicenseReminderViewModel : ViewModelBase
{
    private readonly LicenseService _license;
    private readonly IExternalBrowserService _browser;
    private readonly IUiDispatcher? _dispatcher;

    public LicenseReminderViewModel(LicenseService license, IExternalBrowserService browser, IUiDispatcher? dispatcher = null)
    {
        _license = license ?? throw new ArgumentNullException(nameof(license));
        _browser = browser ?? throw new ArgumentNullException(nameof(browser));
        _dispatcher = dispatcher;
        _license.Changed += Refresh;
        _isVisible = _license.ShouldShowReminder;
    }

    [GenProp]
    private bool _isVisible;

    public string Text =>
        "Your 14-day trial of Contrepoint is over, and everything keeps working. If it helps your work, a licence key " +
        "(pay what you want, $0 is fine) supports it and unlocks the key benefits.";

    /// <summary>Asks the main window to open Settings › Licence, where the bought key is pasted (or picked up).</summary>
    public event Action? LicenceTabRequested;

    /// <summary>Opens the checkout and Settings › Licence, so the key copied there is filled in on coming back.</summary>
    [GenCommand(Name = "GetKeyCommand")]
    private void GetKey()
    {
        _browser.OpenUrl(PolarLicenseValidator.CheckoutUrl);
        LicenceTabRequested?.Invoke();
    }

    [GenCommand(Name = "DismissCommand")]
    private void Dismiss() => _license.DismissReminder();

    /// <summary>Checks again (the app got focus, a day passed, a key was registered).</summary>
    public void Refresh()
    {
        if (_dispatcher != null) _dispatcher.Invoke(() => IsVisible = _license.ShouldShowReminder);
        else IsVisible = _license.ShouldShowReminder;
    }
}
