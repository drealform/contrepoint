using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// The model profile and reasoning level new prompts run with: held in memory, saved to the settings, and the profile
/// handed to the LLM factory. <see cref="ViewModels.Components.AgentConfigViewModel"/> shows and edits them; services read
/// them through <see cref="IAgentProfileProvider"/>, so they do not depend on a view model.
/// </summary>
public sealed class AgentProfileService : IAgentProfileProvider
{
    /// <summary>The reasoning levels a prompt can run with, lowest first.</summary>
    public static IReadOnlyList<string> ReasoningLevels => ThinkingLevels.All;

    private readonly LlmServiceFactory _llmFactory;
    private readonly UserSettingsManager _settings;
    private string? _activeProfileName;
    private string _reasoningLevel = ReasoningLevels[0];

    public AgentProfileService(LlmServiceFactory llmFactory, UserSettingsManager settings)
    {
        _llmFactory = llmFactory ?? throw new ArgumentNullException(nameof(llmFactory));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    /// <summary>The active profile or the reasoning level changed in memory (its save may still be running).</summary>
    public event Action? SelectionChanged;

    /// <summary>A profile switch was saved and the LLM factory uses it now.</summary>
    public event Action? ActiveProfileChanged;

    /// <summary>The profile chosen; null or empty until the settings are read (see <see cref="GetActiveProfileConfig"/>).</summary>
    public string? ActiveProfileName => _activeProfileName;

    /// <summary>
    /// The level prompts run with: the one chosen, or the closest level the active profile's model takes when it lacks
    /// that one (<see cref="ThinkingLevels.Nearest"/>). The choice itself is kept, so a profile that has it gets it back.
    /// </summary>
    public string SelectedReasoningLevel => ThinkingLevels.Nearest(_reasoningLevel, AvailableReasoningLevels);

    /// <summary>The levels the active profile's model takes, lowest first (<see cref="ThinkingLevels.For(ModelProviderConfig?)"/>).</summary>
    public IReadOnlyList<string> AvailableReasoningLevels => ThinkingLevels.For(GetActiveProfileConfig());

    /// <summary>The chosen profile's configuration, or the first profile's when none matches it.</summary>
    public ModelProviderConfig? GetActiveProfileConfig()
    {
        var settings = _settings.Current;
        return settings.AgentProfiles.FirstOrDefault(p =>
            string.Equals(p.ProfileName, _activeProfileName, StringComparison.OrdinalIgnoreCase))
            ?? settings.AgentProfiles.FirstOrDefault();
    }

    /// <summary>Takes the saved profile and reasoning level from the settings, without saving anything.</summary>
    public void RefreshFromSettings()
    {
        var settings = _settings.Current;
        _activeProfileName = settings.ActiveProfileName;
        _reasoningLevel = ReasoningLevels.Contains(settings.LastReasoningLevel ?? string.Empty)
            ? settings.LastReasoningLevel!
            : ReasoningLevels[0];
        SelectionChanged?.Invoke();
    }

    /// <summary>
    /// Chooses profile <paramref name="profileName"/> now; a named profile is then saved and handed to the LLM factory
    /// in the background, and <see cref="ActiveProfileChanged"/> follows. Returns false when it was already chosen.
    /// </summary>
    public bool SelectProfile(string? profileName)
    {
        if (string.Equals(_activeProfileName, profileName, StringComparison.Ordinal)) return false;
        _activeProfileName = profileName;
        SelectionChanged?.Invoke();
        if (!string.IsNullOrEmpty(profileName)) _ = SwitchActiveProfileAsync(profileName);
        return true;
    }

    /// <summary>Chooses reasoning level <paramref name="level"/> now and saves it in the background. Returns false when unchanged.</summary>
    public bool SelectReasoningLevel(string level)
    {
        if (string.Equals(_reasoningLevel, level, StringComparison.Ordinal)) return false;
        // The level shown already stands in for a choice the profile lacks: the choice is kept (a slider writing back
        // its own position must not replace it), so a profile that has it gets it back.
        if (string.Equals(SelectedReasoningLevel, level, StringComparison.Ordinal)) return false;
        _reasoningLevel = level;

        SelectionChanged?.Invoke();
        if (!string.IsNullOrEmpty(level)) _ = SaveReasoningLevelAsync(level);
        return true;
    }

    private async Task SwitchActiveProfileAsync(string newProfileName)
    {
        try
        {
            bool switched = await _settings.UpdateIfChangedAsync(settings =>
            {
                if (string.Equals(settings.ActiveProfileName, newProfileName, StringComparison.OrdinalIgnoreCase)) return false;
                settings.ActiveProfileName = newProfileName;
                return true;
            }, notify: true);
            if (!switched) return;

            _llmFactory.SetActiveProfile(newProfileName);
            ActiveProfileChanged?.Invoke();
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Failed to switch active profile to '{ProfileName}'", newProfileName);
        }
    }

    private async Task SaveReasoningLevelAsync(string level)
    {
        try
        {
            await _settings.UpdateIfChangedAsync(settings =>
            {
                if (string.Equals(settings.LastReasoningLevel, level, StringComparison.OrdinalIgnoreCase)) return false;
                settings.LastReasoningLevel = level;
                return true;
            }, notify: true);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Failed to save reasoning level '{Level}'", level);
        }
    }
}
