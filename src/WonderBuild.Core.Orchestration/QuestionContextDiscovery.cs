using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Pipelines;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Pipelines.Stages;
using WonderBuild.Core.Orchestration.PromptCache.Sources;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Core.Orchestration;

/// <summary>
/// A question to find the context for. <paramref name="BaseSegment"/> is the editor context (and conversation journal)
/// the found files are composed with. <paramref name="Settings"/> gives the profiles the discovery profile is resolved
/// from and the outline's inventory scope. <paramref name="DispatchPhaseName"/> names the discovery call in telemetry:
/// null for Phase 0's, <see cref="WonderBuild.Core.Telemetry.LlmDispatchPhases.QuickAsk"/> for a call outside a run.
/// <paramref name="PrecomputedOutline"/> is the lean outline when the caller already has it (the large-outline check's).
/// <paramref name="ScopePromptId"/> is the discovery call's role (an Ask's by default, <see cref="PromptIds.PlanDiscoveryScope"/>
/// for a plan). <paramref name="KeepLeanOutline"/> composes the files with the lean outline of the whole workspace instead
/// of the targeted outline. <paramref name="MaxFiles"/> cuts a longer answer to its first files (model order); null: no cap.
/// <paramref name="DesignOnly"/> (a plan) gives the found files as extended outlines instead of their text; a text file
/// that has none by its kind (a design note) is read, up to <see cref="QuestionContextDiscovery.DesignTextMaxChars"/>, and
/// code or markup whose outline is empty is known by name only; and no usage excerpts, whatever the model asks. The plan
/// designs, its tasks read the code and look the usages up: whole files pulled layout details into its tasks.
/// </summary>
public sealed record QuestionContextRequest(
    string Question,
    LedgerSnapshot Ledger,
    RunSegment BaseSegment,
    ModelProviderConfig Profile,
    string? ReasoningEffort,
    RunSettings Settings,
    IReadOnlyList<string>? ScopePatterns = null,
    IReadOnlyList<PromptAttachment>? Attachments = null,
    string? DispatchPhaseName = null,
    string? PrecomputedOutline = null,
    WorkspaceSymbolMapPayload? PrecomputedSymbolMap = null,
    string ScopePromptId = PromptIds.AskDiscoveryScope,
    bool KeepLeanOutline = false,
    int? MaxFiles = null,
    bool DesignOnly = false);

/// <summary>
/// The context found for a question: <see cref="RunSegment"/> (the base segment with the targeted outline, editor
/// context, files and usage excerpts as its R0) and the <see cref="Files"/> read; else <see cref="FailureReason"/>.
/// <see cref="Usage"/> and <see cref="Composition"/> are the discovery call's (null when it was not made);
/// <see cref="LogMessages"/> are the lines to log, in order, on success and on failure.
/// </summary>
public sealed record QuestionContext(
    RunSegment? RunSegment,
    IReadOnlyList<string> Files,
    TokenUsageInfo? Usage,
    PromptCompositionRecord? Composition,
    IReadOnlyList<string> LogMessages,
    string? FailureReason = null)
{
    public bool Succeeded => FailureReason == null && RunSegment != null;

    internal static QuestionContext Failed(string reason, TokenUsageInfo? usage = null, PromptCompositionRecord? composition = null, IReadOnlyList<string>? logs = null) =>
        new(null, Array.Empty<string>(), usage, composition, logs ?? Array.Empty<string>(), reason);
}

/// <summary>
/// Phase 0 for a question (docs/ask-context-modes.md, own hydration) or a plan's goal: collects the symbol map, asks the
/// discovery model which files answer the question (<see cref="QuestionContextRequest.ScopePromptId"/>), reads them with
/// usage excerpts and composes them with the targeted (or lean) outline, as <see cref="DiscoveryStage"/> does for a task.
/// INVARIANT: stores nothing. The ledger's active run context and committed prefix hashes are left alone (the
/// discovery call is composed with no cached tokens, so its ledger's hash tracker is only read and may be null).
/// </summary>
public sealed class QuestionContextDiscovery
{
    /// <summary>The most a plan reads of a file it gets as text (about 1,000 tokens): a design note's start, not a data file.</summary>
    public const int DesignTextMaxChars = 4_000;

    public const string NoEditorReason = "The editor is not connected.";

    private readonly IEditorPeripheral? _peripheral;
    private readonly WorkspaceSymbolContextSource _astSource;
    private readonly WorkspaceDiscoveryPhase _discovery;
    private readonly DiscoveryContextComposer _composer;

    public QuestionContextDiscovery(LlmServiceFactory llmFactory, IPromptCatalog prompts, IEditorPeripheral? peripheral, WorkspaceSymbolContextSource astSource)
    {
        ArgumentNullException.ThrowIfNull(llmFactory);
        ArgumentNullException.ThrowIfNull(prompts);
        _peripheral = peripheral;
        _astSource = astSource ?? throw new ArgumentNullException(nameof(astSource));
        _discovery = new WorkspaceDiscoveryPhase(llmFactory, prompts);
        _composer = new DiscoveryContextComposer(astSource, new WorkspaceHydrationPhase(peripheral), new ReferenceExcerptPhase(peripheral));
    }

    /// <summary>
    /// The context for <see cref="QuestionContextRequest.Question"/>. Fails (never throws) when the editor is not
    /// connected, the symbol map cannot be collected, or the discovery call fails; cancellation throws.
    /// </summary>
    public async Task<QuestionContext> DiscoverAsync(QuestionContextRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Ledger);
        ArgumentNullException.ThrowIfNull(request.BaseSegment);
        ArgumentNullException.ThrowIfNull(request.Profile);
        ArgumentNullException.ThrowIfNull(request.Settings);
        if (_peripheral is not { IsConnected: true }) return QuestionContext.Failed(NoEditorReason);

        WorkspaceSymbolMapPayload symbolMap;
        DiscoveryResult discovery;
        string leanOutline;
        try
        {
            symbolMap = await WorkspaceSymbolMapCollector.CollectAsync(_peripheral, _astSource, ct, request.PrecomputedSymbolMap, request.ScopePatterns);
            if (WorkspaceSymbolMapCollector.IsEmptyWorkspace(symbolMap))
            {
                return new QuestionContext(
                    request.BaseSegment, Array.Empty<string>(), null, null, new[] { WorkspaceSymbolMapCollector.EmptyWorkspaceLog });
            }

            leanOutline = await _composer.LeanOutlineAsync(request.PrecomputedOutline, request.ScopePatterns, ct);
            discovery = await _discovery.RequestFilesAsync(
                request.Ledger,
                request.Question,
                request.Attachments,
                leanOutline,
                request.Profile,
                request.ReasoningEffort,
                request.BaseSegment.H0_ConversationJournal,
                request.Settings.AgentProfiles,
                ct,
                request.ScopePromptId,
                request.DispatchPhaseName,
                workspaceRoot: symbolMap.WorkspaceRoot);
        }
        catch (InvalidOperationException ex) when (!ct.IsCancellationRequested)
        {
            return QuestionContext.Failed(ex.Message);
        }

        var logs = new List<string>(2);
        if (discovery.LogMessage != null) logs.Add(discovery.LogMessage);
        if (!discovery.Succeeded)
        {
            return QuestionContext.Failed(discovery.FailureReason ?? "Workspace discovery failed.", discovery.Usage, discovery.Composition, logs);
        }

        var requested = discovery.FilesToLoad;
        var usageSymbols = request.DesignOnly ? Array.Empty<string>() : discovery.UsageSymbols;
        var documents = KnowledgeDocuments.In(request.Ledger.L1_WorkspaceKnowledge, RunContextExpander.WorkspaceRoots(symbolMap));
        requested = requested.Where(f => string.IsNullOrWhiteSpace(f) || !documents.IsAlwaysSent(f)).ToList();
        if (request.MaxFiles is { } maxFiles)
        {
            // The project's documents take none of the places: they are rules to follow, not files to fit the plan to.
            var named = requested.Where(f => !string.IsNullOrWhiteSpace(f) && documents.IsDocument(f)).ToList();
            var capped = CapFiles(requested.Except(named).ToList(), usageSymbols, maxFiles, symbolMap);
            requested = capped.Files.Concat(named).ToList();
            usageSymbols = capped.UsageSymbols;
            if (capped.DroppedFiles.Count > 0)
            {
                logs.Add($"[{DateTime.Now:HH:mm:ss.fff}] [DISCOVERY CAP] {discovery.FilesToLoad.Count} file(s) requested, the first {maxFiles} read; " +
                    $"dropped: {string.Join(", ", capped.DroppedFiles)}" +
                    (capped.DroppedUsageSymbols.Count > 0 ? $"; usages dropped with them: {string.Join(", ", capped.DroppedUsageSymbols)}" : string.Empty));
            }
        }

        var loadPaths = DiscoveryContextComposer.ResolveLoadPaths(requested, symbolMap);
        if (DiscoveryContextComposer.NotInWorkspaceLog(requested, symbolMap) is { } absent) logs.Add(absent);
        string? outline = request.KeepLeanOutline ? leanOutline : null;
        var readPaths = loadPaths;
        if (request.DesignOnly)
        {
            var (design, outlined) = DesignOutline(loadPaths, symbolMap);
            if (outlined.Count > 0) outline = $"{leanOutline}\n\n{design}";
            var others = loadPaths.Except(outlined, StringComparer.OrdinalIgnoreCase).ToList();
            // INVARIANT: no whole code or markup file reaches a plan, even when its outline is empty (a language the editor
            // gives no symbols for): the lean outline names it already.
            var nameOnly = others.Where(WorkspaceFileKinds.IsOutlinedByExtension).ToList();
            readPaths = others.Except(nameOnly, StringComparer.OrdinalIgnoreCase).ToList();
            loadPaths = loadPaths.Except(nameOnly, StringComparer.OrdinalIgnoreCase).ToList();
            var how = new[] { ("as outlines", outlined), ("as text", readPaths), ("by name only (code without an outline)", nameOnly) };
            if (how.Any(h => h.Item2.Count > 0))
            {
                logs.Add($"[{DateTime.Now:HH:mm:ss.fff}] [KEY FILES] {string.Join("; ", how.Where(h => h.Item2.Count > 0).Select(h => $"{h.Item1}: {string.Join(", ", h.Item2)}"))}");
            }
        }

        var loaded = await _composer.LoadAsync(
            symbolMap, readPaths, usageSymbols, request.BaseSegment, request.ScopePatterns, request.Settings.LimitFileInventoryToScope, ct,
            outline: outline, maxCharsPerFile: request.DesignOnly ? DesignTextMaxChars : null, documents: documents);
        if (documents.LoadedLog(loaded.LoadedFiles) is { } documentsLog) logs.Add(documentsLog);
        if (loaded.ExcerptsLog != null) logs.Add(loaded.ExcerptsLog);
        if (loaded.UnreadFiles is { Count: > 0 } unread)
        {
            logs.Add(RunContextExpander.UnreadLog(unread));
            loadPaths = loadPaths.Except(unread, StringComparer.OrdinalIgnoreCase).ToList();
        }

        return new QuestionContext(
            request.BaseSegment with { R0_BaseContext = loaded.Context },
            loadPaths,
            discovery.Usage,
            discovery.Composition,
            logs);
    }

    /// <summary>The extended outlines of those of <paramref name="paths"/> that have one, and their paths.</summary>
    private static (string Text, List<string> Paths) DesignOutline(IReadOnlyList<string> paths, WorkspaceSymbolMapPayload symbolMap)
    {
        var wanted = new HashSet<string>(paths.Select(Normalize), StringComparer.OrdinalIgnoreCase);
        var outlines = symbolMap.Outlines.Where(o => o.Symbols.Count > 0 && wanted.Contains(Normalize(o.FilePath))).ToList();
        var outlined = new HashSet<string>(outlines.Select(o => Normalize(o.FilePath)), StringComparer.OrdinalIgnoreCase);
        return (
            WorkspaceSymbolFormatter.FormatOutlines(
                outlines, RunContextSections.DesignFilesOutlineHeader, symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots, AstDetailLevel.Extended),
            paths.Where(p => outlined.Contains(Normalize(p))).ToList());
    }

    /// <summary>What <see cref="CapFiles"/> kept and dropped.</summary>
    public sealed record FileCap(
        IReadOnlyList<string> Files, IReadOnlyList<string> UsageSymbols, IReadOnlyList<string> DroppedFiles, IReadOnlyList<string> DroppedUsageSymbols);

    /// <summary>
    /// Cuts a discovery answer to its first <paramref name="maxFiles"/> files, in the model's order. A usage symbol
    /// (Type.Member) is kept only when its type is declared in a kept file, or in none of the dropped ones (a type the
    /// symbol map does not place is kept: its usages are looked up by name).
    /// </summary>
    public static FileCap CapFiles(IReadOnlyList<string> files, IReadOnlyList<string> usageSymbols, int maxFiles, WorkspaceSymbolMapPayload symbolMap)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(usageSymbols);
        ArgumentNullException.ThrowIfNull(symbolMap);
        ArgumentOutOfRangeException.ThrowIfNegative(maxFiles);
        // Blank and repeated entries never take one of the places: the cap counts files, not lines of the answer. A path
        // written once with '\' and once with '/' is one file; the first spelling is kept.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cleaned = files.Select(f => f?.Trim() ?? string.Empty).Where(f => f.Length > 0 && seen.Add(Normalize(f))).ToList();
        if (!cleaned.SequenceEqual(files, StringComparer.Ordinal)) files = cleaned;
        // A blank or null usage symbol (a JSON null in the answer) names nothing: it is left out.
        if (usageSymbols.Any(string.IsNullOrWhiteSpace)) usageSymbols = usageSymbols.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
        if (files.Count <= maxFiles) return new FileCap(files, usageSymbols, Array.Empty<string>(), Array.Empty<string>());

        var kept = files.Take(maxFiles).ToList();
        var dropped = files.Skip(maxFiles).ToList();
        var keptTypes = DeclaredTypes(DiscoveryContextComposer.ResolveLoadPaths(kept, symbolMap), symbolMap);
        var droppedTypes = DeclaredTypes(DiscoveryContextComposer.ResolveLoadPaths(dropped, symbolMap), symbolMap);
        droppedTypes.ExceptWith(keptTypes);

        var keptSymbols = new List<string>();
        var droppedSymbols = new List<string>();
        foreach (string symbol in usageSymbols)
        {
            (droppedTypes.Contains(TypeOf(symbol)) ? droppedSymbols : keptSymbols).Add(symbol);
        }

        return new FileCap(kept, keptSymbols, dropped, droppedSymbols);
    }

    // The type part of 'Type.Member' (its last name when namespaced); a bare name is the type itself.
    private static string TypeOf(string symbol)
    {
        string trimmed = symbol.Trim();
        int lastDot = trimmed.LastIndexOf('.');
        string type = lastDot > 0 ? trimmed[..lastDot] : trimmed;
        int previousDot = type.LastIndexOf('.');
        return StripGenerics(previousDot >= 0 ? type[(previousDot + 1)..] : type);
    }

    private static string StripGenerics(string name)
    {
        int angle = name.IndexOf('<');
        return (angle >= 0 ? name[..angle] : name).Trim();
    }

    // Every symbol name the outlines of these files declare, at any depth (types sit under namespaces).
    private static HashSet<string> DeclaredTypes(IReadOnlyCollection<string> paths, WorkspaceSymbolMapPayload symbolMap)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (paths.Count == 0) return names;
        var wanted = new HashSet<string>(paths.Select(Normalize), StringComparer.OrdinalIgnoreCase);
        foreach (var outline in symbolMap.Outlines.Where(o => wanted.Contains(Normalize(o.FilePath))))
        {
            Collect(outline.Symbols, names);
        }

        return names;

        static void Collect(IReadOnlyList<OutlineSymbol>? symbols, HashSet<string> into)
        {
            if (symbols == null) return;
            foreach (var symbol in symbols)
            {
                into.Add(StripGenerics(symbol.Name));
                Collect(symbol.Children, into);
            }
        }
    }

    private static string Normalize(string path) => path.Replace('\\', '/');
}
