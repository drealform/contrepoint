using System;
using System.Collections.Generic;
using System.Diagnostics;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Runs;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Models;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Pipelines.Phases.Synthesis;

namespace WonderBuild.Core.Orchestration.Pipelines.Stages;

/// <summary>
/// Everything one pipeline run carries from stage to stage: the request, the run context as it grows, and what each
/// stage produced. Stages read and extend it; nothing else holds run state.
/// </summary>
internal sealed class PipelineRun
{
    public PipelineRun(
        LedgerSnapshot ledger,
        RunSegment initialRunSegment,
        string userPrompt,
        IReadOnlyList<PromptAttachment>? attachments,
        AttachmentPhases attachmentPhases,
        string? reasoningEffort,
        IReadOnlyList<string>? scopePatterns,
        bool isQuickMode,
        string? precomputedPhase0Ast,
        RunSettings settings)
    {
        Ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));
        InitialRunSegment = initialRunSegment ?? throw new ArgumentNullException(nameof(initialRunSegment));
        RunSegment = initialRunSegment;
        UserPrompt = userPrompt;
        _attachments = attachments;
        _attachmentPhases = attachmentPhases;
        ReasoningEffort = reasoningEffort;
        ScopePatterns = scopePatterns;
        IsQuickMode = isQuickMode;
        PrecomputedPhase0Ast = precomputedPhase0Ast;
        Settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    private readonly IReadOnlyList<PromptAttachment>? _attachments;
    private readonly AttachmentPhases _attachmentPhases;

    // --- The request ---
    public LedgerSnapshot Ledger { get; }
    public RunSegment InitialRunSegment { get; }
    public string UserPrompt { get; }

    /// <summary>Asked when usages the task needs could not be looked up; null goes on without them.</summary>
    public UsageGapPolicy? ResolveUsageGap { get; init; }

    /// <summary>Asked before a very large context is sent (<see cref="LargeContextCheck"/>); null goes on.</summary>
    public LargeContextPolicy? ConfirmLargeContext { get; init; }

    /// <summary>Asked when the design has many changes (<see cref="TaskSizeCheck"/>); null goes on.</summary>
    public TaskSizePolicy? ConfirmTaskSize { get; init; }

    /// <summary>Why usages the task asked for are missing when it went on without them ("the editor has not loaded 3 of 24 C# projects"); null: none missing.</summary>
    public string? MissingUsages { get; set; }

    /// <summary>Set by a stage that ended the run (the user cancelled at its question): later stages do not run.</summary>
    public bool Stopped { get; set; }

    /// <summary>The symbols whose usage lookup succeeded (Phase 0, then the planned-caller check), so none is asked twice.</summary>
    public List<string> LookedUpUsageSymbols { get; } = new();

    /// <summary>Every usage those lookups returned, before any prompt filter or cap: the planned-caller check evaluates them all.</summary>
    public List<ReferenceExcerpt> UsageExcerpts { get; } = new();

    /// <summary>The usages those lookups found but gave no excerpt for, by file.</summary>
    public List<MoreUsages> MoreUsages { get; } = new();

    public void RecordUsageLookup(WonderBuild.Core.Orchestration.Pipelines.Phases.ReferenceExcerptPhase.UsageLookup lookup)
    {
        LookedUpUsageSymbols.AddRange(lookup.Symbols);
        UsageExcerpts.AddRange(lookup.Excerpts);
        MoreUsages.AddRange(lookup.More ?? Array.Empty<MoreUsages>());
    }
    public string? ReasoningEffort { get; }
    public IReadOnlyList<string>? ScopePatterns { get; }
    public bool IsQuickMode { get; }
    public string? PrecomputedPhase0Ast { get; }
    /// <summary>The symbol map the large-outline check fetched; Phase 0 validates and keeps it instead of fetching again.</summary>
    public WorkspaceSymbolMapPayload? PrecomputedSymbolMap { get; init; }

    /// <summary>Symbols of changes this run builds on that are not on disk yet; soft validation counts them as known.</summary>
    public IReadOnlyList<string>? PredecessorSymbols { get; init; }

    /// <summary>What the user pinned in the Architecture DAG (hard-gated off when <see cref="RunSettings.EnableArchitectureDag"/> is false).</summary>
    public ArchScopeSelection? ArchSelection { get; init; }

    /// <summary><see cref="ArchSelection"/> resolved against <see cref="SymbolMap"/> by Discovery; later stages read this.</summary>
    public ArchRunScope? ArchScope { get; set; }

    /// <summary>Settings fixed when the run started; stages read these, never the live settings.</summary>
    public RunSettings Settings { get; }

    /// <summary>The editor context the run started with; every recomposed run context is built on it.</summary>
    public string RawBaseContext => InitialRunSegment.R0_BaseContext;

    // --- The run context as it grows ---
    /// <summary>The full run context (what is stored for later phases and follow-ups).</summary>
    public RunSegment RunSegment { get; set; }

    /// <summary>The source of every loaded file (plus reference excerpts), in load order.</summary>
    public string HydratedContent { get; set; } = string.Empty;

    /// <summary>Paths whose full source is in the run context.</summary>
    public List<string> HydratedFiles { get; } = new();

    /// <summary>Those of <see cref="HydratedFiles"/> the model saw only the start of (<see cref="KnowledgeDocuments.MaxChars"/>).</summary>
    public HashSet<string> CutDocuments { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Files asked for that the editor could not read, not logged yet (<see cref="RunContextExpander.HydrationReport"/>).</summary>
    public List<string> UnreadFiles { get; } = new();

    /// <summary>Loaded files already logged as read outside the folder scope (each is logged once).</summary>
    public HashSet<string> LoggedOutOfScopeReads { get; } = new(StringComparer.OrdinalIgnoreCase);

    public WorkspaceSymbolMapPayload? SymbolMap { get; set; }

    /// <summary>Every file text the run read through the editor (first read wins): the source of its change baselines.</summary>
    public FileTextRecorder FileTexts { get; } = new();

    // --- What the stages produced ---
    public Phase1Result? Phase1 { get; set; }

    /// <summary>
    /// The proxy chat of the Phase 1 pass that produced <see cref="Phase1"/>, which Phase 2 continues; null unless the
    /// profile keeps proxy chats with <see cref="ModelProviderConfig.CacheRunContext"/> on.
    /// </summary>
    public RunChat? DesignChat { get; set; }
    public SynthesisOutcome? Synthesis { get; set; }

    // --- Timings ---
    public Stopwatch Total { get; } = Stopwatch.StartNew();
    public TimeSpan Phase0Duration { get; set; }

    /// <summary>The attachments a phase receives under the run's attachment policy.</summary>
    public IReadOnlyList<PromptAttachment>? AttachmentsFor(AttachmentPhases phase) =>
        _attachmentPhases.HasFlag(phase) ? _attachments : null;
}
