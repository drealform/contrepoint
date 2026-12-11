using System;
using System.Collections.Generic;
using WonderBuild.Core.Attributes;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.ViewModels.Settings;

/// <summary>
/// The Quick add dialog: a model from <see cref="QuickAddModels"/> and its API key. It only collects the choice; the
/// caller makes the profile (<see cref="QuickAddModels.CreateProfile"/>) and decides when it is saved.
/// </summary>
[GenViewModel]
public sealed partial class QuickAddModelViewModel : ViewModelBase
{
    public const string Title = "Quick add a model";

    public const string FirstStartIntro =
        "Contrepoint needs a model to work with. Pick one and enter its API key; "
        + "you can change every detail, or add more models, in Settings › Agent Profiles.";

    public const string SettingsIntro =
        "Adds a profile with the model's endpoint, default model and request preset. Every detail stays editable.";

    /// <summary>The dialog closed: true with <see cref="Choice"/> set after Add, false after Cancel.</summary>
    public event Action<bool>? RequestClose;

    public QuickAddModelViewModel(bool isFirstStart = false)
    {
        IsFirstStart = isFirstStart;
        _selectedModel = Models[0];
    }

    public bool IsFirstStart { get; }

    public string Intro => IsFirstStart ? FirstStartIntro : SettingsIntro;

    /// <summary>First start: the dialog can be left without a model, which is then added later in Settings.</summary>
    public string CancelText => IsFirstStart ? "Not now" : "Cancel";

    public IReadOnlyList<QuickAddModel> Models => QuickAddModels.All;

    [GenProp]
    [AlsoNotify(nameof(NeedsApiKey))]
    [AlsoNotify(nameof(Details))]
    [AlsoNotify(nameof(CanAdd))]
    private QuickAddModel _selectedModel;

    partial void OnSelectedModelChanged(QuickAddModel value) => RaiseCommandStates();

    [GenProp]
    [AlsoNotify(nameof(CanAdd))]
    private string _apiKey = string.Empty;

    partial void OnApiKeyChanged(string value) => RaiseCommandStates();

    public bool NeedsApiKey => SelectedModel.NeedsApiKey;

    /// <summary>What Add will make, shown under the fields.</summary>
    public string Details
    {
        get
        {
            var model = SelectedModel;
            string key = model.NeedsApiKey ? string.Empty : " No API key is needed.";
            return $"Model {model.ModelName} at {QuickAddModels.EndpointOf(model)}, with the \"{model.PresetName}\" preset.{key}";
        }
    }

    public bool CanAdd => !NeedsApiKey || !string.IsNullOrWhiteSpace(ApiKey);

    /// <summary>The model and key Add was pressed with; null until then.</summary>
    public QuickAddChoice? Choice { get; private set; }

    [GenCommand(nameof(CanAdd), Name = "AddCommand")]
    private void Add()
    {
        if (!CanAdd) return;
        Choice = new QuickAddChoice(SelectedModel, NeedsApiKey ? ApiKey.Trim() : string.Empty);
        RequestClose?.Invoke(true);
    }

    [GenCommand(Name = "CancelCommand")]
    private void Cancel() => RequestClose?.Invoke(false);
}
