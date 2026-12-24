using System;
using System.Linq;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Configuration.Secrets;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.ViewModels.Settings;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// First start: with no profile in the settings, the Quick add dialog is shown and its choice saved at once as the
/// active profile. "First start" is read from the settings (no profiles), not from a saved flag, so a dismissed dialog
/// comes back at the next start until a model exists.
/// </summary>
public sealed class FirstStartQuickAdd
{
    private readonly UserSettingsManager _settings;
    private readonly LlmServiceFactory _llmFactory;
    private readonly IQuickAddModelDialogService _dialog;

    public FirstStartQuickAdd(UserSettingsManager settings, LlmServiceFactory llmFactory, IQuickAddModelDialogService dialog)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _llmFactory = llmFactory ?? throw new ArgumentNullException(nameof(llmFactory));
        _dialog = dialog ?? throw new ArgumentNullException(nameof(dialog));
    }

    /// <summary>Why the last added model's key could not be stored; null when it was (or none was needed).</summary>
    public string? KeyError { get; private set; }

    /// <summary>The name the last added model's profile got.</summary>
    public string? AddedProfileName { get; private set; }

    /// <summary>Shows the dialog when there is no profile. Returns whether a profile was added and saved.</summary>
    public async Task<bool> OfferWhenNoProfilesAsync()
    {
        if (_settings.Current.AgentProfiles.Count > 0) return false;

        var choice = await _dialog.ShowAsync(isFirstStart: true);
        if (choice == null) return false;

        return await AddAsync(choice);
    }

    /// <summary>Saves the chosen model as a profile and its key, makes it active, and builds its client.</summary>
    public async Task<bool> AddAsync(QuickAddChoice choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        KeyError = null;

        ModelProviderConfig? added = null;
        await _settings.UpdateAsync(settings =>
        {
            var item = QuickAddModels.CreateProfile(choice.Model, choice.ApiKey, settings.AgentProfiles.Select(p => p.ProfileName));
            added = item.ToConfig();
            settings.AgentProfiles.Add(added);
            if (settings.AgentProfiles.Count == 1 || string.IsNullOrWhiteSpace(settings.ActiveProfileName))
                settings.ActiveProfileName = added.ProfileName;
        });
        if (added == null) return false;
        AddedProfileName = added.ProfileName;

        if (choice.Model.NeedsApiKey && !string.IsNullOrWhiteSpace(choice.ApiKey))
        {
            try
            {
                _settings.SetProfileApiKey(added.ProfileName, choice.ApiKey.Trim());
            }
            catch (SecretStoreException ex)
            {
                // The profile is saved; the key is entered again in Settings, which says why it could not be kept.
                Serilog.Log.Warning(ex, "[QuickAdd] The API key of {Profile} could not be saved.", added.ProfileName);
                KeyError = ex.Message;
            }
        }

        await _llmFactory.InitializeFromSettingsAsync();
        return true;
    }
}
