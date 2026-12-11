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
    private readonly IQuickAddModelDialogService? _quickAddDialogService;

    /// <summary>Each profile's name and stored key as loaded or last saved, to write only what changed.</summary>
    private readonly Dictionary<AgentProfileItemViewModel, (string ProfileName, string ApiKey)> _loadedKeys = new();

    /// <summary>Last non-blank unique name observed for each profile item, so renames propagate to references.</summary>
    private readonly Dictionary<AgentProfileItemViewModel, string> _lastProfileNames = new();

    public string SectionTitle => "Agent Profiles";

    public ObservableCollection<AgentProfileItemViewModel> Profiles { get; } = new();

    public ObservableCollection<string> SupportedProviders { get; } = new()
    {
        "ollama", "gemini", "gemini-openai", "deepseek", "openai", "glm", "kimi", "anthropic"
    };

    public ObservableCollection<string> AvailableFallbackProfiles { get; } = new();

    /// <summary>What a per-phase thinking level can be set to: the prompt bar's choice, or any level.</summary>
    public static IReadOnlyList<string> ThinkingLevelChoices { get; } = new[] { UseSelectedOption }.Concat(ThinkingLevels.All).ToList();

    public ObservableCollection<string> AvailableThinkingLevels { get; } = new(ThinkingLevelChoices);

    /// <summary>
    /// What a per-phase thinking level can be set to on a profile with the given levels: the prompt bar's choice, then
    /// the levels the model takes (<see cref="ThinkingLevels.For(bool, bool)"/>). The level set now stays offered even
    /// when the model lacks it, so opening Settings never drops it.
    /// </summary>
    public static IReadOnlyList<string> ThinkingLevelChoicesFor(bool hasNone, bool hasMinimal, string? current)
    {
        IReadOnlyList<string> available = ThinkingLevels.For(hasNone, hasMinimal);
        string? kept = ThinkingLevels.Canonical(current);
        var choices = new List<string>(ThinkingLevels.All.Count + 1) { UseSelectedOption };
        choices.AddRange(ThinkingLevels.All.Where(l => available.Contains(l) || string.Equals(l, kept, StringComparison.Ordinal)));
        return choices;
    }

    /// <summary>The request presets in dropdown order, ending with Custom (keeps the settings and opens the advanced options).</summary>
    public IReadOnlyList<string> AvailableProviderPresets => ProviderPresets.PresetNames;

    [GenProp]
    private AgentProfileItemViewModel? _selectedProfile;

    partial void OnSelectedProfileChanged(AgentProfileItemViewModel? value) => RaiseCommandStates();

    [GenProp]
    private string _activeProfileName = string.Empty;

    private bool CanDeleteProfile => SelectedProfile != null && Profiles.Count > 1;
    private bool CanBenchmarkProfile => SelectedProfile != null && _benchmarkDialogService != null;
    private bool CanQuickAddProfile => _quickAddDialogService != null;

    public AgentProfilesSettingsSectionViewModel(
        UserSettingsManager settingsManager,
        IBenchmarkDialogService? benchmarkDialogService = null,
        IQuickAddModelDialogService? quickAddDialogService = null)
    {
        _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
        _benchmarkDialogService = benchmarkDialogService;
        _quickAddDialogService = quickAddDialogService;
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
        _lastProfileNames.Clear();
        string[] profileNames = settings.AgentProfiles.Select(p => p.ProfileName).ToArray();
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
                stored = _settingsManager.GetStoredProfileApiKey(profile.ProfileName, profileNames) ?? string.Empty;
                if (stored.Length == 0)
                    _ = UserSettingsManager.FindProfileKeyEnvironmentVariable(profile.ProfileName, profileNames);
            }
            catch (SecretStoreException ex)
            {
                stored = string.Empty;
                itemVm.ApiKeyReadError = ex.Message;
            }
            itemVm.ApiKey = stored;
            _loadedKeys[itemVm] = (profile.ProfileName, stored);
            _lastProfileNames[itemVm] = profile.ProfileName;

            itemVm.PropertyChanged += OnProfileItemPropertyChanged;
            Profiles.Add(itemVm);
        }

        RefreshFallbackProfileList();
        RefreshThinkingLevelChoices();

        ActiveProfileName = settings.ActiveProfileName;
        SelectedProfile = Profiles.FirstOrDefault(p => string.Equals(p.ProfileName, ActiveProfileName, StringComparison.OrdinalIgnoreCase))
                          ?? Profiles.FirstOrDefault();
    }

    public void SaveTo(UserSettings settings)
    {
        settings.ActiveProfileName = ActiveProfileName;
        settings.AgentProfiles = Profiles.Select(p => p.ToConfig()).ToList();
    }

    public void PrepareSave()
    {
        string[] names = Profiles.Select(p => p.ProfileName).ToArray();
        var duplicate = names.GroupBy(name => name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(group => group.Count() > 1);
        if (duplicate != null)
            throw new SecretStoreException($"Multiple profiles are named '{duplicate.Key}'. Give each profile a distinct name before saving its key.");

        _settingsManager.DiscardResolvedProfileKeyAliases(_loadedKeys.Values.Select(p => p.ProfileName), names);
    }

    /// <summary>
    /// Writes only what the user changed: a new or edited key is stored, a cleared one is deleted, a renamed
    /// profile's key moves to the new name, and a deleted profile's key is deleted with it.
    /// </summary>
    public Task SaveSecretsOrSideEffectsAsync()
    {
        DeleteKeysOfRemovedProfiles();

        var namesInUse = Profiles.Select(profile => profile.ProfileName).ToHashSet(StringComparer.Ordinal);
        foreach (var profile in Profiles)
        {
            var (loadedName, loadedKey) = _loadedKeys.TryGetValue(profile, out var loaded) ? loaded : (profile.ProfileName, string.Empty);
            bool renamed = !string.Equals(loadedName, profile.ProfileName, StringComparison.Ordinal);
            if (!renamed && string.Equals(loadedKey, profile.ApiKey, StringComparison.Ordinal)) continue;

            _settingsManager.SetProfileApiKey(profile.ProfileName, profile.ApiKey);
            if (renamed && !namesInUse.Contains(loadedName)) _settingsManager.SetProfileApiKey(loadedName, string.Empty);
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

        var loadedNamesInUse = Profiles.Where(_loadedKeys.ContainsKey)
            .Select(profile => _loadedKeys[profile].ProfileName).ToHashSet(StringComparer.Ordinal);

        foreach (var item in removed)
        {
            string name = _loadedKeys[item].ProfileName;
            if (!loadedNamesInUse.Contains(name)) _settingsManager.SetProfileApiKey(name, string.Empty);
            _loadedKeys.Remove(item);
        }
    }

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

        item.ApplyDetectedPreset(); // the catalog entry for the new profile's endpoint
        AddProfileItem(item);
    }

    private void AddProfileItem(AgentProfileItemViewModel item)
    {
        _lastProfileNames[item] = item.ProfileName;
        item.PropertyChanged += OnProfileItemPropertyChanged;
        Profiles.Add(item);
        SelectedProfile = item;
    }

    /// <summary>
    /// Quick add: asks for a model and its key, then adds the profile like "+ Add" does. Nothing is saved until Save.
    /// Returns whether a profile was added (the Godot view fills its list again then).
    /// </summary>
    public async Task<bool> QuickAddProfileAsync()
    {
        if (_quickAddDialogService == null) return false;
        var choice = await _quickAddDialogService.ShowAsync(isFirstStart: false);
        if (choice == null) return false;

        AddQuickProfile(choice);
        return true;
    }

    [GenCommand(nameof(CanQuickAddProfile), Name = "QuickAddProfileCommand")]
    private Task QuickAddProfile() => QuickAddProfileAsync();

    /// <summary>Adds the profile of a Quick add choice under a free name; the first profile becomes the active one.</summary>
    public AgentProfileItemViewModel AddQuickProfile(QuickAddChoice choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        var item = QuickAddModels.CreateProfile(choice.Model, choice.ApiKey, Profiles.Select(p => p.ProfileName));
        AddProfileItem(item);
        if (Profiles.Count == 1 || string.IsNullOrWhiteSpace(ActiveProfileName)) ActiveProfileName = item.ProfileName;
        return item;
    }

    [GenCommand(nameof(CanDeleteProfile), Name = "DeleteProfileCommand")]
    private void DeleteProfile()
    {
        if (SelectedProfile == null || Profiles.Count <= 1) return;

        var toRemove = SelectedProfile;
        toRemove.PropertyChanged -= OnProfileItemPropertyChanged;
        string trackedName = _lastProfileNames.TryGetValue(toRemove, out var lastName) ? lastName : toRemove.ProfileName;
        _lastProfileNames.Remove(toRemove);

        int index = Profiles.IndexOf(toRemove);
        Profiles.Remove(toRemove);

        SelectedProfile = Profiles.ElementAtOrDefault(Math.Max(0, index - 1));

        ClearDeletedProfileReferences(toRemove.ProfileName);
        if (!string.Equals(trackedName, toRemove.ProfileName, StringComparison.OrdinalIgnoreCase))
        {
            ClearDeletedProfileReferences(trackedName);
        }

        if (string.Equals(ActiveProfileName, toRemove.ProfileName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ActiveProfileName, trackedName, StringComparison.OrdinalIgnoreCase))
        {
            ActiveProfileName = SelectedProfile?.ProfileName ?? string.Empty;
        }
    }

    private void ClearDeletedProfileReferences(string removedName)
    {
        if (string.IsNullOrWhiteSpace(removedName)) return;
        if (Profiles.Any(p => string.Equals(p.ProfileName, removedName, StringComparison.OrdinalIgnoreCase))) return;

        foreach (var profile in Profiles)
        {
            if (string.Equals(profile.FallbackProfileName, removedName, StringComparison.OrdinalIgnoreCase))
                profile.FallbackProfileName = NoneOption;
            if (string.Equals(profile.DiscoveryProfileName, removedName, StringComparison.OrdinalIgnoreCase))
                profile.DiscoveryProfileName = NoneOption;
            if (string.Equals(profile.SynthesisProfileName, removedName, StringComparison.OrdinalIgnoreCase))
                profile.SynthesisProfileName = NoneOption;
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
        RefreshThinkingLevelChoices();
    }

    private void OnProfileItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AgentProfileItemViewModel.ProfileName))
        {
            if (sender is AgentProfileItemViewModel changed)
            {
                PropagateProfileRename(changed);
            }
            RefreshFallbackProfileList();
        }

        if (e.PropertyName is nameof(AgentProfileItemViewModel.ProfileName)
            or nameof(AgentProfileItemViewModel.HasNone)
            or nameof(AgentProfileItemViewModel.HasMinimal)
            or nameof(AgentProfileItemViewModel.DiscoveryProfileName)
            or nameof(AgentProfileItemViewModel.SynthesisProfileName)
            or nameof(AgentProfileItemViewModel.DiscoveryReasoningEffort)
            or nameof(AgentProfileItemViewModel.SynthesisReasoningEffort)
            or nameof(AgentProfileItemViewModel.PlanReasoningEffort))
        {
            RefreshThinkingLevelChoices();
        }
    }

    /// <summary>
    /// Gives every profile its phase thinking choices: Phase 0 and Phase 2 offer the levels of the profile they run on
    /// (their own profile when none is set), planning this profile's.
    /// </summary>
    private void RefreshThinkingLevelChoices()
    {
        foreach (var item in Profiles)
        {
            var discovery = FindProfileItem(item.DiscoveryProfileName) ?? item;
            var synthesis = FindProfileItem(item.SynthesisProfileName) ?? item;
            item.SetThinkingLevelChoices(
                ThinkingLevelChoicesFor(discovery.HasNone, discovery.HasMinimal, item.DiscoveryReasoningEffort),
                ThinkingLevelChoicesFor(synthesis.HasNone, synthesis.HasMinimal, item.SynthesisReasoningEffort),
                ThinkingLevelChoicesFor(item.HasNone, item.HasMinimal, item.PlanReasoningEffort));
        }
    }

    private AgentProfileItemViewModel? FindProfileItem(string? name) =>
        string.IsNullOrWhiteSpace(name) || name.StartsWith('[')
            ? null
            : Profiles.FirstOrDefault(p => string.Equals(p.ProfileName, name, StringComparison.OrdinalIgnoreCase));

    private void PropagateProfileRename(AgentProfileItemViewModel changed)
    {
        string newName = changed.ProfileName;
        if (string.IsNullOrWhiteSpace(newName)) return;
        if (string.Equals(newName, NoneOption, StringComparison.OrdinalIgnoreCase)) return;

        bool collidesWithOther = Profiles.Any(p =>
            !ReferenceEquals(p, changed) &&
            string.Equals(p.ProfileName, newName, StringComparison.OrdinalIgnoreCase));
        if (collidesWithOther) return;

        if (_lastProfileNames.TryGetValue(changed, out var oldName) &&
            !string.IsNullOrWhiteSpace(oldName) &&
            !string.Equals(oldName, newName, StringComparison.Ordinal))
        {
            bool oldNameStillInUse = Profiles.Any(p =>
                !ReferenceEquals(p, changed) &&
                string.Equals(p.ProfileName, oldName, StringComparison.OrdinalIgnoreCase));
            if (!oldNameStillInUse)
            {
                if (string.Equals(ActiveProfileName, oldName, StringComparison.OrdinalIgnoreCase))
                {
                    ActiveProfileName = newName;
                }

                foreach (var profile in Profiles)
                {
                    if (string.Equals(profile.FallbackProfileName, oldName, StringComparison.OrdinalIgnoreCase))
                        profile.FallbackProfileName = newName;
                    if (string.Equals(profile.DiscoveryProfileName, oldName, StringComparison.OrdinalIgnoreCase))
                        profile.DiscoveryProfileName = newName;
                    if (string.Equals(profile.SynthesisProfileName, oldName, StringComparison.OrdinalIgnoreCase))
                        profile.SynthesisProfileName = newName;
                }
            }
        }

        _lastProfileNames[changed] = newName;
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
