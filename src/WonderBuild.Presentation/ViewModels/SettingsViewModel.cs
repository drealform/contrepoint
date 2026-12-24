using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Configuration.Secrets;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels.Settings;

namespace WonderBuild.Presentation.ViewModels;

[GenViewModel]
public sealed partial class SettingsViewModel : ViewModelBase
{
    private readonly UserSettingsManager _settingsManager;
    private readonly LlmServiceFactory _llmFactory;
    private readonly IReadOnlyList<ISettingsSectionViewModel> _sections;
    private readonly IUserConfirmationService? _confirmation;

    public event Action<bool?>? RequestClose;

    public IReadOnlyList<ISettingsSectionViewModel> Sections => _sections;

    // Direct accessors to sections for clean XAML path binding
    public AgentProfilesSettingsSectionViewModel ProfilesSection { get; }
    public GeneralSettingsSectionViewModel GeneralSection { get; }
    public PipelineSettingsSectionViewModel PipelineSection { get; }

    /// <summary>The History backups group on the General tab; null where it is not registered (tests that build sections by hand).</summary>
    public HistorySettingsSectionViewModel? HistorySection { get; }
    public PromptsSettingsSectionViewModel PromptsSection { get; }
    public AudioSettingsSectionViewModel AudioSection { get; }
    public AppearanceSettingsSectionViewModel AppearanceSection { get; }
    public AboutSettingsSectionViewModel AboutSection { get; }
    public WorkspaceSettingsSectionViewModel WorkspaceSection { get; }

    /// <summary>Settings › Licence; null where licensing is not registered (tests that build sections by hand).</summary>
    public LicenseSettingsSectionViewModel? LicenseSection { get; }

    /// <summary>The tab to open on (a <see cref="WonderBuild.Presentation.Abstractions.SettingsTabNames"/> value); null keeps the usual one.</summary>
    public string? StartTab { get; set; }

    public SettingsViewModel(
        LlmServiceFactory llmFactory,
        IEnumerable<ISettingsSectionViewModel> sections,
        UserSettingsManager settingsManager,
        IUserConfirmationService? confirmation = null)
    {
        _llmFactory = llmFactory ?? throw new ArgumentNullException(nameof(llmFactory));
        _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
        _confirmation = confirmation;
        _sections = (sections ?? Enumerable.Empty<ISettingsSectionViewModel>()).ToList();

        // Resolve sections from registered list
        ProfilesSection = _sections.OfType<AgentProfilesSettingsSectionViewModel>().FirstOrDefault()
            ?? new AgentProfilesSettingsSectionViewModel(_settingsManager);
        GeneralSection = _sections.OfType<GeneralSettingsSectionViewModel>().FirstOrDefault()
            ?? new GeneralSettingsSectionViewModel();
        HistorySection = _sections.OfType<HistorySettingsSectionViewModel>().FirstOrDefault();
        PipelineSection = _sections.OfType<PipelineSettingsSectionViewModel>().FirstOrDefault()
            ?? new PipelineSettingsSectionViewModel();
        PromptsSection = _sections.OfType<PromptsSettingsSectionViewModel>().FirstOrDefault()
            ?? throw new InvalidOperationException($"{nameof(PromptsSettingsSectionViewModel)} is not registered.");
        AudioSection = _sections.OfType<AudioSettingsSectionViewModel>().FirstOrDefault()
            ?? new AudioSettingsSectionViewModel();
        AppearanceSection = _sections.OfType<AppearanceSettingsSectionViewModel>().FirstOrDefault()
            ?? new AppearanceSettingsSectionViewModel();
        AboutSection = _sections.OfType<AboutSettingsSectionViewModel>().FirstOrDefault()
            ?? new AboutSettingsSectionViewModel();
        WorkspaceSection = _sections.OfType<WorkspaceSettingsSectionViewModel>().FirstOrDefault()
            ?? new WorkspaceSettingsSectionViewModel();
        LicenseSection = _sections.OfType<LicenseSettingsSectionViewModel>().FirstOrDefault();

        LoadAllSections();
    }

    private void LoadAllSections()
    {
        var current = _settingsManager.Current;
        foreach (var section in _sections)
        {
            section.LoadFrom(current);
        }
    }

    [GenCommand(Name = "SaveCommand")]
    private async Task SaveAsync()
    {
        try
        {
            ProfilesSection.PrepareSave();
        }
        catch (SecretStoreException ex)
        {
            SaveError = ex.Message;
            return;
        }

        await _settingsManager.UpdateAsync(settings =>
        {
            foreach (var section in _sections)
            {
                section.SaveTo(settings);
            }
        });

        SaveError = string.Empty;
        var notSaved = new List<string>();
        foreach (var section in _sections)
        {
            try
            {
                await section.SaveSecretsOrSideEffectsAsync();
            }
            catch (SecretStoreException ex)
            {
                // The other settings are saved; the window stays open so the key can be fixed or cleared.
                Serilog.Log.Warning(ex, "[Settings] An API key could not be saved.");
                notSaved.Add($"an API key was not: {ex.Message}");
            }
            catch (SettingsSaveException ex)
            {
                notSaved.Add(ex.Message);
            }
        }
        if (notSaved.Count > 0) SaveError = $"Settings saved, but {string.Join("; ", notSaved)}";

        await _llmFactory.InitializeFromSettingsAsync();
        Narrator.Instance.UpdateFromSettings();

        if (HasSaveError) return;
        RequestClose?.Invoke(true);
    }

    /// <summary>What the last Save could not store (an API key, exclusions and scopes) and why; shown next to the Save button.</summary>
    [GenProp]
    [AlsoNotify(nameof(HasSaveError))]
    private string _saveError = string.Empty;

    public bool HasSaveError => !string.IsNullOrEmpty(SaveError);

    [GenCommand(Name = "CancelCommand")]
    private void Cancel()
    {
        RequestClose?.Invoke(false);
    }

    internal const string ResetDefaultsTitle = "Reset settings to defaults?";

    internal const string ResetDefaultsWarning =
        "Every setting goes back to its default: general, pipeline, audio, appearance and the workspace exclusions. " +
        "Your LLM profiles and their API keys are kept.\n\n" +
        "Nothing is saved until you press Save; Cancel keeps your current settings.";

    /// <summary>
    /// Asks first, then resets every section except the LLM profiles: resetting those would replace the user's
    /// profiles with the defaults on Save (their keys left behind in the key store). The licence is not a setting
    /// and stays too. Only the shown values change; Save writes them.
    /// </summary>
    [GenCommand(Name = "ResetDefaultsCommand")]
    private async Task ResetDefaultsAsync()
    {
        if (_confirmation != null && !await _confirmation.ConfirmAsync(ResetDefaultsTitle, ResetDefaultsWarning))
        {
            return;
        }

        foreach (var section in _sections)
        {
            if (section is AgentProfilesSettingsSectionViewModel) continue;
            section.ResetToDefaults();
        }
    }
}
