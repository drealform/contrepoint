namespace WonderBuild.Core.Models;

/// <summary>
/// Represents the deterministic lifecycle state of a mutation independently of any UI projection.
/// </summary>
public enum MutationLifecycleState
{
    /// <summary>
    /// Initial state: awaiting synthesis or queued for processing.
    /// </summary>
    Pending,

    /// <summary>
    /// Staged with replacement snippet and verified search anchor; ready to be armed.
    /// </summary>
    Ready,

    /// <summary>
    /// Active in IDE peripheral: snippet staged on clipboard, editor anchored, watcher active.
    /// </summary>
    Armed,

    /// <summary>
    /// Applied on disk and verified by the host editor or certified manually by the developer.
    /// </summary>
    Applied,

    /// <summary>
    /// Rejected or bypassed by the developer; excluded from auto-advance.
    /// </summary>
    Discarded,

    /// <summary>
    /// Document changed externally or anchor invalidated, causing an edit conflict.
    /// </summary>
    Conflict
}