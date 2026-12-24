using System;

namespace WonderBuild.Presentation.Abstractions;

public interface ISessionInteractionGate
{
    bool CanSwitchSession { get; }
    bool CanSwitchTask { get; }

    /// <summary>
    /// Whether a task's live staging session may be shown: as <see cref="CanSwitchTask"/>, except that a generating run
    /// and a direct apply in the editor do not block it (nothing is restored from history over the session).
    /// </summary>
    bool CanSelectLiveSession { get; }
    bool CanCreateSession { get; }
    bool CanDeleteSession { get; }
    string? LockReason { get; }
    event Action? GateStateChanged;

    void SetExecutingSwitch(bool isExecuting);
}