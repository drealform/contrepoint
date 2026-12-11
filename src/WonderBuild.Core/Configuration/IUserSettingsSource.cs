using System;

namespace WonderBuild.Core.Configuration;

/// <summary>
/// The settings to read, and word when they change: what a class gets that only reads them. Saving, the profile folder
/// and API keys stay on <see cref="UserSettingsManager"/>, which implements this.
/// INVARIANT: in the app both resolve to <see cref="UserSettingsManager.Instance"/>, one object per process
/// (Presentation's ServiceCollectionExtensions; guarded by SettingsRegistrationTests). Only the shells (WPF, Godot)
/// read <see cref="UserSettingsManager.Instance"/> directly; everything below them gets the settings injected, except
/// the app-wide <c>Narrator.Instance</c> and two startup defaults (<c>BrainInstanceLockService.GetDefaultDatabasePath</c>,
/// <c>PromptCatalogService.LoadDefaults</c>' user folder).
/// </summary>
public interface IUserSettingsSource
{
    /// <summary>The in-memory settings. Change them through <see cref="UserSettingsManager"/>, never by setting a property here.</summary>
    UserSettings Current { get; }

    /// <summary>Raised after a save that notifies, with the saved settings.</summary>
    event Action<UserSettings>? SettingsChanged;
}
