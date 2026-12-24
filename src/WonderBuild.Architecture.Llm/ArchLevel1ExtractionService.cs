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

/// <summary>
/// Transport delegate for on-demand Architecture DAG LLM calls (never mutates PromptCacheLedger). <paramref name="output"/>
/// is the structured answer asked for; the transport adds its output instruction
/// (<see cref="StructuredOutputInstructions.AsSent"/>), so <paramref name="messages"/> carry none. The service always
/// passes a profile without forced tool choice (<see cref="ArchLevel1ExtractionService.AsJsonReplyProfile"/>), so the
/// answer is a JSON reply and no tool list is sent.
/// </summary>
public delegate Task<(string Content, TokenUsageInfo? Usage)> ArchExtractionTransport(
    ModelProviderConfig profile,
    string? reasoningEffort,
    IReadOnlyList<LlmChatMessage> messages,
    StructuredOutputSpec output,
    CancellationToken ct);

/// <summary>
/// A Map/Remap or Update answer, validated but not yet merged: <see cref="Graph"/> is the model's flow alone. The caller
/// merges it once, into the flow as it is when it commits (<see cref="ArchPatchReconciler.ApplyToRecord"/>), so edits
/// made while the model ran (a deleted step or edge, a pin, a title) are kept and nothing deleted comes back.
/// </summary>
public sealed record ArchLevel1ExtractionResult(
    ArchLevel1Graph Graph,
    IReadOnlyList<ArchRejectedAnchor> RejectedAnchors,
    TokenUsageInfo? Usage);

/// <summary>
/// A Map the rest answer, validated but not yet merged: <see cref="Added"/> holds only the new steps (anchored in the
/// files sent), their edges, flows and portals, and the files sent as its <see cref="ArchLevel1Graph.MappedFiles"/>.
/// No step means the model found nothing worth a step in those files. <see cref="PathOnlyFiles"/> are the files the
/// token budget sent as a path only: the model never saw their code, so finding no step in them proves nothing.
/// </summary>
public sealed record ArchLevel1ExtendResult(
    ArchLevel1Graph Added,
    IReadOnlyList<ArchRejectedAnchor> RejectedAnchors,
    TokenUsageInfo? Usage,
    IReadOnlyList<string>? PathOnlyFiles = null)
{
    /// <summary>
    /// The files of <paramref name="sent"/> the model saw the code of (not <see cref="PathOnlyFiles"/>): only these may be
    /// remembered as holding no step (<see cref="ArchLevel1Graph.NoStepFiles"/>).
    /// </summary>
    public IReadOnlyList<ArchCheckedFile> Seen(IReadOnlyList<ArchCheckedFile> sent)
    {
        if (PathOnlyFiles is not { Count: > 0 } pathOnly) return sent;
        var skip = new HashSet<string>(pathOnly.Select(p => ArchSymbolUtilities.NormalizeRelativePath(p)), StringComparer.OrdinalIgnoreCase);
        return sent.Where(f => !skip.Contains(ArchSymbolUtilities.NormalizeRelativePath(f.RelativeFilePath))).ToList();
    }
}

/// <summary>
/// On-demand, user-confirmed Level 1 behavioral flow extractor and dirty-step patcher.
/// Computes pre-call token estimates for UI confirmation buttons, dispatches through
/// <see cref="LlmDispatchPhases.ArchitectureExtraction"/> with the user's chosen <c>IModelChoice</c> profile as a structured
/// JSON-reply call (<see cref="CreateOutputSpec"/>, re-sent once with the reason when the answer is rejected), validates every anchor
/// via <see cref="ArchAnchorValidator"/>, and reconciles patches via <see cref="ArchPatchReconciler"/>.
/// </summary>
public sealed partial class ArchLevel1ExtractionService
{
    /// <summary>One re-dispatch when the answer does not parse or has no step, as the planning call does.</summary>
    public const int MaxAttempts = 2;

    /// <summary>Above this many files a subsystem is mapped as several flows (<see cref="IsMultiFlow"/>).</summary>
    public const int MultiFlowFileThreshold = 40;

    internal const string NameOnlySectionHeader = "=== FILES LISTED BY PATH ONLY ===";

    private readonly ArchExtractionTransport _transport;
    private readonly IPromptCatalog _prompts;

    public ArchLevel1ExtractionService(LlmServiceFactory llmFactory, IPromptCatalog prompts)
        : this(CreateDefaultTransport(llmFactory ?? throw new ArgumentNullException(nameof(llmFactory))), prompts)
    {
    }

    public ArchLevel1ExtractionService(ArchExtractionTransport transport, IPromptCatalog prompts)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _prompts = prompts ?? throw new ArgumentNullException(nameof(prompts));
    }

    /// <summary>Names the answer's schema in the logs and the JSON response format; never a registered tool.</summary>
    public const string OutputName = "submit_architecture_flow";

    /// <summary>
    /// The Level 1 flow's structured output, with the catalog's current field descriptions (<c>schema.arch.*</c>). It is
    /// deliberately not in <see cref="OrchestrationToolSpecs.All"/>: that list is the T0 tool manifest of every request,
    /// and this rare on-demand call must leave it (and every other prompt) byte-for-byte unchanged. Hence no tool
    /// description, and the call always asks for a JSON reply (<see cref="AsJsonReplyProfile"/>).
    /// </summary>
    public static StructuredOutputSpec CreateOutputSpec(IPromptCatalog prompts) =>
        ArchStructuredLlmRunner.CreateOutputSpec<ArchLevel1DraftSchema>(prompts, OutputName);

    /// <summary>
    /// <paramref name="profile"/> without forced tool choice, so the transport asks for a JSON reply (the JSON
    /// instruction, or the profile's strict response format) as for any non-forced profile, and sends no tool list.
    /// </summary>
    public static ModelProviderConfig AsJsonReplyProfile(ModelProviderConfig profile) =>
        ArchStructuredLlmRunner.AsJsonReplyProfile(profile);

    /// <summary>The note added to a re-dispatch after a rejected answer, so the model fixes what was wrong.</summary>
    public static string RetryNote(IPromptCatalog prompts, string error)
    {
        ArgumentNullException.ThrowIfNull(prompts);
        return "\n\n" + prompts.Format(PromptIds.AskArchitectureRetry, ("error", error));
    }

    /// <summary>
    /// Estimates input tokens (0 LLM cost) for the toolbar confirmation button before extracting Level 1: the request
    /// <see cref="ExtractAsync"/> sends with the same arguments, built by the same code. With <paramref name="profile"/>
    /// it is the request as that profile's transport sends it (always a JSON reply, <see cref="AsJsonReplyProfile"/>);
    /// without one it counts the JSON instruction with the schema, the most a profile can be sent.
    /// <paramref name="membership"/> (the pass's <see cref="ArchSubsystemMembership"/>) limits the outline to the files
    /// the subsystem owns, so a root-level or enclosing project never includes its nested projects' files.
    /// </summary>
    public int EstimateExtractionTokens(
        ArchSubsystemNode subsystem,
        WorkspaceSymbolMapPayload symbolMap,
        ArchSubsystemMembership membership,
        IReadOnlyList<ArchSubsystemEdge>? neighborEdges = null,
        ModelProviderConfig? profile = null,
        string? reasoningEffort = null)
    {
        ArgumentNullException.ThrowIfNull(subsystem);
        ArgumentNullException.ThrowIfNull(symbolMap);
        ArgumentNullException.ThrowIfNull(membership);

        var (userPrompt, _) = BuildExtractionUserPrompt(subsystem, symbolMap, neighborEdges, membership);
        return EstimateSentTokens(BuildMessages(userPrompt), CreateOutputSpec(_prompts), profile, reasoningEffort);
    }

    /// <summary>
    /// Estimates input tokens (0 LLM cost) for updating only dirty/drifted files in an existing Level 1 graph, as
    /// <see cref="EstimateExtractionTokens"/> does for <see cref="PatchAsync"/>.
    /// </summary>
    public int EstimatePatchTokens(
        ArchSubsystemNode subsystem,
        IReadOnlyList<string> changedRelativeFiles,
        WorkspaceSymbolMapPayload symbolMap,
        ModelProviderConfig? profile = null,
        string? reasoningEffort = null)
    {
        ArgumentNullException.ThrowIfNull(subsystem);
        ArgumentNullException.ThrowIfNull(changedRelativeFiles);
        ArgumentNullException.ThrowIfNull(symbolMap);

        string userPrompt = BuildPatchUserPrompt(subsystem, changedRelativeFiles, symbolMap);
        return EstimateSentTokens(BuildMessages(userPrompt), CreateOutputSpec(_prompts), profile, reasoningEffort);
    }

    /// <summary>
    /// Extracts a full Level 1 behavioral DAG for <paramref name="subsystem"/> on explicit user confirmation.
    /// <paramref name="syncedCommitSha"/>/<paramref name="syncedBranch"/> become the graph's own baseline stamp (pass
    /// HEAD and the current branch at extraction time). <paramref name="membership"/> limits the prompt and the
    /// allowed anchor files to the files the subsystem owns. Returns the validated answer, not merged
    /// (<see cref="ArchLevel1ExtractionResult"/>).
    /// </summary>
    public async Task<ArchLevel1ExtractionResult> ExtractAsync(
        ArchSubsystemNode subsystem,
        WorkspaceSymbolMapPayload symbolMap,
        ArchSubsystemMembership membership,
        ModelProviderConfig profile,
        string? reasoningEffort,
        IReadOnlyList<ArchSubsystemEdge>? neighborEdges = null,
        string? syncedCommitSha = null,
        string? syncedBranch = null,
        Func<string, string?>? fileTextProvider = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(subsystem);
        ArgumentNullException.ThrowIfNull(membership);
        ArgumentNullException.ThrowIfNull(symbolMap);
        ArgumentNullException.ThrowIfNull(profile);

        var (userPrompt, matchedFiles) = BuildExtractionUserPrompt(subsystem, symbolMap, neighborEdges, membership);
        var (draft, usage) = await RequestDraftAsync(profile, reasoningEffort, userPrompt, ct).ConfigureAwait(false);

        var validated = ArchAnchorValidator.ValidateAndBuild(
            subsystem.Id, draft, symbolMap, matchedFiles, syncedCommitSha, syncedBranch, fileTextProvider);

        return OwnAnchorsOnly(validated, usage);
    }

    /// <summary>
    /// Updates an existing Level 1 graph by sending only its compact JSON + Extended outlines of changed files. Returns
    /// the validated answer, not merged: the caller merges it in place via <see cref="ArchPatchReconciler.ApplyToRecord"/>
    /// when it commits (<see cref="ArchLevel1ExtractionResult"/>).
    /// </summary>
    public async Task<ArchLevel1ExtractionResult> PatchAsync(
        ArchSubsystemNode subsystem,
        IReadOnlyList<string> changedRelativeFiles,
        WorkspaceSymbolMapPayload symbolMap,
        ArchSubsystemMembership membership,
        ModelProviderConfig profile,
        string? reasoningEffort,
        string? syncedCommitSha = null,
        string? syncedBranch = null,
        Func<string, string?>? fileTextProvider = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(subsystem);
        ArgumentNullException.ThrowIfNull(membership);
        ArgumentNullException.ThrowIfNull(changedRelativeFiles);
        ArgumentNullException.ThrowIfNull(symbolMap);
        ArgumentNullException.ThrowIfNull(profile);

        var normalizedRoots = WorkspaceSymbolFormatter.NormalizeRoots(symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots);
        var matcher = ArchSubsystemMembership.FileFilterFor(subsystem, membership);
        var allSubsystemFiles = symbolMap.Outlines
            .Select(o => ArchSymbolUtilities.NormalizeRelativePath(o.FilePath, normalizedRoots))
            .Where(p => p.Length > 0 && matcher(p))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        string userPrompt = BuildPatchUserPrompt(subsystem, changedRelativeFiles, symbolMap);
        var (draft, usage) = await RequestDraftAsync(profile, reasoningEffort, userPrompt, ct).ConfigureAwait(false);

        var validated = ArchAnchorValidator.ValidateAndBuild(
            subsystem.Id, draft, symbolMap, allSubsystemFiles, syncedCommitSha, syncedBranch, fileTextProvider);

        return OwnAnchorsOnly(validated, usage);
    }

    /// <summary>
    /// A project's flow shows its own code: an anchor in a file outside the mapped ones (<see cref="ArchLevel1Graph.MappedFiles"/>)
    /// is dropped, and counts as rejected. Its step stays, with the anchors left: it is behavior of this project that calls
    /// into the other one.
    /// </summary>
    private static ArchLevel1ExtractionResult OwnAnchorsOnly(ArchAnchorValidationResult validated, TokenUsageInfo? usage)
    {
        var own = new HashSet<string>(validated.Graph.MappedFiles ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var rejected = validated.RejectedAnchors.ToList();
        var steps = validated.Graph.Steps.Select(step =>
        {
            var outside = step.SafeAnchors.Where(a => !own.Contains(a.RelativeFilePath)).ToList();
            if (outside.Count == 0) return step;
            rejected.AddRange(outside.Select(a => new ArchRejectedAnchor(step.Id, a.RelativeFilePath, a.SymbolPath, $"'{a.RelativeFilePath}' belongs to another project.")));
            return step with { Anchors = step.SafeAnchors.Except(outside).ToList() };
        }).ToList();
        return new ArchLevel1ExtractionResult(validated.Graph with { Steps = steps }, rejected, usage);
    }

    /// <summary>
    /// Estimates input tokens (0 LLM cost) for <see cref="ExtendAsync"/> with the same arguments, built by the same code.
    /// </summary>
    public int EstimateExtendTokens(
        ArchSubsystemNode subsystem,
        IReadOnlyList<string> uncoveredRelativeFiles,
        WorkspaceSymbolMapPayload symbolMap,
        ModelProviderConfig? profile = null,
        string? reasoningEffort = null)
    {
        ArgumentNullException.ThrowIfNull(subsystem);
        ArgumentNullException.ThrowIfNull(uncoveredRelativeFiles);
        ArgumentNullException.ThrowIfNull(symbolMap);

        string userPrompt = BuildRestUserPrompt(subsystem, uncoveredRelativeFiles, symbolMap).Prompt;
        return EstimateSentTokens(BuildMessages(userPrompt), CreateOutputSpec(_prompts), profile, reasoningEffort);
    }

    /// <summary>
    /// Map the rest: maps only <paramref name="uncoveredRelativeFiles"/> (files of a mapped subsystem no step anchors)
    /// into new flows. The model sees the existing steps by id and title (not their code) so it does not repeat them and
    /// can link to them; anchors are allowed only in the uncovered files. Returns only the validated new part
    /// (<see cref="ArchLevel1ExtendResult.Added"/>), never a merged graph: the caller adds it to the graph as it is when
    /// it commits (<see cref="ArchPatchReconciler.AppendToRecord"/>), so edits made while the model ran are kept. An
    /// empty step list is a valid answer (the prompt allows no step for trivial files): it is not sent back, and
    /// <see cref="ArchLevel1ExtendResult.Added"/> then has no step.
    /// </summary>
    public async Task<ArchLevel1ExtendResult> ExtendAsync(
        ArchSubsystemNode subsystem,
        IReadOnlyList<string> uncoveredRelativeFiles,
        WorkspaceSymbolMapPayload symbolMap,
        ModelProviderConfig profile,
        string? reasoningEffort,
        string? syncedCommitSha = null,
        string? syncedBranch = null,
        Func<string, string?>? fileTextProvider = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(subsystem);
        ArgumentNullException.ThrowIfNull(uncoveredRelativeFiles);
        ArgumentNullException.ThrowIfNull(symbolMap);
        ArgumentNullException.ThrowIfNull(profile);
        var existing = subsystem.Level1Graph ?? throw new InvalidOperationException("Map the rest needs a mapped flow.");

        var (userPrompt, pathOnly) = BuildRestUserPrompt(subsystem, uncoveredRelativeFiles, symbolMap);
        var (draft, usage) = await RequestDraftAsync(profile, reasoningEffort, userPrompt, ct, allowNoStep: true).ConfigureAwait(false);

        var validated = ArchAnchorValidator.ValidateAndBuild(
            subsystem.Id, draft, symbolMap, uncoveredRelativeFiles, syncedCommitSha, syncedBranch, fileTextProvider,
            knownStepIds: existing.Steps.Select(s => s.Id).ToList());

        // Anchors outside the files sent are not the rest: they would re-map code a step already covers.
        var allowed = new HashSet<string>(validated.Graph.MappedFiles ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var inRest = validated.Graph with
        {
            Steps = validated.Graph.Steps
                .Select(s => s with { Anchors = s.SafeAnchors.Where(a => allowed.Contains(a.RelativeFilePath)).ToList() })
                .Where(s => s.SafeAnchors.Count > 0)
                .ToList()
        };

        return new ArchLevel1ExtendResult(inRest, validated.RejectedAnchors, usage, pathOnly);
    }

    /// <summary>
    /// Sends the request and parses the answer. An answer that does not parse or has no step is sent back once with
    /// the reason (<see cref="RetryNote"/>); a second rejection throws. With <paramref name="allowNoStep"/> (Map the rest)
    /// an explicit empty step list is accepted. Usage adds up every billed attempt.
    /// </summary>
    private Task<(ArchLevel1Draft Draft, TokenUsageInfo? Usage)> RequestDraftAsync(
        ModelProviderConfig profile,
        string? reasoningEffort,
        string userPrompt,
        CancellationToken ct,
        bool allowNoStep = false) =>
        ArchStructuredLlmRunner.ExecuteAsync(
            _transport,
            profile,
            reasoningEffort,
            userPrompt,
            BuildMessages,
            err => RetryNote(_prompts, err),
            CreateOutputSpec(_prompts),
            raw => ParseDraft(raw, allowNoStep),
            MaxAttempts,
            "Architecture extraction",
            ct);

    /// <summary>The production transport.</summary>
    internal static ArchExtractionTransport CreateDefaultTransport(LlmServiceFactory factory) =>
        ArchStructuredLlmRunner.CreateDefaultTransport(factory);
}
