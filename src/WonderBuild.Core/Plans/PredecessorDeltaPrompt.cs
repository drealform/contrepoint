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
    public const string ManualOpen = "THE USER STILL HAS TO DO THIS BY HAND";
    public const string ManualDone = "DONE BY THE USER BY HAND";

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

            // A Manual change's symbol is where the work is done (a scene, a tool), not something it declares.
            if (!change.Action.IsDeletion() && !change.Action.IsManual() && !string.IsNullOrWhiteSpace(target.TargetSymbol) && seen.Add(target.TargetSymbol.Trim()))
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
    /// everything from its start on is cut. The journal uses it: the earlier task has its own entry, and repeating its
    /// whole code in every later call would only cost tokens.
    /// </summary>
    /// <remarks>
    /// The section is found by how it is appended (a blank line, then <see cref="SectionStart"/>; or at the very start
    /// of an empty prompt), not by the heading alone: a user prompt may quote the heading, and a cut there loses the
    /// rest of the prompt. The first such start is the section's own: the code inside it (a change to this file, say)
    /// comes after it, so the last occurrence would be the wrong one.
    /// </remarks>
    public static string WithoutSection(string prompt)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        if (prompt.StartsWith(SectionStart, StringComparison.Ordinal)) return string.Empty;
        int at = prompt.IndexOf("\n\n" + SectionStart, StringComparison.Ordinal);
        return at < 0 ? prompt : prompt[..at].TrimEnd();
    }

    /// <summary>How the section begins; the runner appends it after a blank line (PlanCoordinator.Running).</summary>
    private const string SectionStart = Heading + ": this task needs the tasks below";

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

        return $"{SectionStart}, which generated these changes (each with the approach it took). A change tagged {NotApplied} "
               + $"is not in the files you read; one tagged {Applied} is, "
               + "as the user saved it: where the file differs from the code here, the file is right. Write this task's changes against the code as "
               + "it will be once all of them are applied, and match its anchors to that code. Do not make these changes again.\n\n"
               + (sent.Any(n => n.Changes.Any(c => c.Change.Action.IsManual())) ? ManualNote : string.Empty)
               + string.Join("\n\n", blocks);
    }

    private const string ManualNote = "A Manual change is work the user does by hand; count on the result of its steps, done or not.\n\n";

    private static string? TaskBlock(int number, PredecessorChangeSet needed, IReadOnlyList<(MutationOverlay Change, MutationTarget? Target)> sent)
    {
        string title = !string.IsNullOrWhiteSpace(needed.Task.Title)
            ? needed.Task.Title.Trim()
            : needed.Task.Prompt.Trim().Split('\n')[0].Trim();
        // The planner's id with it: the task's own prompt may name the earlier task by it ("the contract t1 adds").
        string heading = string.IsNullOrWhiteSpace(needed.Task.DraftId) ? $"Task {number}: {title}" : $"Task {number} ({needed.Task.DraftId.Trim()}): {title}";

        if (needed.Snapshot == null) return $"{heading}\n(its changes could not be read from history)";

        var changes = sent.Select(Describe).ToList();
        if (changes.Count == 0) return null;
        // The why behind the code (the task's own one- or two-sentence approach): a dependent task would otherwise see
        // only the result and might work against a choice it cannot see the reason for. Only from the staged change set
        // itself, so no rejected attempt or earlier draft reaches it; one line, capped.
        string? approach = Approach(needed.Snapshot.ChangeSet.ArchitecturalNotes);
        return approach == null
            ? $"{heading}\n{string.Join("\n", changes)}"
            : $"{heading}\nApproach: {approach}\n{string.Join("\n", changes)}";
    }

    /// <summary>Longest approach line carried for one earlier task, in characters.</summary>
    public const int MaxApproachLength = 600;

    /// <summary>The change set's approach on one line, cut at <see cref="MaxApproachLength"/>; null when it wrote none.</summary>
    public static string? Approach(string? notes)
    {
        if (string.IsNullOrWhiteSpace(notes)) return null;
        string line = System.Text.RegularExpressions.Regex.Replace(notes.Trim(), @"\s+", " ");
        return line.Length <= MaxApproachLength ? line : line[..MaxApproachLength].TrimEnd() + "…";
    }

    /// <summary>Each change sent with its state and content hash, and one hash over all of them; null when none was sent.</summary>
    private static PredecessorFingerprint? Fingerprint(IReadOnlyList<(PredecessorChangeSet Needed, List<(MutationOverlay Change, MutationTarget? Target)> Changes)> sent)
    {
        var received = sent
            .SelectMany(n => n.Changes.Select(c => new ReceivedPredecessorChange(
                n.Needed.Task.Id, c.Change.ScopeId, c.Change.MutationId, c.Change.State.ToString(), ContentHash(c),
                c.Target?.FilePath.Replace('\\', '/'), string.IsNullOrWhiteSpace(c.Target?.TargetSymbol) ? null : c.Target!.TargetSymbol.Trim(), c.Change.Action.ToString())))
            .ToList();
        if (received.Count == 0) return null;

        string all = string.Join("\n", received.Select(r => $"{r.NeededTaskId:N}|{r.ScopeId}|{r.MutationId}|{r.State}|{r.ContentHash}"));
        return new PredecessorFingerprint(Hash(all), received);
    }

    /// <summary>A hash of what the change does: its action, file, anchor and code (line endings normalised). The drift check compares it.</summary>
    internal static string ContentHash((MutationOverlay Change, MutationTarget? Target) entry) =>
        ContentHash(entry.Change.Action, entry.Target?.FilePath, entry.Change.SearchAnchor, entry.Change.ReplacementCode);

    /// <summary>The same hash for a change as its workflow engine holds it.</summary>
    public static string ContentHash(MutationItemState change)
    {
        ArgumentNullException.ThrowIfNull(change);
        return ContentHash(change.Action, change.FilePath, change.Anchor, change.ReplacementCode);
    }

    private static string ContentHash(MutationAction action, string? filePath, string? anchor, string? code)
    {
        static string Norm(string? text) => (text ?? string.Empty).Replace("\r\n", "\n");
        return Hash(string.Join("\u001f", action.ToString(), Norm(filePath?.Replace('\\', '/')), Norm(anchor), Norm(code)));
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
        if (change.Action.IsManual()) return DescribeManual(change, target);

        string tag = change.State != MutationState.Applied ? NotApplied : change.IsMarkedDone ? MarkedDone : Applied;
        string path = target?.FilePath.Replace('\\', '/') ?? "(file unknown)";
        string symbol = string.IsNullOrWhiteSpace(target?.TargetSymbol) ? string.Empty : $" {target!.TargetSymbol.Trim()}";

        var sb = new StringBuilder($"- [{tag}] {change.Action}{symbol} in {path}");
        if (!string.IsNullOrWhiteSpace(change.SearchAnchor)) sb.Append("\nAnchor:\n").Append(Fenced(change.SearchAnchor));
        if (!string.IsNullOrWhiteSpace(change.ReplacementCode)) sb.Append("\nCode:\n").Append(Fenced(change.ReplacementCode));
        return sb.ToString();
    }

    private static string DescribeManual(MutationOverlay change, MutationTarget? target)
    {
        string tag = change.State == MutationState.Applied ? ManualDone : ManualOpen;
        string path = target?.FilePath.Replace('\\', '/') ?? string.Empty;

        var sb = new StringBuilder($"- [{tag}] {change.Action} {target?.TargetSymbol.Trim()}".TrimEnd());
        if (path.Length > 0) sb.Append($" ({path})");
        if (!string.IsNullOrWhiteSpace(change.ReplacementCode)) sb.Append("\nSteps:\n").Append(Fenced(change.ReplacementCode));
        return sb.ToString();
    }

    private static string Fenced(string code)
    {
        string body = code.Replace("\r\n", "\n").TrimEnd();
        string fence = FenceFor(body);
        return $"{fence}\n{body}\n{fence}";
    }

    /// <summary>
    /// A Markdown fence for <paramref name="code"/>: backticks, one more than its longest run of them and at least
    /// three, so code that holds a fence itself (Markdown, XML docs) cannot close it early. Only the text sent changes:
    /// fingerprints hash the raw code (<see cref="ContentHash"/>).
    /// </summary>
    internal static string FenceFor(string code)
    {
        int longest = 0, run = 0;
        foreach (char c in code)
        {
            run = c == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        return new string('`', Math.Max(3, longest + 1));
    }
}
