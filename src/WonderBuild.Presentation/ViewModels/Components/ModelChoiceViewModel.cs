using System;
using System.Collections.ObjectModel;
using System.Windows.Input;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Services;

namespace WonderBuild.Presentation.ViewModels.Components;

/// <summary>
/// A model choice of its own (Quick Ask, docs/quick-ask.md QA-5): it starts from the app's choice and shares its lists,
/// but choosing here never switches the app's active profile.
/// </summary>
[GenViewModel]
public sealed partial class ModelChoiceViewModel : ViewModelBase, IModelChoice
{
    private readonly IModelProfileCatalog _profiles;

    public ModelChoiceViewModel(IModelChoice startFrom, IModelProfileCatalog profiles)
    {
        ArgumentNullException.ThrowIfNull(startFrom);
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        AvailableProfiles = startFrom.AvailableProfiles;
        _selectedProfileName = startFrom.SelectedProfileName;
        _reasoningLevel = startFrom.SelectedReasoningLevel;
        AvailableReasoningLevels = new ObservableCollection<string>(ThinkingLevels.For(Profile));
    }

    public ObservableCollection<string> AvailableProfiles { get; }

    /// <summary>The levels this choice's profile takes: its own list, since its profile can differ from the app's.</summary>
    public ObservableCollection<string> AvailableReasoningLevels { get; }

    public int ReasoningSliderMaximum => Math.Max(0, AvailableReasoningLevels.Count - 1);

    [GenProp]
    private string? _selectedProfileName;

    partial void OnSelectedProfileNameChanged(string? value)
    {
        ReasoningLevelCollection.Sync(AvailableReasoningLevels, ThinkingLevels.For(Profile));
        OnPropertyChanged(nameof(ReasoningSliderMaximum));
        OnPropertyChanged(nameof(SelectedReasoningLevel));
        OnPropertyChanged(nameof(ReasoningSliderIndex));
    }

    private string _reasoningLevel;

    /// <summary>
    /// The level chosen, or the closest one the profile takes when it lacks it; the choice is kept for a profile that
    /// has it (as the app's, <see cref="AgentProfileService.SelectedReasoningLevel"/>).
    /// </summary>
    public string SelectedReasoningLevel
    {
        get => ThinkingLevels.Nearest(_reasoningLevel, AvailableReasoningLevels);
        set
        {
            if (string.IsNullOrEmpty(value)
                || string.Equals(value, _reasoningLevel, StringComparison.Ordinal)
                || string.Equals(value, SelectedReasoningLevel, StringComparison.Ordinal)) return;
            _reasoningLevel = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ReasoningSliderIndex));
        }
    }

    public int ReasoningSliderIndex
    {
        get => Math.Max(0, AvailableReasoningLevels.IndexOf(SelectedReasoningLevel));
        set
        {
            if (AvailableReasoningLevels.Count == 0) return;
            SelectedReasoningLevel = AvailableReasoningLevels[Math.Clamp(value, 0, AvailableReasoningLevels.Count - 1)];
        }
    }

    ICommand IModelChoice.CycleReasoningLevelCommand => CycleReasoningLevelCommand;

    [GenCommand(Name = "CycleReasoningLevelCommand")]
    public void CycleReasoningLevel()
    {
        if (AvailableReasoningLevels.Count > 0) ReasoningSliderIndex = (ReasoningSliderIndex + 1) % AvailableReasoningLevels.Count;
    }

    /// <summary>Takes <paramref name="other"/>'s profile and effort (e.g. the prompt bar's, when a window opens).</summary>
    public void TakeFrom(IModelChoice other)
    {
        ArgumentNullException.ThrowIfNull(other);
        SelectedProfileName = other.SelectedProfileName;
        SelectedReasoningLevel = other.SelectedReasoningLevel;
    }

    /// <summary>The chosen profile; the app's active one when it is no longer saved.</summary>
    public ModelProviderConfig? Profile => _profiles.Find(SelectedProfileName);
}
