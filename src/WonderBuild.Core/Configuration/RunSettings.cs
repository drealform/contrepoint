using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.Llm;

namespace WonderBuild.Core.Configuration;

/// <summary>
/// The settings one pipeline run depends on, fixed when the run starts. A settings change made while a task runs
/// (or between a plan's tasks) cannot change which profile, fallback or synthesis mode the run uses half-way.
/// A plan task builds it from the plan's defaults plus its own profile; a standalone task captures the current
/// settings. Staging is not covered: a staging session outlives its run and follows the live settings.
/// Holds the profiles as configured (API keys included), so it is never persisted or logged.
/// </summary>
public sealed record RunSettings(
    IReadOnlyList<ModelProviderConfig> AgentProfiles,
    string? ActiveProfileName,
    bool NarrowPhase2Outline,
    MutationSynthesisMode MutationSynthesisMode,
    bool LimitFileInventoryToScope = true,
    bool EnableArchitectureDag = false,
    bool EnableCraftMode = false)
{
    /// <summary>
    /// Snapshot of <paramref name="settings"/>; <paramref name="profileName"/> overrides the active profile (a plan
    /// task's own model). Profiles are immutable records, so copying the list is enough.
    /// </summary>
    public static RunSettings Capture(UserSettings settings, string? profileName = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new RunSettings(
            settings.AgentProfiles.ToList(),
            string.IsNullOrWhiteSpace(profileName) ? settings.ActiveProfileName : profileName,
            settings.NarrowPhase2Outline,
            settings.MutationSynthesisMode,
            settings.LimitFileInventoryToScope,
            settings.EnableArchitectureDag,
            settings.EnableCraftMode);
    }

    /// <summary>Snapshot of the current settings, for a run that was not given one.</summary>
    public static RunSettings CaptureCurrent() => Capture(UserSettingsManager.Instance.Current);

    public ModelProviderConfig? FindProfile(string? name) =>
        string.IsNullOrWhiteSpace(name)
            ? null
            : AgentProfiles.FirstOrDefault(p => string.Equals(p.ProfileName, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The run's primary profile: the active one, else the first configured.</summary>
    public ModelProviderConfig? ActiveProfile => FindProfile(ActiveProfileName) ?? AgentProfiles.FirstOrDefault();
}
