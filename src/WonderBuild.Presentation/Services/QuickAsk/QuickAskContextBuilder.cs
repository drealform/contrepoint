using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// Quick Ask's context blocks (docs/quick-ask.md): the journal, the workspace outline, the staged change set's hydrated
/// files, one change, and the change set as a whole. Each says whether it can be sent now and why not; each block
/// carries its size. Reads the staging area, never changes it.
/// </summary>
public sealed class QuickAskContextBuilder
{
    private const string NoEditor = "The editor is not connected.";
    private const string NoChangeSet = "No change set is staged.";

    private readonly IQuickAskSources _sources;
    private readonly IStagingAreaCoordinator _staging;
    private readonly Func<IReadOnlyList<string>?> _scopePatterns;
    private readonly Func<string, ArchQuickAskContext?>? _archNodeContextProvider;

    public QuickAskContextBuilder(
        IQuickAskSources sources,
        IStagingAreaCoordinator staging,
        Func<IReadOnlyList<string>?> scopePatterns,
        Func<string, ArchQuickAskContext?>? archNodeContextProvider = null)
    {
        _sources = sources ?? throw new ArgumentNullException(nameof(sources));
        _staging = staging ?? throw new ArgumentNullException(nameof(staging));
        _scopePatterns = scopePatterns ?? throw new ArgumentNullException(nameof(scopePatterns));
        _archNodeContextProvider = archNodeContextProvider;
    }

    /// <summary>What a source holds, for the window's hint.</summary>
    public static string DescriptionOf(QuickAskSource source) => source switch
    {
        QuickAskSource.Journal => "The last tasks of this session and what they changed (the conversation journal).",
        QuickAskSource.Outline => "The workspace's symbols (types, members) within the prompt bar's scope, as discovery (Phase 0) sees them.",
        QuickAskSource.HydratedFiles => "The full text of the files the staged task read (discovery's picks), as they are on disk now.",
        QuickAskSource.Change => "One change: the task's prompt, what the change is for, its state, anchor and dependencies, its generated code and its file as it is now.",
        QuickAskSource.ChangeSet => "The staged task as a whole: its prompt, notes and challenges, the files it read, and every change with what it is for (no code).",
        QuickAskSource.FoundFiles => "One extra model call finds the files this question needs, then they are read and sent with it.",
        QuickAskSource.ContinueChat => "Sends only the question into the task's proxy chat; the chat already holds its context.",
        QuickAskSource.ArchNode => "The architecture node's behavioral contract, pinned invariants and neighbors, its anchored source files, and an outline of its own code (its other files, its folders, or its neighboring steps' files). A small map (its project's flow, its edges and calls) is included.",
        QuickAskSource.ArchMap => "The node's map: every step and edge of its project's flow, its own flow in and out, what its code calls and is called by, its project's links, and how the map is made.",
        _ => string.Empty
    };

    public static string TitleOf(QuickAskSource source) => source switch
    {
        QuickAskSource.Journal => "Journal",
        QuickAskSource.Outline => "Outline",
        QuickAskSource.HydratedFiles => "Hydrated files",
        QuickAskSource.Change => "This change",
        QuickAskSource.ChangeSet => "This change set",
        QuickAskSource.FoundFiles => "Find files for this question",
        QuickAskSource.ContinueChat => "Continue the task's chat",
        QuickAskSource.ArchNode => "This architecture node",
        QuickAskSource.ArchMap => "Flow map",
        _ => source.ToString()
    };

    /// <summary>
    /// The largest map sent inside "This architecture node"; a larger one becomes the "Flow map" source of its own
    /// (ticked by default), so its size shows and it can be left out.
    /// </summary>
    public const int MapInlineMaxTokens = 500;

    /// <summary>The heading the found files are sent under.</summary>
    public const string FoundFilesHeading = "Files found for this question";

    public const string NoKeptChat = "The staged task kept no proxy chat.";
    public const string NoProfile = "No model profile is set up.";

    /// <summary>
    /// Every source, in the order the window shows them, with whether it can be sent for <paramref name="subject"/>.
    /// <see cref="QuickAskSource.FoundFiles"/> is listed only for a window opened on nothing; it is built on Send
    /// (<see cref="FindFilesAsync"/>), not by <see cref="BuildAsync"/>. <see cref="QuickAskSource.ContinueChat"/> is
    /// always listed, available when there is a chat to continue (<paramref name="chat"/>: the window knows which) and
    /// <paramref name="profile"/> (Quick Ask's) can continue it.
    /// </summary>
    public IReadOnlyList<QuickAskSourceState> Describe(QuickAskSubject subject, ModelProviderConfig? profile = null, KeptChatHandle? chat = null)
    {
        ArgumentNullException.ThrowIfNull(subject);
        var plan = _staging.CurrentChangeSet;
        bool editor = _sources.IsEditorConnected;
        bool hasFiles = plan?.HydratedFiles is { Count: > 0 };

        var states = new List<QuickAskSourceState>
        {
            State(QuickAskSource.Journal, null),
            State(QuickAskSource.Outline, editor ? null : NoEditor),
            State(QuickAskSource.HydratedFiles, plan == null ? NoChangeSet : !hasFiles ? "The staged change set read no files." : editor ? null : NoEditor),
            State(QuickAskSource.Change, FindChange(subject) != null ? null : "No change chosen: open Quick Ask from a change (Ask about this)."),
            State(QuickAskSource.ChangeSet, plan == null ? NoChangeSet : null)
        };
        if (subject.ArchNodeId is { } archNodeId)
        {
            // About one node: its own block (with its own outline) and the journal; the scope-wide outline and the
            // staged task stay available but unticked.
            for (int i = 0; i < states.Count; i++)
            {
                if (states[i].Source != QuickAskSource.Journal) states[i] = states[i] with { IsTickedByDefault = false };
            }
            var archCtx = _archNodeContextProvider?.Invoke(archNodeId);
            states.Insert(0, State(QuickAskSource.ArchNode, archCtx != null ? null : "Architecture node context is no longer available."));
            if (archCtx != null && !MapGoesInline(archCtx)) states.Insert(1, State(QuickAskSource.ArchMap, null));
        }
        // Opened on nothing, or on a node: one discovery call can find the files the question needs (unticked).
        if (subject == QuickAskSubject.Nothing || subject.ArchNodeId != null)
        {
            states.Add(State(QuickAskSource.FoundFiles, editor ? null : NoEditor) with { IsTickedByDefault = false });
        }
        states.Add(State(QuickAskSource.ContinueChat, ContinueChatUnavailableReason(chat, profile)));
        return states;

        static QuickAskSourceState State(QuickAskSource source, string? whyNot) =>
            new(source, TitleOf(source), whyNot == null, whyNot, DescriptionOf(source));
    }

    /// <summary>The run whose task is shown now; null when there is none.</summary>
    public Guid? ShownRunId => _staging.SelectedRunId;

    /// <summary>
    /// The staged change set's kept chat for <paramref name="subject"/> (AC-3): on a change, that change's Phase 2 chat,
    /// else the planning chat; on the change set or nothing, the planning chat. Null when it kept none.
    /// </summary>
    public KeptChatHandle? ChatFor(QuickAskSubject subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        if (_staging.CurrentChangeSet is not { KeptChats: { Count: > 0 } chats } plan) return null;
        if (subject.Change is { } change && FindTarget(plan, change) != null)
        {
            var scoped = chats.LastOrDefault(c => SameId(c.ChangeScopeId, change.ScopeId) && SameId(c.ChangeKey, change.MutationId));
            if (scoped != null) return scoped;

            if (TargetsOf(plan).Count(t => SameId(t.Id?.Trim(), change.MutationId)) == 1
                && chats.LastOrDefault(c => c.ChangeScopeId == null && SameId(c.ChangeKey?.Trim(), change.MutationId)) is { } legacy)
            {
                return legacy;
            }
        }

        return chats.LastOrDefault(c => c.ChangeKey == null);
    }

    /// <summary>Why <paramref name="chat"/> cannot be continued on <paramref name="profile"/>; null when it can (AC-7).</summary>
    public static string? ContinueChatUnavailableReason(KeptChatHandle? chat, ModelProviderConfig? profile) =>
        chat == null ? NoKeptChat
        : profile == null ? NoProfile
        : WonderBuild.Core.Orchestration.ChatContinuation.UnavailableReason(chat, profile);

    /// <summary>What <paramref name="subject"/> is, for the window's title and the line under it.</summary>
    public QuickAskSubjectText DescribeSubject(QuickAskSubject subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        if (subject.Change is { } id)
        {
            if (FindChange(subject) is not { } change) return new($"Quick Ask about change {id.MutationId}", null);
            var target = FindTarget(_staging.CurrentChangeSet!, change.ScopedId);
            return new(
                $"Quick Ask about change {change.Id}: {NameOf(change, Path.GetFileName(change.FilePath))}",
                target?.Description);
        }

        if (subject.IsChangeSet && _staging.CurrentChangeSet is { } plan)
        {
            int changes = _staging.OrderedMutationQueue.Count;
            return new($"Quick Ask about this change set ({changes} change{(changes == 1 ? "" : "s")})", FirstLine(plan.ArchitecturalNotes));
        }

        if (subject.ArchNodeId is { } archNodeId)
        {
            var archCtx = _archNodeContextProvider?.Invoke(archNodeId);
            return archCtx != null
                ? new($"Quick Ask about ▣ {archCtx.Title}", archCtx.Detail)
                : new($"Quick Ask about architecture node {archNodeId}", null);
        }

        return new("Quick Ask", null);
    }

    /// <summary>The block of <paramref name="source"/> as it would be sent now; null when it cannot be sent.</summary>
    public async Task<QuickAskBlock?> BuildAsync(QuickAskSource source, QuickAskSubject subject, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        if (source is QuickAskSource.FoundFiles or QuickAskSource.ContinueChat
            || !Describe(subject).Single(s => s.Source == source).IsAvailable) return null;

        string text = source switch
        {
            QuickAskSource.Journal => await _sources.GetJournalAsync(ct),
            QuickAskSource.Outline => await _sources.GetOutlineAsync(_scopePatterns(), ct),
            QuickAskSource.HydratedFiles => await _sources.ReadFilesAsync(_staging.CurrentChangeSet!.HydratedFiles!, ct),
            QuickAskSource.Change => await DescribeChangeAsync(FindChange(subject)!, ct),
            QuickAskSource.ChangeSet => await DescribeChangeSetAsync(_staging.CurrentChangeSet!, ct),
            QuickAskSource.ArchNode => await DescribeArchNodeAsync(subject.ArchNodeId!, ct),
            QuickAskSource.ArchMap => _archNodeContextProvider?.Invoke(subject.ArchNodeId!)?.MapText ?? string.Empty,
            _ => string.Empty
        };

        return new QuickAskBlock(source, TitleOf(source), text.Trim(), TokenEstimator.EstimateTokens(text));
    }

    private async Task<string> DescribeArchNodeAsync(string nodeId, CancellationToken ct)
    {
        var ctx = _archNodeContextProvider?.Invoke(nodeId);
        if (ctx == null) return string.Empty;

        var sb = new StringBuilder();
        sb.AppendLine(ctx.SummaryText);
        if (MapGoesInline(ctx) && !string.IsNullOrWhiteSpace(ctx.MapText))
        {
            sb.AppendLine();
            sb.AppendLine(ctx.MapText.Trim());
        }
        if (_sources.IsEditorConnected && ctx.AnchoredFiles is { Count: > 0 })
        {
            string filesText = await _sources.ReadFilesAsync(ctx.AnchoredFiles, ct);
            if (!string.IsNullOrWhiteSpace(filesText))
            {
                sb.AppendLine();
                sb.AppendLine("Anchored files:");
                sb.AppendLine(filesText.Trim());
            }
        }

        // The node's own outline (its other files, its folders or its neighbors'), not the prompt bar's whole scope.
        if (_sources.IsEditorConnected && ctx.OutlinePatterns is { Count: > 0 } patterns)
        {
            string outline = CapOutline((await _sources.GetOutlineAsync(patterns, ct)).Trim());
            if (outline.Length > 0)
            {
                sb.AppendLine();
                sb.AppendLine($"{ctx.OutlineHeading ?? "Outline"}:");
                sb.AppendLine(outline);
            }
        }
        return sb.ToString();
    }

    private static bool MapGoesInline(ArchQuickAskContext ctx) =>
        string.IsNullOrWhiteSpace(ctx.MapText) || TokenEstimator.EstimateTokens(ctx.MapText) <= MapInlineMaxTokens;

    /// <summary>The most tokens a node's outline may add; a larger one is cut at a line and says so.</summary>
    public const int MaxArchNodeOutlineTokens = 8000;

    private static string CapOutline(string outline)
    {
        if (outline.Length == 0 || TokenEstimator.EstimateTokens(outline) <= MaxArchNodeOutlineTokens) return outline;
        var lines = outline.Split('\n');
        var kept = new StringBuilder();
        int total = 0;
        foreach (var line in lines)
        {
            int cost = TokenEstimator.EstimateTokens(line) + 1;
            if (total + cost > MaxArchNodeOutlineTokens) break;
            kept.Append(line).Append('\n');
            total += cost;
        }
        kept.Append($"… (outline cut at about {MaxArchNodeOutlineTokens / 1000}k tokens; tick Outline for the whole scope)");
        return kept.ToString();
    }

    /// <summary>
    /// The files <paramref name="question"/> needs, found by one discovery call within the prompt bar's scope and read;
    /// a failed discovery gives its reason. <paramref name="reasoningLevel"/> is the chosen level, before the profile's
    /// discovery override.
    /// </summary>
    public Task<QuickAskFoundFiles> FindFilesAsync(
        string question, ModelProviderConfig profile, string? reasoningLevel, CancellationToken ct, QuickAskSubject? subject = null)
    {
        if (!_sources.IsEditorConnected) return Task.FromResult(QuickAskFoundFiles.Failed(NoEditor));
        return _sources.FindFilesAsync(DiscoveryQuestion(question, subject), profile, reasoningLevel, _scopePatterns(), ct);
    }

    /// <summary>
    /// The question as discovery reads it. About a node, the node's summary goes first: "why has this step no outgoing
    /// edge?" alone does not say which step, so discovery would search blind.
    /// </summary>
    public string DiscoveryQuestion(string question, QuickAskSubject? subject)
    {
        if (subject?.ArchNodeId is not { } nodeId || _archNodeContextProvider?.Invoke(nodeId) is not { } ctx) return question;
        return $"The question is about this architecture node:\n{ctx.SummaryText.Trim()}\n\nQuestion: {question}";
    }

    /// <summary>The found context as a block under its own heading.</summary>
    public static QuickAskBlock FoundBlock(QuickAskFoundFiles found)
    {
        ArgumentNullException.ThrowIfNull(found);
        return new QuickAskBlock(QuickAskSource.FoundFiles, FoundFilesHeading, found.Context.Trim(), TokenEstimator.EstimateTokens(found.Context));
    }

    /// <summary>The change the window was opened on, else the one armed in the editor.</summary>
    private IMutationVertexProjection? FindChange(QuickAskSubject subject)
    {
        var id = subject.Change ?? _staging.CurrentlyArmedItem?.Id;
        if (id is not { } wanted || _staging.CurrentChangeSet == null) return null;
        return _staging.OrderedMutationQueue.FirstOrDefault(m => m.ScopedId.Equals(wanted));
    }

    /// <summary>What the change is for and what came of it, with the file as it is now (not the instructions its code was made with).</summary>
    private async Task<string> DescribeChangeAsync(IMutationVertexProjection change, CancellationToken ct)
    {
        var plan = _staging.CurrentChangeSet!;
        var target = FindTarget(plan, change.ScopedId);

        var sb = new StringBuilder();
        await AppendTaskPromptAsync(sb, ct);
        sb.AppendLine($"Change {change.Id} ({StateOf(change)}): {NameOf(change)}");
        if (target != null) sb.AppendLine($"What it should do: {target.Description}");
        if (!string.IsNullOrWhiteSpace(change.SearchAnchor))
        {
            sb.AppendLine("Anchor:");
            sb.AppendLine(Fenced(change.SearchAnchor));
        }

        AppendList(sb, "Needs", change.DependsOn);
        AppendList(sb, "Provides", target?.Provides);
        AppendList(sb, "Consumes", target?.Consumes);
        if (!string.IsNullOrWhiteSpace(plan.ArchitecturalNotes)) sb.AppendLine($"The task's notes: {plan.ArchitecturalNotes}");

        sb.AppendLine();
        string what = change.Action.IsManual() ? "Steps for the user to do by hand" : "Generated code";
        sb.AppendLine(string.IsNullOrWhiteSpace(change.ReplacementCode) ? $"{what}: none yet." : $"{what}:");
        if (!string.IsNullOrWhiteSpace(change.ReplacementCode)) sb.AppendLine(Fenced(change.ReplacementCode));

        if (_sources.IsEditorConnected && !string.IsNullOrWhiteSpace(change.FilePath))
        {
            string file = await _sources.ReadFilesAsync(new[] { change.FilePath }, ct);
            if (!string.IsNullOrWhiteSpace(file))
            {
                sb.AppendLine();
                sb.AppendLine("The file as it is now:");
                sb.AppendLine(file.Trim());
            }
        }

        return sb.ToString();
    }

    /// <summary>The change set as a whole: the task's prompt, notes, challenges, the files it read and its changes, without code.</summary>
    private async Task<string> DescribeChangeSetAsync(ChangeSet plan, CancellationToken ct)
    {
        var sb = new StringBuilder();
        await AppendTaskPromptAsync(sb, ct);
        sb.AppendLine($"Difficulty: {plan.ChallengeLevel}");
        if (!string.IsNullOrWhiteSpace(plan.ArchitecturalNotes)) sb.AppendLine($"The task's notes: {plan.ArchitecturalNotes}");
        AppendList(sb, "Files it read", plan.HydratedFiles);
        if (plan.Challenges is { Count: > 0 } challenges)
        {
            sb.AppendLine("Challenges:");
            foreach (var c in challenges) sb.AppendLine($"- [{c.Category}, {c.Severity}] {c.Description}");
        }

        sb.AppendLine("Changes, in the order they apply:");
        foreach (var change in _staging.OrderedMutationQueue)
        {
            var target = FindTarget(plan, change.ScopedId);
            string kindTag = target?.Kind is { } kind ? $" [{kind}]" : string.Empty;
            sb.AppendLine($"- {change.Id} ({StateOf(change)}{kindTag}): {NameOf(change)}");
            if (target != null) sb.AppendLine($"  What it should do: {target.Description}");
            if (change.DependsOn is { Count: > 0 } needs) sb.AppendLine($"  Needs: {string.Join(", ", needs)}");
        }

        return sb.ToString();
    }

    /// <summary>The staged task's prompt, when history has it: what the user asked for.</summary>
    private async Task AppendTaskPromptAsync(StringBuilder sb, CancellationToken ct)
    {
        string? prompt = await _sources.GetStagedTaskPromptAsync(ct);
        if (!string.IsNullOrWhiteSpace(prompt)) sb.AppendLine($"The task (the user's prompt): {prompt.Trim()}");
    }

    private static string? FirstLine(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Trim().Split('\n')[0].Trim();

    private static IEnumerable<MutationTarget> TargetsOf(ChangeSet plan) =>
        (plan.DirectTargets ?? Array.Empty<MutationTarget>())
        .Concat((plan.Alternatives ?? Array.Empty<PlanAlternative>()).SelectMany(a => a.Targets ?? Array.Empty<MutationTarget>()));

    private static MutationTarget? FindTarget(ChangeSet plan, ScopedMutationId change)
    {
        var targets = plan.Alternatives switch
        {
            { Count: 1 } alternatives when change.IsDirect => alternatives[0].Targets,
            { Count: > 1 } alternatives => alternatives.FirstOrDefault(a => SameId(a.Id?.Trim(), change.ScopeId))?.Targets,
            _ when change.IsDirect => plan.DirectTargets,
            _ => null
        };
        return targets?.FirstOrDefault(t => SameId(t.Id?.Trim(), change.MutationId));
    }

    private static bool SameId(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    /// <summary>The action, its target and its file; a Manual change need not concern a file.</summary>
    private static string NameOf(IMutationVertexProjection change) => NameOf(change, change.FilePath);

    private static string NameOf(IMutationVertexProjection change, string? file) =>
        $"{change.Action} {change.TargetSymbol}" + (string.IsNullOrWhiteSpace(file) ? string.Empty : $" in {file}");

    private static string StateOf(IMutationVertexProjection change) =>
        change.IsRejected ? "rejected"
        : change.IsMarkedDone && change.Action.IsManual() ? "done by the user by hand"
        : change.IsMarkedDone ? "marked done by the user, not checked"
        : change.State switch
        {
            MutationState.Applied => "applied",
            MutationState.Skipped => "skipped",
            MutationState.Conflict => "failed to apply",
            MutationState.Error => "code generation failed",
            _ when change.Action.IsManual() => change.IsLoaded ? "the user has not done it yet" : "steps not generated yet",
            _ => change.IsLoaded ? "ready, not applied" : "code not generated yet"
        };

    private static void AppendList(StringBuilder sb, string label, IReadOnlyList<string>? items)
    {
        if (items is { Count: > 0 }) sb.AppendLine($"{label}: {string.Join(", ", items)}");
    }

    private static string Fenced(string code) => $"```\n{code.TrimEnd()}\n```";
}
