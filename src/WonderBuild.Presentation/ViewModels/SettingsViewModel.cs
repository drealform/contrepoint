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
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels.Settings;

namespace WonderBuild.Presentation.ViewModels;

[GenViewModel]
public sealed partial class SettingsViewModel : ViewModelBase
{
    private readonly UserSettingsManager _settingsManager;
    private readonly LlmServiceFactory _llmFactory;
    private readonly IReadOnlyList<ISettingsSectionViewModel> _sections;

    public event Action<bool?>? RequestClose;

    public IReadOnlyList<ISettingsSectionViewModel> Sections => _sections;

    // Direct accessors to sections for clean XAML path binding
    public AgentProfilesSettingsSectionViewModel ProfilesSection { get; }
    public GeneralSettingsSectionViewModel GeneralSection { get; }
    public PipelineSettingsSectionViewModel PipelineSection { get; }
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
        UserSettingsManager? settingsManager = null)
    {
        _llmFactory = llmFactory ?? throw new ArgumentNullException(nameof(llmFactory));
        _settingsManager = settingsManager ?? UserSettingsManager.Instance;
        _sections = (sections ?? Enumerable.Empty<ISettingsSectionViewModel>()).ToList();

        // Resolve sections from registered list
        ProfilesSection = _sections.OfType<AgentProfilesSettingsSectionViewModel>().FirstOrDefault()
            ?? new AgentProfilesSettingsSectionViewModel(_settingsManager);
        GeneralSection = _sections.OfType<GeneralSettingsSectionViewModel>().FirstOrDefault()
            ?? new GeneralSettingsSectionViewModel();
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
        // TEMP [SaveTiming]: times each stage of Save & Apply. Remove afterwards.
        var total = System.Diagnostics.Stopwatch.StartNew();
        var stage = System.Diagnostics.Stopwatch.StartNew();
        void Mark(string name)
        {
            Serilog.Log.Information("[SaveTiming] stage {Stage}: {Ms:F1} ms", name, stage.Elapsed.TotalMilliseconds);
            stage.Restart();
        }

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
        Mark("write settings + listeners");

        SaveError = string.Empty;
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
                SaveError = $"Settings saved, but an API key was not: {ex.Message}";
            }
            Mark($"side effects of {section.GetType().Name}");
        }

        await _llmFactory.InitializeFromSettingsAsync(_settingsManager);
        Mark("rebuild LLM clients");
        Narrator.Instance.UpdateFromSettings();
        Mark("narrator");

        if (HasSaveError) return;
        RequestClose?.Invoke(true);
        Mark("close window");
        Serilog.Log.Information("[SaveTiming] SaveAsync total: {Ms:F1} ms", total.Elapsed.TotalMilliseconds);
    }

    /// <summary>Why the last Save could not store an API key; shown next to the Save button.</summary>
    [GenProp]
    [AlsoNotify(nameof(HasSaveError))]
    private string _saveError = string.Empty;

    public bool HasSaveError => !string.IsNullOrEmpty(SaveError);

    [GenCommand(Name = "CancelCommand")]
    private void Cancel()
    {
        RequestClose?.Invoke(false);
    }

    [GenCommand(Name = "ResetDefaultsCommand")]
    private void ResetDefaults()
    {
        foreach (var section in _sections)
        {
            section.ResetToDefaults();
        }
        LoadAllSections();
    }
}
