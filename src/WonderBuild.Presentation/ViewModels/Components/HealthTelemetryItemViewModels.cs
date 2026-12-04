using System;
using System.Collections.Generic;
using WonderBuild.Core.Telemetry;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.ViewModels.Components;

/// <summary>
/// Presentation item ViewModel for a retried prompt attempt.
/// </summary>
public sealed class PromptRetryItemViewModel : ViewModelBase
{
    public Guid RetryId { get; }
    public DateTime Timestamp { get; }
    public string TimestampText => Timestamp.ToLocalTime().ToString("HH:mm:ss.fff");
    public string PhaseName { get; }
    public string ProfileName { get; }
    public string ModelName { get; }
    public string AttemptDisplay { get; }
    public string? ErrorMessage { get; }
    public string SummaryText => $"[{TimestampText}] [{PhaseName}] {ProfileName} ({ModelName}) — Attempt {AttemptDisplay}: {ErrorMessage ?? "Unknown transport error"}";

    public PromptRetryItemViewModel(PromptRetryRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        RetryId = record.RetryId;
        Timestamp = record.TimestampUtc;
        PhaseName = record.PhaseName;
        ProfileName = record.ProfileName;
        ModelName = record.ModelName;
        AttemptDisplay = record.AttemptDisplay;
        ErrorMessage = record.ErrorMessage;
    }
}

/// <summary>
/// Presentation item ViewModel for a missing file requested during Phase 1 planning.
/// </summary>
public sealed class Phase1MissingFileItemViewModel : ViewModelBase
{
    public Guid RecordId { get; }
    public DateTime Timestamp { get; }
    public string TimestampText => Timestamp.ToLocalTime().ToString("HH:mm:ss.fff");
    public string FilePath { get; }
    public string? WorkspacePath { get; }
    public Phase1ContextFileStatus Status { get; }
    public string StatusText => Status switch
    {
        Phase1ContextFileStatus.Unresolved => "Unresolved",
        Phase1ContextFileStatus.ReadFailed => "Read failed",
        Phase1ContextFileStatus.BlockedByUnresolvedRequest => "Blocked by unresolved file",
        Phase1ContextFileStatus.EditorDisconnected => "Editor disconnected",
        Phase1ContextFileStatus.TerminalPass => "No further planning pass",
        Phase1ContextFileStatus.Cancelled => "Cancelled",
        Phase1ContextFileStatus.Loaded => "Loaded",
        Phase1ContextFileStatus.AlreadyLoaded => "Already in context",
        _ => "Requested"
    };

    public Phase1MissingFileItemViewModel(Guid recordId, DateTime timestampUtc, Phase1ContextFileOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        RecordId = recordId;
        Timestamp = timestampUtc;
        FilePath = outcome.RequestedPath;
        WorkspacePath = outcome.WorkspacePath;
        Status = outcome.Status;
    }
}
