using System;
using System.Text.RegularExpressions;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Hands.Host.Brain;

/// <summary>
/// Whether the running app is the one this extension version starts (VS Code Hands: appVersionCheck.ts). Each
/// extension version starts the app of its own version, but an app that already runs is kept: after an extension
/// update the user would keep the old app without knowing. The app says its version in host/getInfo; an app that says
/// nothing is older than that. Development builds (either version empty or a placeholder) are never compared.
/// </summary>
public static class StaleAppCheck
{
    /// <summary>The button of the warning: closes the running app the normal way, then opens it as Ctrl+Alt+D does.</summary>
    public const string ReopenAction = "Close and reopen";

    private static readonly Regex Placeholder = new(@"^0\.0\.0(\.0)?([-+].*)?$|dev", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>A development build's version: none, or a 0.0.0 / dev placeholder.</summary>
    public static bool IsDevVersion(string? version)
    {
        string v = (version ?? "").Trim();
        return v.Length == 0 || Placeholder.IsMatch(v);
    }

    /// <summary>
    /// The warning to show when the running app is older than this extension, or null. <paramref name="app"/> is null
    /// when the app described nothing (an older app). A newer app is not warned about: reopening would start this
    /// extension's older version. A different protocol always warns, with the stronger wording.
    /// </summary>
    public static string? Warning(string? extensionVersion, int extensionProtocol, HostInfoRequest? app, string shortcut = "Ctrl+Alt+D")
    {
        string ext = (extensionVersion ?? "").Trim();
        if (IsDevVersion(ext)) return null;
        string? appVersion = app?.AppVersion?.Trim();
        if (app?.AppVersion != null && IsDevVersion(appVersion)) return null;

        bool protocolDiffers = app?.ProtocolVersion is int protocol && protocol != extensionProtocol;
        bool older = appVersion == null || AppRelease.CompareVersions(appVersion, ext) < 0;
        if (!older && !protocolDiffers) return null;

        string running = appVersion ?? "an older version";
        string stronger = protocolDiffers ? ", and some features may not work until you reopen it" : "";
        return $"Contrepoint {ext} is installed, but the running app is {running}{stronger}. " +
               $"Close the app and open it again ({shortcut}) to use {ext}.";
    }
}

/// <summary>The warning for an app the user set by path, which Hands cannot update.</summary>
public static class UserSetAppCheck
{
    /// <summary>
    /// Null unless the app speaks another protocol than this extension: its version is the user's business, but a
    /// protocol change means features may fail. <paramref name="app"/> is null when the app described nothing.
    /// </summary>
    public static string? Warning(int extensionProtocol, HostInfoRequest? app)
    {
        if (app?.ProtocolVersion is not int protocol || protocol == extensionProtocol) return null;
        return $"The Contrepoint app set by path speaks protocol {protocol}, this extension {extensionProtocol}: " +
               "some features may not work until you update that app.";
    }
}

/// <summary>Shows the stale-app warning at most once per connection.</summary>
public sealed class StaleAppNotice
{
    private readonly string? _extensionVersion;
    private readonly int _extensionProtocol;
    private readonly Action<string, HostInfoRequest?> _show;
    private readonly object _gate = new();
    private bool _warned;

    public StaleAppNotice(string? extensionVersion, int extensionProtocol, Action<string, HostInfoRequest?> show)
    {
        _extensionVersion = extensionVersion;
        _extensionProtocol = extensionProtocol;
        _show = show;
    }

    /// <summary>A Brain connected: the next host/getInfo may warn again.</summary>
    public void Connected()
    {
        lock (_gate) _warned = false;
    }

    /// <summary>The app's host/getInfo: what it said about itself, or null from an older app.</summary>
    public void AppDescribed(HostInfoRequest? app)
    {
        string? message = StaleAppCheck.Warning(_extensionVersion, _extensionProtocol, app);
        if (message == null) return;
        lock (_gate)
        {
            if (_warned) return;
            _warned = true;
        }
        _show(message, app);
    }
}
