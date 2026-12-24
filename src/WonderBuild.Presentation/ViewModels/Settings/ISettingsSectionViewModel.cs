using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Presentation.ViewModels.Settings;

public interface ISettingsSectionViewModel
{
    /// <summary>
    /// Display title for the tab or header in the settings view.
    /// </summary>
    string SectionTitle { get; }

    /// <summary>
    /// Loads values from the persisted user settings model into ViewModel state.
    /// </summary>
    void LoadFrom(UserSettings settings);

    /// <summary>
    /// Persists ViewModel state into the user settings model prior to saving.
    /// </summary>
    void SaveTo(UserSettings settings);

    /// <summary>
    /// Optional async hook for saving sensitive secrets (e.g. API keys in the secret store)
    /// or triggering post-save side effects without polluting the main orchestrator.
    /// </summary>
    Task SaveSecretsOrSideEffectsAsync() => Task.CompletedTask;

    /// <summary>
    /// Resets this section's fields to their defaults.
    /// </summary>
    void ResetToDefaults();

    /// <summary>
    /// Dynamically discovered setting property items (bool, string, number, enum)
    /// available for generic UI rendering.
    /// </summary>
    IReadOnlyList<SettingPropertyItemViewModel> PropertyItems => Array.Empty<SettingPropertyItemViewModel>();
}

/// <summary>A section could not save its own part (not the settings file); the message names what, and Settings stays open.</summary>
public sealed class SettingsSaveException : Exception
{
    public SettingsSaveException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
