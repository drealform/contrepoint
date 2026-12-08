namespace WonderBuild.Presentation.Staging.Services;

/// <summary>
/// Which change of a queue comes next: the first open one after a given change, wrapping around to the start. The one
/// definition Inspection Focus (moving on after a change), Arm next and the Next marker on the graph share.
/// </summary>
public static class ApplyCursor
{
    /// <summary>A change still to apply: not applied, rejected, skipped or failed (an armed or conflicting one is open).</summary>
    public static bool IsOpen(IMutationVertexProjection change) =>
        !change.IsRejected && change.State is MutationState.Pending or MutationState.Active or MutationState.Copied or MutationState.Conflict;

    /// <summary>
    /// The first open change after <paramref name="afterIndex"/>, wrapping around; the change at <paramref name="afterIndex"/>
    /// itself comes last. A negative index starts at the beginning. Null when no change is open.
    /// </summary>
    public static MutationVertex? Next(IReadOnlyList<IMutationVertexProjection> queue, int afterIndex) => Next(queue, afterIndex, IsOpen);

    /// <summary>The same walk for the first change matching <paramref name="predicate"/> (Inspection Focus's start: a loaded one).</summary>
    public static MutationVertex? Next(IReadOnlyList<IMutationVertexProjection> queue, int afterIndex, Func<MutationVertex, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(predicate);
        int count = queue.Count;
        if (count == 0) return null;

        int start = afterIndex < 0 || afterIndex >= count ? count - 1 : afterIndex;
        for (int step = 1; step <= count; step++)
        {
            if (queue[(start + step) % count] is MutationVertex candidate && predicate(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>The position of the change with <paramref name="mutationId"/> (ids compare ignoring case), or -1.</summary>
    public static int IndexOf(IReadOnlyList<IMutationVertexProjection> queue, string? mutationId)
    {
        ArgumentNullException.ThrowIfNull(queue);
        if (string.IsNullOrEmpty(mutationId)) return -1;
        for (int i = 0; i < queue.Count; i++)
        {
            if (string.Equals(queue[i].Id, mutationId, StringComparison.OrdinalIgnoreCase)) return i;
        }
        return -1;
    }

    /// <summary>The position of the change with <paramref name="scopedId"/>, or -1.</summary>
    public static int IndexOf(IReadOnlyList<IMutationVertexProjection> queue, ScopedMutationId? scopedId)
    {
        ArgumentNullException.ThrowIfNull(queue);
        if (scopedId is not { } wanted) return -1;
        for (int i = 0; i < queue.Count; i++)
        {
            if (queue[i].ScopedId.Equals(wanted)) return i;
        }
        return -1;
    }
}
