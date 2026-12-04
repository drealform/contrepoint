using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;

namespace WonderBuild.Core.Orchestration.Pipelines.Phases;

/// <summary>
/// Resolves execution profiles and thinking levels for dedicated pipeline phases
/// (Phase 0 Discovery and Phase 2 Synthesis), falling back to main execution settings when configured as None.
/// </summary>
public static class PhaseProfileResolver
{
    private static bool IsConfigured(string? value) =>
        !string.IsNullOrWhiteSpace(value) && !value.StartsWith('[');

    public static ModelProviderConfig ResolveDiscoveryProfile(
        ModelProviderConfig currentProfile,
        IEnumerable<ModelProviderConfig>? profiles = null)
    {
        ArgumentNullException.ThrowIfNull(currentProfile);

        if (!IsConfigured(currentProfile.DiscoveryProfileName))
        {
            return currentProfile;
        }

        var list = profiles ?? UserSettingsManager.Instance.Current.AgentProfiles;
        var matched = list.FirstOrDefault(p =>
            string.Equals(p.ProfileName, currentProfile.DiscoveryProfileName, StringComparison.OrdinalIgnoreCase));

        return matched ?? currentProfile;
    }

    public static string? ResolveDiscoveryReasoningEffort(
        ModelProviderConfig currentProfile,
        string? selectedReasoningEffort)
    {
        ArgumentNullException.ThrowIfNull(currentProfile);

        if (IsConfigured(currentProfile.DiscoveryReasoningEffort))
        {
            return currentProfile.DiscoveryReasoningEffort;
        }

        return selectedReasoningEffort;
    }

    /// <summary>The planning call's thinking level: the profile's planning override, else the selected level.</summary>
    public static string? ResolvePlanningReasoningEffort(
        ModelProviderConfig currentProfile,
        string? selectedReasoningEffort)
    {
        ArgumentNullException.ThrowIfNull(currentProfile);

        return IsConfigured(currentProfile.PlanningReasoningEffort) ? currentProfile.PlanningReasoningEffort : selectedReasoningEffort;
    }

    public static ModelProviderConfig ResolveSynthesisProfile(
        ModelProviderConfig currentProfile,
        IEnumerable<ModelProviderConfig>? profiles = null)
    {
        ArgumentNullException.ThrowIfNull(currentProfile);

        if (!IsConfigured(currentProfile.SynthesisProfileName))
        {
            return currentProfile;
        }

        var list = profiles ?? UserSettingsManager.Instance.Current.AgentProfiles;
        var matched = list.FirstOrDefault(p =>
            string.Equals(p.ProfileName, currentProfile.SynthesisProfileName, StringComparison.OrdinalIgnoreCase));

        return matched ?? currentProfile;
    }

    public static string? ResolveSynthesisReasoningEffort(
        ModelProviderConfig currentProfile,
        string? selectedReasoningEffort)
    {
        ArgumentNullException.ThrowIfNull(currentProfile);

        if (IsConfigured(currentProfile.SynthesisReasoningEffort))
        {
            return currentProfile.SynthesisReasoningEffort;
        }

        return selectedReasoningEffort;
    }
}
