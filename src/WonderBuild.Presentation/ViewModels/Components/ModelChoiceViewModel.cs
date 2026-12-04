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
        AvailableReasoningLevels = startFrom.AvailableReasoningLevels;
        _selectedProfileName = startFrom.SelectedProfileName;
        _selectedReasoningLevel = startFrom.SelectedReasoningLevel;
    }

    public ObservableCollection<string> AvailableProfiles { get; }
    public ObservableCollection<string> AvailableReasoningLevels { get; }

    [GenProp]
    private string? _selectedProfileName;

    [GenProp]
    [AlsoNotify(nameof(ReasoningSliderIndex))]
    private string _selectedReasoningLevel;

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
