using System;
using System.Collections.Generic;
using System.Globalization;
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
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Architecture.Llm;

/// <summary>The parsed Refine Subsystems answer, not yet applied (apply it to the current record).</summary>
public sealed record ArchSubsystemRefineResult(
    IReadOnlyList<ArchGroupProposal> Groups,
    IReadOnlyList<ArchSubsystemRenameProposal> Renames,
    TokenUsageInfo? Usage)
{
    /// <summary>Validates the answer against <paramref name="current"/> (<see cref="ArchSubsystemGrouping.ApplyRefinement"/>).</summary>
    public ArchRefinementOutcome ApplyTo(WorkspaceArchitectureRecord current) =>
        ArchSubsystemGrouping.ApplyRefinement(current, Groups, Renames);
}

/// <summary>
/// On-demand, user-confirmed <b>Refine Subsystems</b>: one LLM call that proposes semantic Level 0 groups and optional
/// subsystem renames. Built like <see cref="ArchLevel1ExtractionService"/>: the same transport delegate, a JSON reply
/// against <see cref="ArchRefineDraftSchema"/> (never a registered tool, so T0 and every other prompt stay byte-identical),
/// one retry with the reason when the answer does not parse, and an estimate built by the same code as the request.
/// The input is compact and deterministic: per Primary subsystem its id, title, root, file count, up to
/// <see cref="MaxTypeNames"/> most-referenced type names and its Level 0 neighbours, plus the user-edited groups as fixed.
/// </summary>
public sealed class ArchSubsystemRefineService
{
    public const int MaxAttempts = 2;

    /// <summary>Most type names listed per subsystem (fewer when the prompt exceeds <see cref="InputTokenBudget"/>).</summary>
    public const int MaxTypeNames = 10;

    /// <summary>Most outgoing and incoming neighbours listed per subsystem (fewer over budget).</summary>
    public const int MaxNeighbors = 6;

    /// <summary>Token budget of the subsystem listing; over it, type names and neighbours are cut deterministically.</summary>
    public const int InputTokenBudget = 6_000;

    public const string OutputName = "submit_subsystem_groups";

    private readonly ArchExtractionTransport _transport;
    private readonly IPromptCatalog _prompts;

    public ArchSubsystemRefineService(LlmServiceFactory llmFactory, IPromptCatalog prompts)
        : this(ArchStructuredLlmRunner.CreateDefaultTransport(llmFactory ?? throw new ArgumentNullException(nameof(llmFactory))), prompts)
    {
    }

    public ArchSubsystemRefineService(ArchExtractionTransport transport, IPromptCatalog prompts)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _prompts = prompts ?? throw new ArgumentNullException(nameof(prompts));
    }

    /// <summary>The answer's structured output; deliberately not in <see cref="OrchestrationToolSpecs.All"/> (see the Level 1 one).</summary>
    public static StructuredOutputSpec CreateOutputSpec(IPromptCatalog prompts) =>
        ArchStructuredLlmRunner.CreateOutputSpec<ArchRefineDraftSchema>(prompts, OutputName);

    /// <summary>True when the record has at least two Primary subsystems outside user-edited groups.</summary>
    public static bool CanRefine(WorkspaceArchitectureRecord? record)
    {
        if (record == null) return false;
        var fixedMembers = new HashSet<string>(
            ArchSubsystemGrouping.EffectiveGroups(record).Where(g => g.IsUserEdited).SelectMany(g => g.MemberIds),
            StringComparer.OrdinalIgnoreCase);
        return record.Subsystems.Count(s => ArchSubsystemGrouping.IsGroupable(s) && !fixedMembers.Contains(s.Id)) >= ArchSubsystemGrouping.MinMembers;
    }

    /// <summary>
    /// Input tokens (0 LLM cost) of exactly the request <see cref="RefineAsync"/> sends with the same arguments, as that
    /// profile's transport sends it (always a JSON reply); without a profile, the JSON instruction with the schema.
    /// </summary>
    public int EstimateRefineTokens(
        WorkspaceArchitectureRecord record,
        WorkspaceSymbolMapPayload? symbolMap,
        ModelProviderConfig? profile = null,
        string? reasoningEffort = null)
    {
        ArgumentNullException.ThrowIfNull(record);
        return ArchStructuredLlmRunner.EstimateSentTokens(
            BuildMessages(BuildUserPrompt(record, symbolMap)), CreateOutputSpec(_prompts), profile, reasoningEffort);
    }

    /// <summary>
    /// Sends the refine request (only on an explicit user click) and returns the parsed answer. It is not applied:
    /// the caller applies it to the record as it is when the answer arrives (<see cref="ArchSubsystemRefineResult.ApplyTo"/>).
    /// </summary>
    public async Task<ArchSubsystemRefineResult> RefineAsync(
        WorkspaceArchitectureRecord record,
        WorkspaceSymbolMapPayload? symbolMap,
        ModelProviderConfig profile,
        string? reasoningEffort,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(profile);

        var (draft, usage) = await ArchStructuredLlmRunner.ExecuteAsync(
            _transport,
            profile,
            reasoningEffort,
            BuildUserPrompt(record, symbolMap),
            BuildMessages,
            err => "\n\n" + _prompts.Format(PromptIds.AskArchitectureRefineRetry, ("error", err)),
            CreateOutputSpec(_prompts),
            ParseDraft,
            MaxAttempts,
            "Refine names",
            ct).ConfigureAwait(false);
        return new ArchSubsystemRefineResult(draft.ToGroupProposals(), draft.ToRenameProposals(), usage);
    }

    internal static (ArchRefineDraftSchema? Draft, string? Error) ParseDraft(string? raw)
    {
        if (!JsonExtraction.TryDeserializeBalancedJson<ArchRefineDraftSchema>(
                raw ?? string.Empty, ArchStructuredLlmRunner.DraftJsonOptions, d => d.Groups == null ? 0 : d.Groups.Count + 1, out var draft, out string? parseError))
        {
            return (null, $"The subsystem groups could not be read: {parseError ?? "no groups JSON in the answer"}.");
        }

        if (draft.Groups == null)
        {
            return (null, "The answer has no 'groups' list: give the groups (an empty list when nothing should be grouped).");
        }

        return (draft, null);
    }

    private IReadOnlyList<LlmChatMessage> BuildMessages(string userPrompt) => new[]
    {
        new LlmChatMessage(LlmRole.System, _prompts.Get(PromptIds.AskArchitectureRefine)),
        new LlmChatMessage(LlmRole.User, userPrompt)
    };

    /// <summary>
    /// The deterministic subsystem listing. Over <see cref="InputTokenBudget"/> it lists fewer type names, then fewer
    /// neighbours, then none of either; the subsystems themselves are always all listed.
    /// </summary>
    internal static string BuildUserPrompt(WorkspaceArchitectureRecord record, WorkspaceSymbolMapPayload? symbolMap)
    {
        var groupable = record.Subsystems.Where(ArchSubsystemGrouping.IsGroupable)
            .OrderBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Id, StringComparer.Ordinal)
            .ToList();
        var fixedGroups = ArchSubsystemGrouping.EffectiveGroups(record).Where(g => g.IsUserEdited).ToList();
        var typeNames = TopTypeNames(record, symbolMap, groupable);

        (int Types, int Neighbors)[] tiers = [(MaxTypeNames, MaxNeighbors), (5, 4), (3, 3), (0, 2), (0, 0)];
        string text = string.Empty;
        foreach (var (types, neighbors) in tiers)
        {
            text = Render(record, groupable, fixedGroups, typeNames, types, neighbors);
            if (TokenEstimator.EstimateTokens(text) <= InputTokenBudget) break;
        }
        return text;
    }

    private static string Render(
        WorkspaceArchitectureRecord record,
        IReadOnlyList<ArchSubsystemNode> groupable,
        IReadOnlyList<ArchSubsystemGroup> fixedGroups,
        IReadOnlyDictionary<string, IReadOnlyList<string>> typeNames,
        int maxTypes,
        int maxNeighbors)
    {
        var titleById = record.Subsystems.ToDictionary(s => s.Id, s => s.Title, StringComparer.OrdinalIgnoreCase);
        var groupableIds = new HashSet<string>(groupable.Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
        string Title(string id) => titleById.TryGetValue(id, out var t) ? t : id;

        var sb = new StringBuilder();
        sb.AppendLine($"Workspace subsystems ({groupable.Count.ToString(CultureInfo.InvariantCulture)} projects to organize):");
        foreach (var sub in groupable)
        {
            sb.Append("- id: ").Append(sub.Id).Append(" | title: ").Append(sub.Title);
            if (sub.IsUserPinned) sb.Append(" (named by the user)");
            sb.Append(" | root: ").Append(sub.RootPath)
              .Append(" | files: ").Append(sub.FileCount.ToString(CultureInfo.InvariantCulture)).AppendLine();

            if (maxTypes > 0 && typeNames.TryGetValue(sub.Id, out var names) && names.Count > 0)
            {
                sb.Append("  types: ").AppendLine(string.Join(", ", names.Take(maxTypes)));
            }

            if (maxNeighbors > 0)
            {
                AppendNeighbors(sb, "  uses: ", record.SubsystemEdges
                    .Where(e => string.Equals(e.SourceId, sub.Id, StringComparison.OrdinalIgnoreCase) && titleById.ContainsKey(e.TargetId))
                    .Select(e => (Title(e.TargetId), e.ReferenceCount)), maxNeighbors);
                AppendNeighbors(sb, "  used by: ", record.SubsystemEdges
                    .Where(e => string.Equals(e.TargetId, sub.Id, StringComparison.OrdinalIgnoreCase) && titleById.ContainsKey(e.SourceId))
                    .Select(e => (Title(e.SourceId), e.ReferenceCount)), maxNeighbors);
            }
        }

        if (fixedGroups.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Fixed groups (kept as they are; do not use their members):");
            foreach (var g in fixedGroups)
            {
                sb.Append("- ").Append(g.Title).Append(": ")
                  .AppendLine(string.Join(", ", g.MemberIds.Where(groupableIds.Contains)));
            }
        }

        return sb.ToString().TrimEnd();
    }

    private static void AppendNeighbors(StringBuilder sb, string label, IEnumerable<(string Title, int Refs)> neighbors, int max)
    {
        var list = neighbors
            .OrderByDescending(n => n.Refs)
            .ThenBy(n => n.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(n => n.Title, StringComparer.Ordinal)
            .ToList();
        if (list.Count == 0) return;
        sb.Append(label).Append(string.Join(", ", list.Take(max).Select(n => $"{n.Title} ({n.Refs.ToString(CultureInfo.InvariantCulture)})")));
        if (list.Count > max) sb.Append($", +{(list.Count - max).ToString(CultureInfo.InvariantCulture)} more");
        sb.AppendLine();
    }

    /// <summary>
    /// Per subsystem: the type names other subsystems reference most (from the incoming Level 0 edges' contracts), then
    /// its own top-level type names (from the symbol map, by name) to fill up to <see cref="MaxTypeNames"/>.
    /// </summary>
    private static Dictionary<string, IReadOnlyList<string>> TopTypeNames(
        WorkspaceArchitectureRecord record,
        WorkspaceSymbolMapPayload? symbolMap,
        IReadOnlyList<ArchSubsystemNode> groupable)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        ArchSubsystemMembership? membership = symbolMap != null ? ArchSubsystemMembership.For(record, symbolMap) : null;
        Dictionary<string, FileSymbolOutline>? outlineByPath = null;
        if (symbolMap != null)
        {
            var roots = WorkspaceSymbolFormatter.NormalizeRoots(symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots);
            outlineByPath = new Dictionary<string, FileSymbolOutline>(StringComparer.OrdinalIgnoreCase);
            foreach (var o in symbolMap.Outlines)
            {
                string rel = ArchSymbolUtilities.NormalizeRelativePath(o.FilePath, roots);
                if (rel.Length > 0) outlineByPath.TryAdd(rel, o);
            }
        }

        foreach (var sub in groupable)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var e in record.SubsystemEdges.Where(e => string.Equals(e.TargetId, sub.Id, StringComparison.OrdinalIgnoreCase)))
            {
                foreach (var c in e.ReferencedContracts ?? Array.Empty<string>())
                {
                    if (string.IsNullOrWhiteSpace(c)) continue;
                    counts[c] = counts.TryGetValue(c, out int n) ? n + 1 : 1;
                }
            }

            var names = counts
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => kv.Key)
                .Take(MaxTypeNames)
                .ToList();

            if (names.Count < MaxTypeNames && membership != null && outlineByPath != null)
            {
                var own = new SortedSet<string>(StringComparer.Ordinal);
                foreach (var file in membership.FilesOf(sub.Id))
                {
                    if (!outlineByPath.TryGetValue(file, out var outline)) continue;
                    foreach (var name in TopLevelTypeNames(outline.Symbols)) own.Add(name);
                }
                foreach (var name in own)
                {
                    if (names.Count >= MaxTypeNames) break;
                    if (!names.Contains(name, StringComparer.Ordinal)) names.Add(name);
                }
            }

            result[sub.Id] = names;
        }
        return result;
    }

    /// <summary>Top-level type declarations, looking through namespace/module containers with signatures stripped.</summary>
    private static IEnumerable<string> TopLevelTypeNames(IReadOnlyList<OutlineSymbol>? symbols) =>
        ArchSymbolUtilities.EnumerateTopLevelTypes(symbols)
            .Select(s => ArchSymbolUtilities.StripSignatureParameters(s.Name))
            .Where(n => n.Length > 0);
}
