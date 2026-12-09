using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Contracts.Workspace;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Level1;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Orchestration;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Core.Prompts;
using WonderBuild.Core.Telemetry;

namespace WonderBuild.Architecture.Llm;

/// <summary>Prompt and outline building and token estimation of <see cref="ArchLevel1ExtractionService"/>.</summary>
public sealed partial class ArchLevel1ExtractionService
{
    private IReadOnlyList<LlmChatMessage> BuildMessages(string userPrompt) => new[]
    {
        new LlmChatMessage(LlmRole.System, _prompts.Get(PromptIds.AskArchitectureExtract)),
        new LlmChatMessage(LlmRole.User, userPrompt)
    };

    /// <summary>
    /// The estimate of <paramref name="messages"/> as the transport sends them for <paramref name="output"/>
    /// (<see cref="StructuredOutputInstructions.AsSent"/> with <see cref="AsJsonReplyProfile"/>).
    /// </summary>
    internal static int EstimateSentTokens(
        IReadOnlyList<LlmChatMessage> messages, StructuredOutputSpec output, ModelProviderConfig? profile, string? reasoningEffort) =>
        ArchStructuredLlmRunner.EstimateSentTokens(messages, output, profile, reasoningEffort);

    private (string Prompt, List<string> MatchedFiles) BuildExtractionUserPrompt(
        ArchSubsystemNode subsystem,
        WorkspaceSymbolMapPayload symbolMap,
        IReadOnlyList<ArchSubsystemEdge>? neighborEdges,
        ArchSubsystemMembership membership)
    {
        var normalizedRoots = WorkspaceSymbolFormatter.NormalizeRoots(symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots);
        var matcher = ArchSubsystemMembership.FileFilterFor(subsystem, membership);

        var matchedOutlines = new List<FileSymbolOutline>();
        var matchedFiles = new List<string>();
        foreach (var fileOutline in symbolMap.Outlines)
        {
            string rel = ArchSymbolUtilities.NormalizeRelativePath(fileOutline.FilePath, normalizedRoots);
            if (rel.Length > 0 && matcher(rel))
            {
                matchedOutlines.Add(fileOutline);
                matchedFiles.Add(rel);
            }
        }

        var contracts = (neighborEdges ?? Array.Empty<ArchSubsystemEdge>())
            .SelectMany(e => e.ReferencedContracts ?? Array.Empty<string>())
            .ToList();
        var outline = FormatBudgetedOutline(
            matchedOutlines, $"=== SUBSYSTEM OUTLINE: {subsystem.Title} ===", symbolMap, contracts, ArchMapTuning.MapTokenBudget,
            ReferenceWeights(matchedOutlines, normalizedRoots));

        var sb = new StringBuilder();
        sb.AppendLine($"Subsystem: {subsystem.Title} (id: {subsystem.Id})");
        if (!string.IsNullOrWhiteSpace(subsystem.Summary)) sb.AppendLine($"Summary: {subsystem.Summary}");
        if (!string.IsNullOrWhiteSpace(subsystem.InvariantNote)) sb.AppendLine($"Pinned Invariant: {subsystem.InvariantNote}");
        AppendFocus(sb, subsystem.MapFocus);

        if (neighborEdges is { Count: > 0 })
        {
            sb.AppendLine("Known Neighbor Subsystems:");
            foreach (var edge in neighborEdges.Take(12))
            {
                sb.AppendLine($"- {edge.SourceId} -> {edge.TargetId} ({string.Join(", ", (edge.ReferencedContracts ?? Array.Empty<string>()).Take(6))})");
            }
        }

        AppendTrimmedNote(sb, outline, ArchMapTuning.MapTokenBudget);
        if (IsMultiFlow(matchedFiles.Count, outline)) AppendFlowsNote(sb, matchedFiles.Count);
        sb.AppendLine();
        sb.Append(outline.Text);
        return (sb.ToString(), matchedFiles);
    }

    /// <summary>The Map the rest prompt, and the files of it the budget left as paths only.</summary>
    private (string Prompt, IReadOnlyList<string> PathOnlyFiles) BuildRestUserPrompt(
        ArchSubsystemNode subsystem,
        IReadOnlyList<string> uncoveredRelativeFiles,
        WorkspaceSymbolMapPayload symbolMap)
    {
        var normalizedRoots = WorkspaceSymbolFormatter.NormalizeRoots(symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots);
        var wanted = new HashSet<string>(
            uncoveredRelativeFiles.Select(f => ArchSymbolUtilities.NormalizeRelativePath(f, normalizedRoots)),
            StringComparer.OrdinalIgnoreCase);
        var outlines = symbolMap.Outlines
            .Where(o => wanted.Contains(ArchSymbolUtilities.NormalizeRelativePath(o.FilePath, normalizedRoots)))
            .ToList();
        var outline = FormatBudgetedOutline(
            outlines, $"=== FILES NO STEP COVERS: {subsystem.Title} ===", symbolMap, Array.Empty<string>(), ArchMapTuning.MapTokenBudget);

        var graph = subsystem.Level1Graph;
        var stepLines = (graph?.Steps ?? Array.Empty<ArchStepNode>())
            .Select(s =>
            {
                string? flow = graph!.SafeFlows.FirstOrDefault(f => string.Equals(f.Id, s.FlowId, StringComparison.OrdinalIgnoreCase))?.Title;
                return $"- {ArchStepIds.ForModel(subsystem.Id, s.Id)} · {s.Title}{(flow != null ? $" · {flow}" : string.Empty)}";
            });

        var sb = new StringBuilder();
        sb.AppendLine($"Subsystem: {subsystem.Title} (id: {subsystem.Id})");
        if (!string.IsNullOrWhiteSpace(subsystem.Summary)) sb.AppendLine($"Summary: {subsystem.Summary}");
        if (!string.IsNullOrWhiteSpace(subsystem.InvariantNote)) sb.AppendLine($"Pinned Invariant: {subsystem.InvariantNote}");
        AppendFocus(sb, subsystem.MapFocus);
        sb.AppendLine();
        sb.AppendLine(_prompts.Format(PromptIds.AskArchitectureRest, ("steps", string.Join("\n", stepLines))));
        AppendTrimmedNote(sb, outline, ArchMapTuning.MapTokenBudget);
        sb.AppendLine();
        sb.Append(outline.Text);
        return (sb.ToString(), outline.PathOnlyFiles ?? Array.Empty<string>());
    }

    private string BuildPatchUserPrompt(
        ArchSubsystemNode subsystem,
        IReadOnlyList<string> changedRelativeFiles,
        WorkspaceSymbolMapPayload symbolMap)
    {
        var normalizedRoots = WorkspaceSymbolFormatter.NormalizeRoots(symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots);
        var changedSet = new HashSet<string>(
            changedRelativeFiles.Select(f => ArchSymbolUtilities.NormalizeRelativePath(f, normalizedRoots)),
            StringComparer.OrdinalIgnoreCase);

        var changedOutlines = symbolMap.Outlines
            .Where(o => changedSet.Contains(ArchSymbolUtilities.NormalizeRelativePath(o.FilePath, normalizedRoots)))
            .ToList();

        string compactExisting = subsystem.Level1Graph != null
            ? SerializeCompactLevel1(subsystem.Level1Graph)
            : "{\"steps\":[],\"edges\":[]}";

        var outline = FormatBudgetedOutline(
            changedOutlines, "=== CHANGED FILE OUTLINES ===", symbolMap, Array.Empty<string>(), ArchMapTuning.MapTokenBudget);

        var sb = new StringBuilder();
        sb.AppendLine($"Reconcile Level 1 behavioral steps for subsystem '{subsystem.Title}' ({subsystem.Id}).");
        sb.AppendLine("Preserve existing step IDs wherever possible and update only affected steps, anchors, and edges.");
        // The project's note holds on an Update as on a Map.
        if (!string.IsNullOrWhiteSpace(subsystem.InvariantNote)) sb.AppendLine($"Pinned Invariant: {subsystem.InvariantNote}");
        sb.AppendLine();
        sb.AppendLine("Current Level 1 JSON:");
        sb.AppendLine(compactExisting);
        AppendTrimmedNote(sb, outline, ArchMapTuning.MapTokenBudget);
        // A flow mapped as several flows keeps them on Update; its size is the files it was mapped over.
        if (subsystem.Level1Graph is { } existing && existing.SafeFlows.Count > 0)
        {
            AppendFlowsNote(sb, existing.MappedFiles?.Count ?? 0);
        }
        sb.AppendLine();
        sb.Append(outline.Text);
        return sb.ToString();
    }

    /// <summary>
    /// A subsystem above <see cref="MultiFlowFileThreshold"/> files, or whose outline had to be cut, is mapped as several
    /// flows (one per entry point) instead of one chain of at most 15 steps.
    /// </summary>
    internal static bool IsMultiFlow(int fileCount, BudgetedOutline outline) => fileCount > MultiFlowFileThreshold || outline.IsTrimmed;

    private void AppendFlowsNote(StringBuilder sb, int fileCount)
    {
        sb.AppendLine();
        sb.AppendLine(_prompts.Format(PromptIds.AskArchitectureFlows,
            ("files", fileCount.ToString(System.Globalization.CultureInfo.InvariantCulture))));
    }

    /// <summary>
    /// The reference weight of each file when <see cref="ArchMapTuning.ReferenceRankedOutline"/> is on: how many files it
    /// uses minus how many use it (a shared type everything uses ranks low, an orchestrator high); null when off.
    /// </summary>
    internal static Func<string, double>? ReferenceWeights(IReadOnlyList<FileSymbolOutline> outlines, IReadOnlyList<string> normalizedRoots)
    {
        if (!ArchMapTuning.ReferenceRankedOutline) return null;
        var graph = ArchFileReferenceGraph.From(outlines.Select(o => (ArchSymbolUtilities.NormalizeRelativePath(o.FilePath, normalizedRoots), o)));
        return path => graph.OutDegree(path) - graph.InDegree(path);
    }

    /// <summary>The user's optional focus text for this map (<see cref="ArchSubsystemNode.MapFocus"/> or a room's); nothing when empty.</summary>
    private void AppendFocus(StringBuilder sb, string? focus)
    {
        if (string.IsNullOrWhiteSpace(focus)) return;
        sb.AppendLine(_prompts.Format(PromptIds.AskArchitectureFocus, ("focus", focus.Trim())));
    }

    private void AppendTrimmedNote(StringBuilder sb, BudgetedOutline outline, int budget)
    {
        if (!outline.IsTrimmed) return;
        sb.AppendLine();
        sb.AppendLine(_prompts.Format(PromptIds.AskArchitectureOutlineTrimmed,
            ("budget", budget.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("reduced", outline.ReducedFiles.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("names", outline.NameOnlyFiles.ToString(System.Globalization.CultureInfo.InvariantCulture))));
    }

    /// <summary>
    /// An outline cut to a token budget: how many files lost their signatures and how many kept only their path, and
    /// those paths (<see cref="PathOnlyFiles"/>: the model saw no symbol of them).
    /// </summary>
    internal sealed record BudgetedOutline(string Text, int ReducedFiles, int NameOnlyFiles, IReadOnlyList<string>? PathOnlyFiles = null)
    {
        public bool IsTrimmed => ReducedFiles > 0 || NameOnlyFiles > 0;
    }

    private enum OutlineTier
    {
        PathOnly,
        Packed,
        Extended
    }

    /// <summary>
    /// The Extended outline of <paramref name="outlines"/> when it fits <paramref name="budget"/>. Otherwise files are
    /// ranked by behavior (files with methods before files of records, enums and interfaces; then behavior types named in
    /// <paramref name="contracts"/>; then most methods; then path), so orchestrators keep their signatures: the top
    /// ones keep Extended within half the budget the paths leave, the next get their packed member list
    /// (<see cref="AstDetailLevel.Discovery"/>, no signatures) while it fits, leftover budget upgrades packed files to
    /// Extended, and the rest are listed by path only. Deterministic for the same input, so an estimate matches the
    /// request. When even the paths exceed the budget they are all still listed: an anchor needs its file.
    /// <paramref name="weight"/> (a file's relative path to a score, higher first) ranks right after "has methods":
    /// a room call ranks by nearness to its step, the reference-ranked Map by references
    /// (<see cref="ReferenceWeights"/>).
    /// </summary>
    internal static BudgetedOutline FormatBudgetedOutline(
        IReadOnlyList<FileSymbolOutline> outlines,
        string header,
        WorkspaceSymbolMapPayload symbolMap,
        IReadOnlyCollection<string> contracts,
        int budget,
        Func<string, double>? weight = null)
    {
        string full = WorkspaceSymbolFormatter.FormatOutlines(
            outlines, header, symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots, AstDetailLevel.Extended);
        if (outlines.Count == 0 || TokenEstimator.EstimateTokens(full) <= budget) return new BudgetedOutline(full, 0, 0);

        var normalizedRoots = WorkspaceSymbolFormatter.NormalizeRoots(symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots);
        var contractSet = new HashSet<string>(
            contracts.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim().Split('.')[0]),
            StringComparer.Ordinal);

        var ranked = outlines
            .Select(o => (Outline: o, Path: ArchSymbolUtilities.NormalizeRelativePath(o.FilePath, normalizedRoots), Behavior: BehaviorOf(o.Symbols)))
            .OrderByDescending(f => f.Behavior.Methods > 0)
            .ThenByDescending(f => weight?.Invoke(f.Path) ?? 0)
            .ThenByDescending(f => f.Behavior.TypeNames.Count(contractSet.Contains))
            .ThenByDescending(f => f.Behavior.Methods)
            .ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.Path, StringComparer.Ordinal)
            .ToList();

        // Per-file cost of each tier, from the file rendered alone minus the section frame.
        int frame = TokenEstimator.EstimateTokens($"{header}\n{WorkspaceSymbolFormatter.OutlineLegend}\n{new string('=', header.Length)}");
        int Cost(FileSymbolOutline file, AstDetailLevel level) => Math.Max(1, TokenEstimator.EstimateTokens(
            WorkspaceSymbolFormatter.FormatOutlines(new[] { file }, header, symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots, level)) - frame);
        int PathCost(string path) => TokenEstimator.EstimateTokens(path) + 1;

        var tiers = new OutlineTier[ranked.Count];
        var packedCost = new int[ranked.Count];
        var extendedCost = new int[ranked.Count];
        int used = TokenEstimator.EstimateTokens(NameOnlySectionHeader) + frame;
        for (int i = 0; i < ranked.Count; i++)
        {
            used += PathCost(ranked[i].Path);
            packedCost[i] = Cost(ranked[i].Outline, AstDetailLevel.Discovery);
            extendedCost[i] = Cost(ranked[i].Outline, AstDetailLevel.Extended);
        }

        // 1. The top-ranked files keep Extended, in rank order, within half of what the paths leave free.
        int extendedCap = used + Math.Max(0, budget - used) / 2;
        for (int i = 0; i < ranked.Count; i++)
        {
            int delta = extendedCost[i] - PathCost(ranked[i].Path);
            if (used + delta > extendedCap) break;
            used += delta;
            tiers[i] = OutlineTier.Extended;
        }

        // 2. The others get their packed member list, in rank order, while it fits.
        for (int i = 0; i < ranked.Count; i++)
        {
            if (tiers[i] != OutlineTier.PathOnly) continue;
            int delta = packedCost[i] - PathCost(ranked[i].Path);
            if (used + delta > budget) continue;
            used += delta;
            tiers[i] = OutlineTier.Packed;
        }

        // 3. What is left upgrades packed files to Extended, in rank order.
        for (int i = 0; i < ranked.Count; i++)
        {
            if (tiers[i] != OutlineTier.Packed) continue;
            int delta = extendedCost[i] - packedCost[i];
            if (used + delta > budget) continue;
            used += delta;
            tiers[i] = OutlineTier.Extended;
        }

        // The per-file costs are an approximation of the whole; demote from the lowest rank until the render fits.
        var result = Render();
        for (int i = ranked.Count - 1; i >= 0 && TokenEstimator.EstimateTokens(result.Text) > budget; i--)
        {
            while (tiers[i] != OutlineTier.PathOnly && TokenEstimator.EstimateTokens(result.Text) > budget)
            {
                tiers[i]--;
                result = Render();
            }
        }

        return result;

        BudgetedOutline Render()
        {
            var levels = new Dictionary<FileSymbolOutline, AstDetailLevel>(ReferenceEqualityComparer.Instance);
            var pathsOnly = new List<string>();
            int reduced = 0;
            for (int i = 0; i < ranked.Count; i++)
            {
                switch (tiers[i])
                {
                    case OutlineTier.Extended:
                        levels[ranked[i].Outline] = AstDetailLevel.Extended;
                        break;
                    case OutlineTier.Packed:
                        levels[ranked[i].Outline] = AstDetailLevel.Discovery;
                        reduced++;
                        break;
                    default:
                        pathsOnly.Add(ranked[i].Path);
                        break;
                }
            }

            var sb = new StringBuilder();
            if (levels.Count > 0)
            {
                sb.Append(WorkspaceSymbolFormatter.FormatOutlines(
                    levels.Keys, header, symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots, o => levels[o]));
            }

            if (pathsOnly.Count > 0)
            {
                if (sb.Length > 0) sb.AppendLine().AppendLine();
                sb.AppendLine(NameOnlySectionHeader);
                foreach (var group in pathsOnly
                             .GroupBy(p => p.Contains('/') ? p[..p.LastIndexOf('/')] : ".", StringComparer.OrdinalIgnoreCase)
                             .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
                {
                    sb.Append(group.Key).Append(": ")
                        .AppendLine(string.Join(", ", group.Select(p => p.Contains('/') ? p[(p.LastIndexOf('/') + 1)..] : p)
                            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)));
                }

                sb.Append(new string('=', NameOnlySectionHeader.Length));
            }

            return new BudgetedOutline(sb.ToString(), reduced, pathsOnly.Count, pathsOnly);
        }
    }

    /// <summary>
    /// A file's behavior for ranking: the names of its top-level types that carry behavior (not records, enums,
    /// interfaces or methodless DTOs, per <see cref="ArchSymbolUtilities.IsContractOrDtoType"/>) and the methods they
    /// declare, plus top-level functions. Contract and DTO files score zero, as the prompt tells the model to skip them.
    /// </summary>
    private static (IReadOnlyList<string> TypeNames, int Methods) BehaviorOf(IReadOnlyList<OutlineSymbol>? symbols)
    {
        var names = new List<string>();
        int methods = 0;
        foreach (var symbol in TopLevelSymbols(symbols))
        {
            if (ArchSymbolUtilities.IsMethodKind(symbol.Kind))
            {
                methods++;
            }
            else if (ArchSymbolUtilities.IsTypeKind(symbol.Kind) && !ArchSymbolUtilities.IsContractOrDtoType(symbol))
            {
                names.Add(symbol.Name);
                methods += symbol.Children!.Count(c => ArchSymbolUtilities.IsMethodKind(c.Kind));
            }
        }

        return (names, methods);
    }

    /// <summary>Top-level declarations, looking through namespace/module containers.</summary>
    private static IEnumerable<OutlineSymbol> TopLevelSymbols(IReadOnlyList<OutlineSymbol>? symbols) =>
        (symbols ?? Array.Empty<OutlineSymbol>()).SelectMany(s =>
            s.Kind.ToLowerInvariant() is "namespace" or "module" or "package" && s.Children is { Count: > 0 } children
                ? TopLevelSymbols(children)
                : new[] { s });

    private static string SerializeCompactLevel1(ArchLevel1Graph graph)
    {
        // The model sees and returns the short ids (ArchStepIds); the validator stores them with the project again.
        string ModelId(string id) => ArchStepIds.ForModel(graph.SubsystemId, id);
        var compact = new
        {
            steps = graph.Steps.Select(s => new
            {
                id = ModelId(s.Id),
                title = s.Title,
                behaviorSummary = s.BehaviorSummary,
                kind = s.Kind.ToString(),
                flow = graph.SafeFlows.FirstOrDefault(f => string.Equals(f.Id, s.FlowId, StringComparison.OrdinalIgnoreCase))?.Title,
                isUserPinned = s.IsUserPinned,
                anchors = s.SafeAnchors.Select(a => new { relativeFilePath = a.RelativeFilePath, symbolPath = a.SymbolPath })
            }),
            edges = graph.Edges.Select(e => new
            {
                sourceStepId = ModelId(e.SourceStepId),
                targetStepId = ModelId(e.TargetStepId),
                conditionLabel = e.ConditionLabel,
                isErrorBranch = e.IsErrorBranch,
                runsInParallel = e.IsParallel
            })
        };
        return JsonSerializer.Serialize(compact);
    }
}
