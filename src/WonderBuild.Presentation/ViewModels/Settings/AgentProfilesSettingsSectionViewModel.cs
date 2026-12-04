using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Configuration.Secrets;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.ViewModels.Settings;

[GenViewModel]
public sealed partial class AgentProfilesSettingsSectionViewModel : ViewModelBase, ISettingsSectionViewModel
{
    public const string NoneOption = "[None]";
    public const string UseSelectedOption = "[Use Selected]";
    private readonly UserSettingsManager _settingsManager;
    private readonly IBenchmarkDialogService? _benchmarkDialogService;

    /// <summary>Each profile's name and stored key as loaded or last saved, to write only what changed.</summary>
    private readonly Dictionary<AgentProfileItemViewModel, (string ProfileName, string ApiKey)> _loadedKeys = new();

    public string SectionTitle => "Agent Profiles";

    public ObservableCollection<AgentProfileItemViewModel> Profiles { get; } = new();

    public ObservableCollection<string> SupportedProviders { get; } = new()
    {
        "ollama", "gemini", "gemini-openai", "deepseek", "openai", "glm", "kimi", "anthropic"
    };

    public ObservableCollection<string> AvailableFallbackProfiles { get; } = new();

    public ObservableCollection<string> AvailableThinkingLevels { get; } = new()
    {
        UseSelectedOption, "None", "Low", "Medium", "High"
    };

    /// <summary>The request presets in dropdown order, ending with Custom (keeps the settings and opens the advanced options).</summary>
    public IReadOnlyList<string> AvailableRequestPresets => ProfileRequestPresets.PresetNames;

    [GenProp]
    private AgentProfileItemViewModel? _selectedProfile;

    partial void OnSelectedProfileChanged(AgentProfileItemViewModel? value) => RaiseCommandStates();

    [GenProp]
    private string _activeProfileName = string.Empty;

    private bool CanDeleteProfile => SelectedProfile != null && Profiles.Count > 1;
    private bool CanBenchmarkProfile => SelectedProfile != null && _benchmarkDialogService != null;

    public AgentProfilesSettingsSectionViewModel(
        UserSettingsManager? settingsManager = null,
        IBenchmarkDialogService? benchmarkDialogService = null)
    {
        _settingsManager = settingsManager ?? UserSettingsManager.Instance;
        _benchmarkDialogService = benchmarkDialogService;
        Profiles.CollectionChanged += OnProfilesCollectionChanged;
    }

    public void LoadFrom(UserSettings settings)
    {
        foreach (var profile in Profiles)
        {
            profile.PropertyChanged -= OnProfileItemPropertyChanged;
        }

        Profiles.Clear();

        _loadedKeys.Clear();
        foreach (var profile in settings.AgentProfiles)
        {
            var itemVm = new AgentProfileItemViewModel(profile);

            // INVARIANT: the box holds only the stored key. A key from an environment variable is named, never shown
            // or saved, so it does not end up on disk.
            // A stored key that cannot be read leaves the box empty with the reason under it. Saving an empty box then
            // changes nothing, so the unreadable key is not deleted unless the user types a new one.
            string stored;
            try
            {
                stored = _settingsManager.GetStoredProfileApiKey(profile.ProfileName) ?? string.Empty;
            }
            catch (SecretStoreException ex)
            {
                stored = string.Empty;
                itemVm.ApiKeyReadError = ex.Message;
            }
            itemVm.ApiKey = stored;
            _loadedKeys[itemVm] = (profile.ProfileName, stored);

            itemVm.PropertyChanged += OnProfileItemPropertyChanged;
            Profiles.Add(itemVm);
        }

        RefreshFallbackProfileList();

        ActiveProfileName = settings.ActiveProfileName;
        SelectedProfile = Profiles.FirstOrDefault(p => string.Equals(p.ProfileName, ActiveProfileName, StringComparison.OrdinalIgnoreCase))
                          ?? Profiles.FirstOrDefault();
    }

    public void SaveTo(UserSettings settings)
    {
        settings.ActiveProfileName = ActiveProfileName;
        settings.AgentProfiles = Profiles.Select(p => p.ToConfig()).ToList();
    }

    /// <summary>
    /// Writes only what the user changed: a new or edited key is stored, a cleared one is deleted, a renamed
    /// profile's key moves to the new name, and a deleted profile's key is deleted with it.
    /// </summary>
    public Task SaveSecretsOrSideEffectsAsync()
    {
        DeleteKeysOfRemovedProfiles();

        foreach (var profile in Profiles)
        {
            var (loadedName, loadedKey) = _loadedKeys.TryGetValue(profile, out var loaded) ? loaded : (profile.ProfileName, string.Empty);
            bool renamed = !string.Equals(loadedName, profile.ProfileName, StringComparison.Ordinal);
            if (!renamed && string.Equals(loadedKey, profile.ApiKey, StringComparison.Ordinal)) continue;

            // The old name first: both names can map to the same stored entry.
            if (renamed) WriteKey(loadedName, string.Empty);
            WriteKey(profile.ProfileName, profile.ApiKey);
            _loadedKeys[profile] = (profile.ProfileName, profile.ApiKey);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Deletes the keys of profiles removed since the load. Runs before any write, so a profile re-added under the same
    /// name stores its new key afterwards; a key whose name a remaining profile still reads is left alone.
    /// </summary>
    private void DeleteKeysOfRemovedProfiles()
    {
        var removed = _loadedKeys.Keys.Where(item => !Profiles.Contains(item)).ToList();
        if (removed.Count == 0) return;

        var namesInUse = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in Profiles)
        {
            namesInUse.UnionWith(SecretNames(_loadedKeys.TryGetValue(profile, out var loaded) ? loaded.ProfileName : profile.ProfileName));
            namesInUse.UnionWith(SecretNames(profile.ProfileName));
        }

        foreach (var item in removed)
        {
            foreach (string name in SecretNames(_loadedKeys[item].ProfileName))
            {
                if (!namesInUse.Contains(name)) _settingsManager.SetSecret(name, string.Empty);
            }
            _loadedKeys.Remove(item);
        }
    }

    /// <summary>
    /// Stores the key under its one name and removes a copy under the legacy name, or deletes both when it is empty.
    /// </summary>
    private void WriteKey(string profileName, string apiKey)
    {
        string name = ProfileApiKeyNames.Stored(profileName);
        string legacy = ProfileApiKeyNames.Legacy(profileName);

        _settingsManager.SetSecret(name, apiKey);
        // On Windows the two names can be the same entry (its files ignore case): clearing it would undo the write.
        if (!string.Equals(name, legacy, StringComparison.OrdinalIgnoreCase)) _settingsManager.SetSecret(legacy, string.Empty);
    }

    private static string[] SecretNames(string profileName) => ProfileApiKeyNames.For(profileName);

    public void ResetToDefaults()
    {
        var defaults = new UserSettings();
        LoadFrom(defaults);
    }

    [GenCommand(Name = "AddProfileCommand")]
    private void AddProfile()
    {
        var newName = $"Agent {Profiles.Count + 1}";
        var item = new AgentProfileItemViewModel(new ModelProviderConfig
        {
            ProfileName = newName,
            ProviderId = "openai",
            ModelName = string.Empty,
            BaseUrl = string.Empty,   // the provider's own endpoint; the user sets a local one
            ContextWindow = 500_000,
            MaxOutputTokens = 100_000,
            Temperature = 0.2,
            UseStrictJsonSchema = true,
            UseStreaming = true,
            SupportsForcedToolChoice = false,
            ForcedToolChoiceOnlyWithoutReasoning = false,
            SendJsonSchemaInPrompt = true,
            PassReasoningEffort = true
        });

        item.PropertyChanged += OnProfileItemPropertyChanged;
        Profiles.Add(item);
        SelectedProfile = item;
    }

    [GenCommand(nameof(CanDeleteProfile), Name = "DeleteProfileCommand")]
    private void DeleteProfile()
    {
        if (SelectedProfile == null || Profiles.Count <= 1) return;

        var toRemove = SelectedProfile;
        toRemove.PropertyChanged -= OnProfileItemPropertyChanged;

        int index = Profiles.IndexOf(toRemove);
        Profiles.Remove(toRemove);

        SelectedProfile = Profiles.ElementAtOrDefault(Math.Max(0, index - 1));

        if (string.Equals(ActiveProfileName, toRemove.ProfileName, StringComparison.OrdinalIgnoreCase))
        {
            ActiveProfileName = SelectedProfile?.ProfileName ?? string.Empty;
        }
    }

    [GenCommand(nameof(CanBenchmarkProfile), Name = "BenchmarkProfileCommand")]
    private void BenchmarkProfile()
    {
        if (SelectedProfile == null || _benchmarkDialogService == null) return;
        var draftConfigs = Profiles.Select(p => p.ToConfig() with { ApiKey = p.ApiKey }).ToList();
        _benchmarkDialogService.ShowDialog(SelectedProfile.ProfileName, draftConfigs);
    }

    private void OnProfilesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RaiseCommandStates();
        RefreshFallbackProfileList();
    }

    private void OnProfileItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AgentProfileItemViewModel.ProfileName))
        {
            RefreshFallbackProfileList();
        }
    }

    private void RefreshFallbackProfileList()
    {
        var currentFallback = SelectedProfile?.FallbackProfileName;
        var currentHydration = SelectedProfile?.DiscoveryProfileName;
        var currentCodeGen = SelectedProfile?.SynthesisProfileName;

        AvailableFallbackProfiles.Clear();
        AvailableFallbackProfiles.Add(NoneOption);

        foreach (var p in Profiles)
        {
            if (!string.IsNullOrWhiteSpace(p.ProfileName))
            {
                AvailableFallbackProfiles.Add(p.ProfileName);
            }
        }

        if (SelectedProfile != null)
        {
            SelectedProfile.FallbackProfileName = currentFallback;
            SelectedProfile.DiscoveryProfileName = currentHydration;
            SelectedProfile.SynthesisProfileName = currentCodeGen;
        }
    }
}