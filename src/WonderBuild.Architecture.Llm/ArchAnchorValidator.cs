using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level1;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Architecture.Llm;

public sealed record ArchAnchorDraft(string RelativeFilePath, string SymbolPath);

public sealed record ArchStepDraft(
    string Id,
    string Title,
    string BehaviorSummary,
    string Kind,
    IReadOnlyList<ArchAnchorDraft>? Anchors,
    string? InvariantNote = null,
    string? Flow = null,
    string? RoomHint = null);

public sealed record ArchStepEdgeDraft(
    string SourceStepId,
    string TargetStepId,
    string? ConditionLabel = null,
    bool IsErrorBranch = false,
    bool IsParallel = false);

public sealed record ArchExternalPortalDraft(
    string TargetSubsystemId,
    string? TargetStepId,
    string Label,
    bool IsIncoming = false,
    string? FromStepId = null);

/// <param name="MainFlow">The title of the flow the model calls the main one (the lobby); null when it names none.</param>
public sealed record ArchLevel1Draft(
    IReadOnlyList<ArchStepDraft>? Steps,
    IReadOnlyList<ArchStepEdgeDraft>? Edges,
    IReadOnlyList<ArchExternalPortalDraft>? Portals = null,
    string? MainFlow = null);

public sealed record ArchRejectedAnchor(
    string StepId,
    string FilePath,
    string SymbolPath,
    string Reason);

public sealed record ArchAnchorValidationResult(
    ArchLevel1Graph Graph,
    IReadOnlyList<ArchRejectedAnchor> RejectedAnchors);

/// <summary>
/// Grounds every LLM-proposed Level 1 anchor against <see cref="WorkspaceSymbolMapPayload"/>: strips hallucinated
/// files or symbols immediately, and stamps ground-truth <c>SignatureHash</c>, <c>BodyHash</c>, line spans, and
/// <c>SyncedCommitSha</c> on verified anchors.
/// </summary>
public static class ArchAnchorValidator
{
    public static ArchAnchorValidationResult ValidateAndBuild(
        string subsystemId,
        ArchLevel1Draft draft,
        WorkspaceSymbolMapPayload symbolMap,
        IReadOnlyList<string> mappedSubsystemFiles,
        string? syncedCommitSha = null,
        string? syncedBranch = null,
        Func<string, string?>? fileTextProvider = null,
        IReadOnlyCollection<string>? knownStepIds = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subsystemId);
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(symbolMap);

        var normalizedRoots = WorkspaceSymbolFormatter.NormalizeRoots(symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots);
        var outlineByRelPath = ArchOutlineIndex.For(symbolMap);

        var fileTextCache = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var rejected = new List<ArchRejectedAnchor>();
        var steps = new List<ArchStepNode>();
        var validStepIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var flows = BuildFlows(subsystemId, draft.Steps, draft.MainFlow);
        int hints = 0;

        foreach (var stepDraft in draft.Steps ?? Array.Empty<ArchStepDraft>())
        {
            if (string.IsNullOrWhiteSpace(stepDraft.Title)) continue;

            // INVARIANT: every id leaves here in the stored form (ArchStepIds), whatever form the model gave it in.
            string stepId = ArchStepIds.For(subsystemId, ArchStepIds.HasName(subsystemId, stepDraft.Id) ? stepDraft.Id : stepDraft.Title);
            if (!validStepIds.Add(stepId)) continue;

            var kind = ParseStepKind(stepDraft.Kind);
            var verifiedAnchors = new List<ArchAnchor>();
            var seenAnchorKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var anchorDraft in stepDraft.Anchors ?? Array.Empty<ArchAnchorDraft>())
            {
                string rawFile = anchorDraft.RelativeFilePath?.Trim() ?? string.Empty;
                string rawSym = anchorDraft.SymbolPath?.Trim() ?? string.Empty;
                string relPath = ArchSymbolUtilities.NormalizeRelativePath(rawFile, normalizedRoots);

                if (relPath.Length == 0 || !outlineByRelPath.TryGetValue(relPath, out var outline))
                {
                    rejected.Add(new ArchRejectedAnchor(stepId, rawFile, rawSym, $"File '{rawFile}' does not exist in workspace outline."));
                    continue;
                }

                // One symbol, or the overload group a bare path over several overloads denotes.
                IReadOnlyList<OutlineSymbol> matched = Array.Empty<OutlineSymbol>();
                if (!string.IsNullOrWhiteSpace(rawSym))
                {
                    matched = ArchSymbolUtilities.ResolveAnchorSymbols(outline, rawSym);
                    if (matched.Count == 0)
                    {
                        rejected.Add(new ArchRejectedAnchor(stepId, relPath, rawSym, $"Symbol '{rawSym}' not found in '{relPath}'."));
                        continue;
                    }
                }

                string dedupKey = $"{relPath}::{rawSym}";
                if (!seenAnchorKeys.Add(dedupKey)) continue;

                // The file text is the host-independent signature source as well as the body source.
                string? text = ArchAnchorFactory.ReadFileTextCached(relPath, symbolMap.WorkspaceRoot, fileTextCache, fileTextProvider, normalizedRoots);
                verifiedAnchors.Add(ArchAnchorFactory.Create(relPath, outline, rawSym, matched, text, syncedCommitSha));
            }

            steps.Add(new ArchStepNode(
                Id: stepId,
                SubsystemId: subsystemId,
                Title: stepDraft.Title.Trim(),
                BehaviorSummary: stepDraft.BehaviorSummary?.Trim() ?? string.Empty,
                Kind: kind,
                Anchors: verifiedAnchors,
                InvariantNote: string.IsNullOrWhiteSpace(stepDraft.InvariantNote) ? null : stepDraft.InvariantNote.Trim(),
                FlowId: FlowIdOf(flows, stepDraft.Flow),
                // At most MaxRoomHints per answer, in step order: a model that marks every step marks none in particular.
                RoomHint: !string.IsNullOrWhiteSpace(stepDraft.RoomHint) && hints++ < MaxRoomHints ? stepDraft.RoomHint.Trim() : null));
        }

        var edges = new List<ArchStepEdge>();
        var seenEdges = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var edgeDraft in draft.Edges ?? Array.Empty<ArchStepEdgeDraft>())
        {
            if (string.IsNullOrWhiteSpace(edgeDraft.SourceStepId) || string.IsNullOrWhiteSpace(edgeDraft.TargetStepId)) continue;
            string src = ArchStepIds.For(subsystemId, edgeDraft.SourceStepId);
            string tgt = ArchStepIds.For(subsystemId, edgeDraft.TargetStepId);
            // An edge may end at a step the graph already has (Map the rest links new steps to the mapped flow).
            bool Known(string id) => validStepIds.Contains(id) || knownStepIds?.Contains(id, StringComparer.OrdinalIgnoreCase) == true;
            if (!Known(src) || !Known(tgt) || string.Equals(src, tgt, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string key = $"{src}->{tgt}|{edgeDraft.IsErrorBranch}";
            if (!seenEdges.Add(key)) continue;

            edges.Add(new ArchStepEdge(
                Id: ArchStepEdge.IdFor(src, tgt, edgeDraft.IsErrorBranch),
                SourceStepId: src,
                TargetStepId: tgt,
                ConditionLabel: string.IsNullOrWhiteSpace(edgeDraft.ConditionLabel) ? null : edgeDraft.ConditionLabel.Trim(),
                IsErrorBranch: edgeDraft.IsErrorBranch,
                IsParallel: edgeDraft.IsParallel));
        }

        var portals = new List<ArchExternalPortal>();
        int portalIdx = 0;
        foreach (var portalDraft in draft.Portals ?? Array.Empty<ArchExternalPortalDraft>())
        {
            if (string.IsNullOrWhiteSpace(portalDraft.TargetSubsystemId) || string.IsNullOrWhiteSpace(portalDraft.Label)) continue;
            string? from = string.IsNullOrWhiteSpace(portalDraft.FromStepId) ? null : ArchStepIds.For(subsystemId, portalDraft.FromStepId);
            string targetSubsystemId = portalDraft.TargetSubsystemId.Trim();
            portals.Add(new ArchExternalPortal(
                Id: $"portal:{subsystemId}:{++portalIdx}",
                TargetSubsystemId: targetSubsystemId,
                // The other project's step, in that project's stored form.
                TargetStepId: string.IsNullOrWhiteSpace(portalDraft.TargetStepId) ? null : ArchStepIds.For(targetSubsystemId, portalDraft.TargetStepId),
                Label: portalDraft.Label.Trim(),
                IsIncoming: portalDraft.IsIncoming,
                // Only a step of this answer: a portal names the step it leaves from, never one it made up.
                FromStepId: !string.IsNullOrEmpty(from) && validStepIds.Contains(from) ? validStepIds.First(id => string.Equals(id, from, StringComparison.OrdinalIgnoreCase)) : null));
        }

        var graph = new ArchLevel1Graph(
            SubsystemId: subsystemId,
            Steps: steps,
            Edges: edges,
            Portals: portals,
            MappedFiles: mappedSubsystemFiles.Select(f => ArchSymbolUtilities.NormalizeRelativePath(f, normalizedRoots)).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            SyncedCommitSha: syncedCommitSha,
            SyncedAtUtc: DateTime.UtcNow,
            AllowedDivergenceKeys: Array.Empty<string>(),
            SyncedBranch: syncedBranch,
            Flows: flows.Count > 0 ? flows : null);

        return new ArchAnchorValidationResult(graph, rejected);
    }

    /// <summary>
    /// The flows the draft's step titles name, in first-use order, ids <c>flow:&lt;subsystem&gt;:&lt;slug&gt;</c> (the same title
    /// gives the same id, so an Update finds the flows it keeps). <see cref="ArchPatchReconciler.MergeLevel1"/> drops them
    /// again when fewer than two remain in use.
    /// </summary>
    internal static IReadOnlyList<ArchLevel1Flow> BuildFlows(string subsystemId, IReadOnlyList<ArchStepDraft>? steps, string? mainFlow = null)
    {
        var flows = new List<ArchLevel1Flow>();
        string? main = string.IsNullOrWhiteSpace(mainFlow) ? null : mainFlow.Trim();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var title in (steps ?? Array.Empty<ArchStepDraft>()).Select(s => s.Flow?.Trim()))
        {
            if (string.IsNullOrEmpty(title) || !seen.Add(title)) continue;
            // Titles that differ only in punctuation share a slug, and a suffixed slug can equal another title's
            // ("Run_-3"): count up until the id is free, so no two flows ever share one.
            string baseId = ArchSymbolUtilities.CreateSlugId($"flow:{subsystemId}", title);
            string id = baseId;
            for (int n = 2; !ids.Add(id); n++) id = $"{baseId}-{n}";
            // The flow the answer names as main is the lobby (ArchRoomTree); a name matching no step's flow marks none.
            flows.Add(new ArchLevel1Flow(id, title, IsMain: string.Equals(title, main, StringComparison.OrdinalIgnoreCase)));
        }

        return flows;
    }

    /// <summary>The most steps one answer may mark with a room hint; later marks are dropped.</summary>
    public const int MaxRoomHints = 3;

    private static string? FlowIdOf(IReadOnlyList<ArchLevel1Flow> flows, string? title) =>
        string.IsNullOrWhiteSpace(title)
            ? null
            : flows.FirstOrDefault(f => string.Equals(f.Title, title.Trim(), StringComparison.OrdinalIgnoreCase))?.Id;

    private static ArchStepKind ParseStepKind(string? kind)
    {
        if (string.IsNullOrWhiteSpace(kind)) return ArchStepKind.Step;
        return kind.Trim().ToLowerInvariant() switch
        {
            "decision" => ArchStepKind.Decision,
            "boundary" => ArchStepKind.Boundary,
            "errorhandler" or "error_handler" or "error" => ArchStepKind.ErrorHandler,
            _ => ArchStepKind.Step
        };
    }
}
