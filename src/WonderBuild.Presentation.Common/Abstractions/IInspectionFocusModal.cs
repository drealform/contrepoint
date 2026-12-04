using System.ComponentModel;
using System.Windows.Input;

namespace WonderBuild.Presentation.Abstractions;

public interface IInspectionFocusModal : INotifyPropertyChanged
{
    bool IsFocusModeActive { get; set; }
    object? InspectionFocusMutation { get; }
    bool IsAllDone { get; }
    bool CanNavigatePrevious { get; }
    bool CanNavigateNext { get; }

    ICommand FocusFirstMutationCommand { get; }
    ICommand ExitFocusModeCommand { get; }
    ICommand LocateAndCopyCommand { get; }
    ICommand DirectApplyCommand { get; }
    ICommand ReArmCommand { get; }
    ICommand ReDirectApplyCommand { get; }
    ICommand SkipMutationCommand { get; }
    ICommand DisarmCommand { get; }
    ICommand MarkDoneCommand { get; }
    ICommand DiscardCommand { get; }
    ICommand LocateAgainCommand { get; }
    ICommand PeekInEditorCommand { get; }
    ICommand NavigatePreviousCommand { get; }
    ICommand NavigateNextCommand { get; }
    ICommand RetryCommand { get; }

    /// <summary>Quick Ask about the change shown (docs/quick-ask.md).</summary>
    ICommand AskAboutThisCommand { get; }

    void EnterFocusModeFor(IMutationVertexProjection mutation);
    void Unbind();
}
