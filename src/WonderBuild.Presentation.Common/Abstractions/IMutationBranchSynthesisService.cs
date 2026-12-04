using System;

namespace WonderBuild.Presentation.Abstractions;

public interface IMutationBranchSynthesisService
{
    bool IsBusy { get; }
    event Action? BusyChanged;
}
