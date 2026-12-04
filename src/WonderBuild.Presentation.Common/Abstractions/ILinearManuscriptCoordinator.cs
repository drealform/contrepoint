using System;
using System.ComponentModel;

namespace WonderBuild.Presentation.Abstractions;

/// <summary>
/// Abstraction for the linear philosophical folio/manuscript coordinator.
/// Exposes high-level state flags and coordination lifecycle for shell binding.
/// </summary>
public interface ILinearManuscriptCoordinator : INotifyPropertyChanged, IDisposable
{
    bool HasPlan { get; }
    bool HasChallenges { get; }
    bool HasAlternatives { get; }
    bool HasMutations { get; }

    void RefreshFromCoordinator();
}
