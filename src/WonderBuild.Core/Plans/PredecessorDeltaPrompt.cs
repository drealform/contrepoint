using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using WonderBuild.Core.History;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.Plans;

/// <summary>A task this task needs, with its saved change set (null when history could not give it).</summary>
public sealed record PredecessorChangeSet(PlannedTask Task, TaskGraphSnapshot? Snapshot);

/// <summary>
/// The section for a task's prompt (null: nothing to add), the fingerprint of what it carries (null: no change) and the
/// symbols those changes provide (null: none), which the task's soft validation counts as known.
/// </summary>
public sealed record PredecessorDeltaResult(string? Section, PredecessorFingerprint? Received, IReadOnlyList<string>? ProvidedSymbols = null)
{
    public static readonly PredecessorDeltaResult None = new(null, null);
}

/// <summary>
/// The prompt section with the changes of the tasks a plan task needs directly that are not settled yet (decisions 38,
/// 41): every change not discarded, whole (file, action, anchor, code), tagged as already applied or not, so the model
/// writes against the code as it will be. One place for the format, so it can change without touching the runner.
/// </summary>
public static class PredecessorDeltaPrompt
{
    public const string Heading = "CHANGES OF EARLIER PLAN TASKS NOT ON DISK YET";

    public const string NotApplied = "NOT APPLIED YET";
    public const string Applied = "ALREADY APPLIED";
    public const string MarkedDone = "ALREADY APPLIED (marked done by the user; the file may differ from this code)";

    /// <summary>
    /// The section and the fingerprint of the changes in it, from one pass over the same changes, so what is saved as
    /// received is exactly what the prompt carried.
    /// </summary>
    public static PredecessorDeltaResult ComposeWithFingerprint(PlanRecord plan, IReadOnlyList<PredecessorChangeSet> needed)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(needed);

        var sent = needed.OrderBy(n => n.Task.Order)
            .Select(n => (Needed: n, Changes: n.Snapshot == null ? new List<(MutationOverlay Change, MutationTarget? Target)>() : Changes(n.Snapshot).ToList()))
            .ToList();
        return new PredecessorDeltaResult(Compose(plan, sent), Fingerprint(sent), ProvidedSymbols(sent));
    }

    /// <summary>
    /// The symbols the changes sent provide: each target's planned provides and, unless it deletes, its own symbol;
    /// null when none.
    /// </summary>
    private static IReadOnlyList<string>? ProvidedSymbols(IReadOnlyList<(PredecessorChangeSet Needed, List<(MutationOverlay Change, MutationTarget? Target)> Changes)> sent)
    {
        var symbols = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (change, target) in sent.SelectMany(n => n.Changes))
        {
            if (target == null) continue;
            foreach (var symbol in target.Provides ?? Array.Empty<string>())
            {
                if (!string.IsNullOrWhiteSpace(symbol) && seen.Add(symbol.Trim())) symbols.Add(symbol.Trim());
            }

            if (!change.Action.IsDeletion() && !string.IsNullOrWhiteSpace(target.TargetSymbol) && seen.Add(target.TargetSymbol.Trim()))
            {
                symbols.Add(target.TargetSymbol.Trim());
            }

            // A whole new file provides the types its code declares; models often name such a change by its file only.
            if (change.Action is MutationAction.CreateFile or MutationAction.ReplaceFile)
            {
                foreach (var type in DeclaredTypes(change.ReplacementCode, target.FilePath))
                {
                    if (seen.Add(type)) symbols.Add(type);
                }
            }
        }

        return symbols.Count == 0 ? null : symbols;
    }

    private static readonly System.Text.RegularExpressions.Regex TypeDeclaration = new(
        @"\b(?:class|record|struct|interface|enum)\s+(?:class\s+|struct\s+)?([A-Za-z_][A-Za-z0-9_]*)",
        System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>The type names a new file's code declares, or its file name (C# convention) when none is found.</summary>
    private static IEnumerable<string> DeclaredTypes(string? code, string? filePath)
    {
        var names = string.IsNullOrEmpty(code)
            ? new List<string>()
            : TypeDeclaration.Matches(code).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal).ToList();
        if (names.Count == 0 && !string.IsNullOrWhiteSpace(filePath)) names.Add(System.IO.Path.GetFileNameWithoutExtension(filePath));
        return names;
    }

    /// <summary>
    /// <paramref name="prompt"/> without its section. INVARIANT: the section is the last part of a prompt as sent, so
    /// everything from its heading on is cut. The journal uses it: the earlier task has its own entry, and repeating its
    /// whole code in every later call would only cost tokens.
    /// </summary>
    public static string WithoutSection(string prompt)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        int at = prompt.IndexOf(Heading, StringComparison.Ordinal);
        return at < 0 ? prompt : prompt[..at].TrimEnd();
    }

    /// <summary>The section, or null when no needed task has a change left to show.</summary>
    public static string? Compose(PlanRecord plan, IReadOnlyList<PredecessorChangeSet> needed) =>
        ComposeWithFingerprint(plan, needed).Section;

    private static string? Compose(PlanRecord plan, IReadOnlyList<(PredecessorChangeSet Needed, List<(MutationOverlay Change, MutationTarget? Target)> Changes)> sent)
    {
        var numbers = plan.Tasks.OrderBy(t => t.Order).Select((t, i) => (t.Id, Number: i + 1)).ToDictionary(x => x.Id, x => x.Number);
        var blocks = sent
            .Select(n => TaskBlock(numbers.GetValueOrDefault(n.Needed.Task.Id), n.Needed, n.Changes))
            .Where(b => b != null)
            .ToList();
        if (blocks.Count == 0) return null;

        return $"{Heading}: this task needs the tasks below, which generated these changes. A change tagged {NotApplied} "
               + $"is not in the files you read; one tagged {Applied} is. Write this task's changes against the code as "
               + "it will be once all of them are applied, and match its anchors to that code. Do not make these changes again.\n\n"
               + string.Join("\n\n", blocks);
    }

    private static string? TaskBlock(int number, PredecessorChangeSet needed, IReadOnlyList<(MutationOverlay Change, MutationTarget? Target)> sent)
    {
        string title = !string.IsNullOrWhiteSpace(needed.Task.Title)
            ? needed.Task.Title.Trim()
            : needed.Task.Prompt.Trim().Split('\n')[0].Trim();
        string heading = $"Task {number}: {title}";

        if (needed.Snapshot == null) return $"{heading}\n(its changes could not be read from history)";

        var changes = sent.Select(Describe).ToList();
        return changes.Count == 0 ? null : $"{heading}\n{string.Join("\n", changes)}";
    }

    /// <summary>Each change sent with its state and content hash, and one hash over all of them; null when none was sent.</summary>
    private static PredecessorFingerprint? Fingerprint(IReadOnlyList<(PredecessorChangeSet Needed, List<(MutationOverlay Change, MutationTarget? Target)> Changes)> sent)
    {
        var received = sent
            .SelectMany(n => n.Changes.Select(c => new ReceivedPredecessorChange(
                n.Needed.Task.Id, c.Change.ScopeId, c.Change.MutationId, c.Change.State.ToString(), ContentHash(c),
                c.Target?.FilePath.Replace('\\', '/'),string.IsNullOrWhiteSpace(c.Target?.TargetSymbol) ? null : c.Target!.TargetSymbol.Trim())))
            .ToList();
        if (received.Count == 0) return null;

        string all = string.Join("\n", received.Select(r => $"{r.NeededTaskId:N}|{r.ScopeId}|{r.MutationId}|{r.State}|{r.ContentHash}"));
        return new PredecessorFingerprint(Hash(all), received);
    }

    /// <summary>A hash of what the change does: its action, file, anchor and code (line endings normalised). The drift check compares it.</summary>
    internal static string ContentHash((MutationOverlay Change, MutationTarget? Target) entry)
    {
        var (change, target) = entry;
        static string Norm(string? text) => (text ?? string.Empty).Replace("\r\n", "\n");
        return Hash(string.Join("\u001f", change.Action.ToString(), Norm(target?.FilePath.Replace('\\', '/')), Norm(change.SearchAnchor), Norm(change.ReplacementCode)));
    }

    private static string Hash(string text) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    /// <summary>The changes of the task's queue (the chosen alternative's, or the direct ones), discarded ones left out.</summary>
    private static IEnumerable<(MutationOverlay Change, MutationTarget? Target)> Changes(TaskGraphSnapshot snapshot) =>
        QueueChanges(snapshot).Where(c => !IsDiscarded(c.Change));

    /// <summary>Discarded by the user (rejected or skipped): not part of what the task delivers.</summary>
    internal static bool IsDiscarded(MutationOverlay change) => change.IsRejected || change.State == MutationState.Skipped;

    /// <summary>Every change of the task's queue (the chosen alternative's, or the direct ones), discarded ones included.</summary>
    internal static IEnumerable<(MutationOverlay Change, MutationTarget? Target)> QueueChanges(TaskGraphSnapshot snapshot)
    {
        var overlays = snapshot.Mutations ?? Array.Empty<MutationOverlay>();
        var byId = overlays
            .GroupBy(m => new ScopedMutationId(m.ScopeId, m.MutationId))
            .ToDictionary(g => g.Key, g => g.First());

        IEnumerable<MutationOverlay> queue = snapshot.ActiveQueue is { Count: > 0 } active
            ? active.Select(id => byId.GetValueOrDefault(id)).OfType<MutationOverlay>()
            : overlays.Where(m => new ScopedMutationId(m.ScopeId, m.MutationId).IsDirect);

        return queue.Select(m => (m, TargetOf(snapshot.ChangeSet, m)));
    }

    /// <summary>The change's target: looked up in its own scope first, since ids repeat across alternatives.</summary>
    internal static MutationTarget? TargetOf(ChangeSet? changeSet, MutationOverlay change)
    {
        if (changeSet == null) return null;
        var id = new ScopedMutationId(change.ScopeId, change.MutationId);
        var scoped = id.IsDirect
            ? changeSet.DirectTargets
            : changeSet.Alternatives?.FirstOrDefault(a => string.Equals(a.Id, id.ScopeId, StringComparison.OrdinalIgnoreCase))?.Targets;

        return Find(scoped, id.MutationId)
               ?? Find(changeSet.DirectTargets, id.MutationId)
               ?? (changeSet.Alternatives ?? Array.Empty<PlanAlternative>()).Select(a => Find(a.Targets, id.MutationId)).FirstOrDefault(t => t != null);
    }

    private static MutationTarget? Find(IReadOnlyList<MutationTarget>? targets, string id) =>
        targets?.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));

    private static string Describe((MutationOverlay Change, MutationTarget? Target) entry)
    {
        var (change, target) = entry;
        string tag = change.State != MutationState.Applied ? NotApplied : change.IsMarkedDone ? MarkedDone : Applied;
        string path = target?.FilePath.Replace('\\', '/') ?? "(file unknown)";
        string symbol = string.IsNullOrWhiteSpace(target?.TargetSymbol) ? string.Empty : $" {target!.TargetSymbol.Trim()}";

        var sb = new StringBuilder($"- [{tag}] {change.Action}{symbol} in {path}");
        if (!string.IsNullOrWhiteSpace(change.SearchAnchor)) sb.Append("\nAnchor:\n").Append(Fenced(change.SearchAnchor));
        if (!string.IsNullOrWhiteSpace(change.ReplacementCode)) sb.Append("\nCode:\n").Append(Fenced(change.ReplacementCode));
        return sb.ToString();
    }

    private static string Fenced(string code) => $"```\n{code.Replace("\r\n", "\n").TrimEnd()}\n```";
}
