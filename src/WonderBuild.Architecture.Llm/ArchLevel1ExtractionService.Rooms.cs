using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level1;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Architecture.Llm;

public sealed partial class ArchLevel1ExtractionService
{
    /// <summary>
    /// The prompt of Expand into a room (<see cref="ExpandRoomAsync"/>): the step, the existing steps by id, the
    /// optional focus, and the outline of <paramref name="files"/> in the order given (the step's own files first) within
    /// <see cref="ArchMapTuning.RoomTokenBudget"/>.
    /// </summary>
    private string BuildRoomUserPrompt(
        ArchSubsystemNode subsystem, ArchStepNode step, IReadOnlyList<string> files, WorkspaceSymbolMapPayload symbolMap, string? focus,
        IReadOnlyList<ArchStepNode>? with = null)
    {
        var graph = subsystem.Level1Graph!;
        string flow = graph.SafeFlows.FirstOrDefault(f => string.Equals(f.Id, step.FlowId, StringComparison.OrdinalIgnoreCase))?.Title ?? subsystem.Title;
        var outline = RoomOutline(subsystem, files, symbolMap);

        var sb = new StringBuilder();
        sb.AppendLine($"Subsystem: {subsystem.Title} (id: {subsystem.Id})");
        if (!string.IsNullOrWhiteSpace(subsystem.InvariantNote)) sb.AppendLine($"Pinned Invariant: {subsystem.InvariantNote}");
        if (!string.IsNullOrWhiteSpace(step.InvariantNote)) sb.AppendLine($"Step invariant: {step.InvariantNote}");
        AppendFocus(sb, focus);
        sb.AppendLine();
        sb.AppendLine(_prompts.Format(PromptIds.AskArchitectureRoom,
            ("step", step.Title), ("stepId", ArchStepIds.ForModel(subsystem.Id, step.Id)), ("flow", flow), ("summary", WithTakenIn(subsystem.Id, step.BehaviorSummary, with)),
            ("steps", StepLines(graph, graph.Steps))));
        AppendTrimmedNote(sb, outline, ArchMapTuning.RoomTokenBudget);
        sb.AppendLine();
        sb.Append(outline.Text);
        return sb.ToString();
    }

    /// <summary>The prompt of Remap this room (<see cref="RemapRoomAsync"/>).</summary>
    private string BuildRoomRemapUserPrompt(
        ArchSubsystemNode subsystem, string flowId, IReadOnlyList<string> files, WorkspaceSymbolMapPayload symbolMap, string? focus)
    {
        var graph = subsystem.Level1Graph!;
        var tree = ArchRoomTree.From(graph);
        var room = tree?.Find(flowId) ?? throw new InvalidOperationException("Remap this room needs a room of a map with rooms.");
        var roomIds = new HashSet<string>(tree.StepIdsOf(room.FlowId), StringComparer.OrdinalIgnoreCase);
        var outline = RoomOutline(subsystem, files, symbolMap);

        var sb = new StringBuilder();
        sb.AppendLine($"Subsystem: {subsystem.Title} (id: {subsystem.Id})");
        if (!string.IsNullOrWhiteSpace(subsystem.InvariantNote)) sb.AppendLine($"Pinned Invariant: {subsystem.InvariantNote}");
        AppendFocus(sb, focus);
        sb.AppendLine();
        sb.AppendLine(_prompts.Format(PromptIds.AskArchitectureRoomRemap,
            ("room", room.Title),
            ("steps", string.Join("\n", graph.Steps.Where(s => roomIds.Contains(s.Id)).Select(s => $"- {ArchStepIds.ForModel(subsystem.Id, s.Id)} · {s.Title}"))),
            ("others", StepLines(graph, graph.Steps.Where(s => !roomIds.Contains(s.Id))))));
        AppendTrimmedNote(sb, outline, ArchMapTuning.RoomTokenBudget);
        sb.AppendLine();
        sb.Append(outline.Text);
        return sb.ToString();
    }

    /// <summary>
    /// The step's summary, then the neighbouring steps the room takes in too (Expand with …): the room maps the inside of
    /// all of them, and they leave the flow, so they are not returned either.
    /// </summary>
    private static string WithTakenIn(string subsystemId, string summary, IReadOnlyList<ArchStepNode>? with) =>
        with is not { Count: > 0 }
            ? summary
            : summary.TrimEnd() + " The room takes in " + (with.Count == 1 ? "this neighbouring step too" : "these neighbouring steps too") +
              ", so map what happens inside " + (with.Count == 1 ? "it" : "them") + " as well (do not return " +
              (with.Count == 1 ? "it" : "them") + "): " + string.Join("; ", with.Select(w => $"{w.Title} (id {ArchStepIds.ForModel(subsystemId, w.Id)}): {w.BehaviorSummary}"));

    private static string StepLines(ArchLevel1Graph graph, IEnumerable<ArchStepNode> steps) => string.Join("\n", steps.Select(s =>
    {
        string? flow = graph.SafeFlows.FirstOrDefault(f => string.Equals(f.Id, s.FlowId, StringComparison.OrdinalIgnoreCase))?.Title;
        return $"- {ArchStepIds.ForModel(graph.SubsystemId, s.Id)} · {s.Title}{(flow != null ? $" · {flow}" : string.Empty)}";
    }));

    /// <summary>The room's files within the room budget, ranked in the order given (nearest the step first).</summary>
    private static BudgetedOutline RoomOutline(ArchSubsystemNode subsystem, IReadOnlyList<string> files, WorkspaceSymbolMapPayload symbolMap)
    {
        var normalizedRoots = WorkspaceSymbolFormatter.NormalizeRoots(symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots);
        var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files) order.TryAdd(ArchSymbolUtilities.NormalizeRelativePath(file, normalizedRoots), order.Count);
        var outlines = symbolMap.Outlines
            .Where(o => order.ContainsKey(ArchSymbolUtilities.NormalizeRelativePath(o.FilePath, normalizedRoots)))
            .OrderBy(o => order[ArchSymbolUtilities.NormalizeRelativePath(o.FilePath, normalizedRoots)])
            .ToList();
        return FormatBudgetedOutline(outlines, $"=== ROOM OUTLINE: {subsystem.Title} ===", symbolMap, Array.Empty<string>(),
            ArchMapTuning.RoomTokenBudget, path => order.TryGetValue(path, out int i) ? -i : -order.Count);
    }

    /// <summary>Estimates input tokens (0 LLM cost) of <see cref="ExpandRoomAsync"/> with the same arguments.</summary>
    public int EstimateRoomTokens(
        ArchSubsystemNode subsystem, string stepId, IReadOnlyList<string> files, WorkspaceSymbolMapPayload symbolMap,
        string? focus = null, ModelProviderConfig? profile = null, string? reasoningEffort = null, IReadOnlyList<string>? withStepIds = null)
    {
        var step = StepOf(subsystem, stepId);
        return EstimateSentTokens(BuildMessages(BuildRoomUserPrompt(subsystem, step, files, symbolMap, focus, TakenIn(subsystem, withStepIds))),
            CreateOutputSpec(_prompts), profile, reasoningEffort);
    }

    private static IReadOnlyList<ArchStepNode>? TakenIn(ArchSubsystemNode subsystem, IReadOnlyList<string>? withStepIds) =>
        withStepIds is { Count: > 0 } ? withStepIds.Select(id => StepOf(subsystem, id)).ToList() : null;

    /// <summary>Estimates input tokens (0 LLM cost) of <see cref="RemapRoomAsync"/> with the same arguments.</summary>
    public int EstimateRoomRemapTokens(
        ArchSubsystemNode subsystem, string flowId, IReadOnlyList<string> files, WorkspaceSymbolMapPayload symbolMap,
        string? focus = null, ModelProviderConfig? profile = null, string? reasoningEffort = null) =>
        EstimateSentTokens(BuildMessages(BuildRoomRemapUserPrompt(subsystem, flowId, files, symbolMap, focus)), CreateOutputSpec(_prompts), profile, reasoningEffort);

    /// <summary>
    /// Expand into a room: maps the logic behind one step (its files and the uncovered code they reach,
    /// <paramref name="files"/>) as new steps; with <paramref name="withStepIds"/>, the logic of those neighbouring steps
    /// too (the room takes them in). Returns only the validated new part, anchored in the files sent; the caller adds it
    /// as a room (<see cref="ArchPatchReconciler.AppendRoom"/>, then <see cref="ArchPatchReconciler.TakeIntoRoomStep"/>)
    /// to the flow as it is when it commits.
    /// </summary>
    public Task<ArchLevel1ExtendResult> ExpandRoomAsync(
        ArchSubsystemNode subsystem, string stepId, IReadOnlyList<string> files, WorkspaceSymbolMapPayload symbolMap,
        ModelProviderConfig profile, string? reasoningEffort, string? focus = null,
        string? syncedCommitSha = null, string? syncedBranch = null, Func<string, string?>? fileTextProvider = null, CancellationToken ct = default,
        IReadOnlyList<string>? withStepIds = null)
    {
        var step = StepOf(subsystem, stepId);
        return RoomCallAsync(subsystem, files, symbolMap, profile, reasoningEffort,
            BuildRoomUserPrompt(subsystem, step, files, symbolMap, focus, TakenIn(subsystem, withStepIds)), syncedCommitSha, syncedBranch, fileTextProvider, ct);
    }

    /// <summary>
    /// Remap this room: maps the room again over <paramref name="files"/> (its steps' files and what they reach).
    /// Returns the validated answer; the caller puts it in the room's place (<see cref="ArchPatchReconciler.ReplaceRoom"/>).
    /// </summary>
    public Task<ArchLevel1ExtendResult> RemapRoomAsync(
        ArchSubsystemNode subsystem, string flowId, IReadOnlyList<string> files, WorkspaceSymbolMapPayload symbolMap,
        ModelProviderConfig profile, string? reasoningEffort, string? focus = null,
        string? syncedCommitSha = null, string? syncedBranch = null, Func<string, string?>? fileTextProvider = null, CancellationToken ct = default) =>
        RoomCallAsync(subsystem, files, symbolMap, profile, reasoningEffort,
            BuildRoomRemapUserPrompt(subsystem, flowId, files, symbolMap, focus), syncedCommitSha, syncedBranch, fileTextProvider, ct);

    private async Task<ArchLevel1ExtendResult> RoomCallAsync(
        ArchSubsystemNode subsystem, IReadOnlyList<string> files, WorkspaceSymbolMapPayload symbolMap,
        ModelProviderConfig profile, string? reasoningEffort, string userPrompt,
        string? syncedCommitSha, string? syncedBranch, Func<string, string?>? fileTextProvider, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var existing = subsystem.Level1Graph ?? throw new InvalidOperationException("A room needs a mapped flow.");
        var (draft, usage) = await RequestDraftAsync(profile, reasoningEffort, userPrompt, ct).ConfigureAwait(false);
        var validated = ArchAnchorValidator.ValidateAndBuild(
            subsystem.Id, draft, symbolMap, files, syncedCommitSha, syncedBranch, fileTextProvider,
            knownStepIds: existing.Steps.Select(s => s.Id).ToList());

        // Anchors only in the files sent: a room shows the code behind its step, not the rest of the project.
        // A step whose every anchor was outside them is about code the room does not hold: it is dropped with its edges.
        var allowed = new HashSet<string>(validated.Graph.MappedFiles ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        // Edges to steps already on the map (the door step) stay.
        var trimmed = validated.Graph.Steps
            .Select(s => (Step: s, Kept: s.SafeAnchors.Where(a => allowed.Contains(a.RelativeFilePath)).ToList()))
            .ToList();
        var dropped = new HashSet<string>(
            trimmed.Where(x => x.Kept.Count == 0 && x.Step.SafeAnchors.Count > 0).Select(x => x.Step.Id), StringComparer.OrdinalIgnoreCase);
        var inRoom = validated.Graph with
        {
            Steps = trimmed.Where(x => !dropped.Contains(x.Step.Id)).Select(x => x.Step with { Anchors = x.Kept }).ToList(),
            Edges = validated.Graph.Edges.Where(e => !dropped.Contains(e.SourceStepId) && !dropped.Contains(e.TargetStepId)).ToList(),
            Portals = validated.Graph.Portals?.Where(p => p.FromStepId == null || !dropped.Contains(p.FromStepId)).ToList()
        };
        return new ArchLevel1ExtendResult(inRoom, validated.RejectedAnchors, usage);
    }

    private static ArchStepNode StepOf(ArchSubsystemNode subsystem, string stepId) =>
        subsystem.Level1Graph?.Steps.FirstOrDefault(s => string.Equals(s.Id, stepId, StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidOperationException($"Step '{stepId}' is not in the flow of {subsystem.Title}.");
}
