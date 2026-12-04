namespace WonderBuild.Core.Models;

/// <summary>
/// Authoritative bidirectional mapping between the IPC/presentation <see cref="MutationState"/>
/// and the domain lifecycle <see cref="MutationLifecycleState"/>.
/// </summary>
/// <remarks>
/// The two enums are separate on purpose: the lifecycle is the engine's model, <see cref="MutationState"/> is what views,
/// history and Hands see. The mapping is lossy by design:
/// <list type="bullet">
/// <item><see cref="MutationState.Active"/> and the legacy <see cref="MutationState.Copied"/> are both Armed.</item>
/// <item><see cref="MutationState.Error"/> (code generation failed) has no lifecycle value: the change has no code, so the
/// engine sees it as Pending. On the way back the caller's current state is passed as <c>fallbackState</c>, so a change
/// in Error stays in Error until it is generated again.</item>
/// </list>
/// </remarks>
public static class MutationStateMapper
{
    public static MutationLifecycleState ToLifecycleState(this MutationState state, bool isLoaded = true) => state switch
    {
        MutationState.Active => MutationLifecycleState.Armed,
        MutationState.Copied => MutationLifecycleState.Armed,
        MutationState.Applied => MutationLifecycleState.Applied,
        MutationState.Skipped => MutationLifecycleState.Discarded,
        MutationState.Conflict => MutationLifecycleState.Conflict,
        MutationState.Pending or MutationState.Error => isLoaded ? MutationLifecycleState.Ready : MutationLifecycleState.Pending,
        _ => isLoaded ? MutationLifecycleState.Ready : MutationLifecycleState.Pending
    };

    public static MutationState ToPresentationState(
        this MutationLifecycleState lifecycleState,
        bool isLoaded = true,
        MutationState fallbackState = MutationState.Pending) => lifecycleState switch
    {
        MutationLifecycleState.Armed => MutationState.Active,
        MutationLifecycleState.Applied => MutationState.Applied,
        MutationLifecycleState.Discarded => MutationState.Skipped,
        MutationLifecycleState.Conflict => MutationState.Conflict,

        // Pending or Ready: a loaded change is Pending in the queue; an unloaded one keeps its state (Pending or Error).
        _ => isLoaded ? MutationState.Pending : fallbackState
    };
}
