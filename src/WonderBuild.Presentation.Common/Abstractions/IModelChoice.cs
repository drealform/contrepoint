using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;

namespace WonderBuild.Presentation.Abstractions;

/// <summary>
/// A model and reasoning-effort choice, as the model/effort picker shows and edits it. The prompt bar's choice is the
/// app's (choosing switches the active profile); Quick Ask has its own (docs/quick-ask.md, QA-5).
/// </summary>
public interface IModelChoice : INotifyPropertyChanged
{
    ObservableCollection<string> AvailableProfiles { get; }
    string? SelectedProfileName { get; set; }
    /// <summary>The levels the chosen profile's model takes, lowest first; it changes with the profile.</summary>
    ObservableCollection<string> AvailableReasoningLevels { get; }

    /// <summary>The effort slider's last position (<see cref="AvailableReasoningLevels"/>' count less one).</summary>
    int ReasoningSliderMaximum { get; }
    string SelectedReasoningLevel { get; set; }

    /// <summary><see cref="SelectedReasoningLevel"/> as its position in <see cref="AvailableReasoningLevels"/> (the effort slider).</summary>
    int ReasoningSliderIndex { get; set; }

    /// <summary>The next effort level, wrapping round (Ctrl+T).</summary>
    ICommand CycleReasoningLevelCommand { get; }
}
