using System;
using System.Collections.Generic;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Presentation.Abstractions;

public enum CorrectionState
{
    None,
    Checking,
    Clean,
    ErrorsFound,
    ErrorsRemaining,
    Submitted
}

/// <summary>What the correction pass found after a plan's mutations were all resolved.</summary>
public sealed record CorrectionStatus(CorrectionState State, IReadOnlyList<WorkspaceDiagnostic> Errors)
{
    public static CorrectionStatus Hidden { get; } = new(CorrectionState.None, Array.Empty<WorkspaceDiagnostic>());
    public static CorrectionStatus Checking { get; } = new(CorrectionState.Checking, Array.Empty<WorkspaceDiagnostic>());
    public static CorrectionStatus Clean { get; } = new(CorrectionState.Clean, Array.Empty<WorkspaceDiagnostic>());
}
