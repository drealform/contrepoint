namespace WonderBuild.Architecture;

/// <summary>
/// One L1-Exact call-edge fetch: the edges Hands found (null when none), and whether Hands answered for every target.
/// <see cref="IsComplete"/> is false when Hands' time budget ran out (the targets left are in
/// <see cref="SkippedTargets"/>, as <c>file:symbol</c>), when the query failed or went unanswered, or when no editor is
/// connected: such edges are a partial answer and must not be kept as the final one.
/// </summary>
public sealed record ArchExactCallEdgesResult(
    IReadOnlyList<ArchSymbolCallEdge>? Edges,
    bool IsComplete,
    IReadOnlyList<string> SkippedTargets)
{
    public static ArchExactCallEdgesResult None(bool isComplete) => new(null, isComplete, Array.Empty<string>());
}
