using System;

namespace WonderBuild.Presentation.Abstractions;

public interface ISessionInteractionGate
{
    bool CanSwitchSession { get; }
    bool CanSwitchTask { get; }

    /// <summary>
    /// Whether a task's live staging session may be shown: as <see cref="CanSwitchTask"/>, except that a generating run
    /// does not block it (nothing is restored from history).
    /// </summary>
    bool CanSelectLiveSession { get; }
    bool CanCreateSession { get; }
    bool CanDeleteSession { get; }
    string? LockReason { get; }
    event Action? GateStateChanged;

    void SetExecutingSwitch(bool isExecuting);
}