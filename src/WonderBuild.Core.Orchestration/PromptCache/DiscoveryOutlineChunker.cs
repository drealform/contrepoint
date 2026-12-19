using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;

namespace WonderBuild.Core.Orchestration.PromptCache;

/// <summary>
/// What a profile's last Phase 0 sent as the outline: its items in order (file entries, then, once files changed, the
/// updates header and the updated entries), and where its chunks ended. <paramref name="Cuts"/>: the item count at each
/// chunk end. <paramref name="AppendedTokens"/>: the size of the updates since the outline was last sent sorted;
/// <paramref name="BaseTokens"/>: the size of the entries it was sent sorted with.
/// </summary>
public sealed record OutlineOrder(IReadOnlyList<string> Entries, IReadOnlyList<int> Cuts, int AppendedTokens, DateTimeOffset At, int BaseTokens = 0);

/// <summary>
/// The outline as chunk messages, and the order to remember for the next Phase 0. <paramref name="KeptEntries"/>: items
/// sent as last time, in the same place; <paramref name="MovedEntries"/>: new, changed or removed files appended as updates.
/// </summary>
public sealed record ArrangedOutline(ContextChunks Chunks, OutlineOrder Order, int KeptEntries, int MovedEntries, bool Sorted);

/// <summary>
/// Cuts the Phase 0 lean outline into chunks, each sent as its own message, so the next task's Phase 0 reuses the
/// provider's prompt cache up to the first chunk that changed (Cache A).
/// </summary>
/// <remarks>
/// <para>INVARIANT: chunks are cut only between file entries (lines starting with <c>[</c>) and before the listed-files
/// section, which is one entry of its own. The header and legend open
/// the first chunk; the closing rule is a chunk of its own, so the entries before it end the same way whatever follows.
/// No "part N of M" labels: the count changes as the outline grows and would rewrite every chunk.</para>
/// <para>Across tasks (<see cref="Arrange"/>) the outline only grows at its end: everything the last Phase 0 sent stays
/// as it was, and new or changed files follow under <see cref="UpdatesHeader"/> (a removed file as a note), so a later
/// entry for a path replaces the earlier one. The whole previous outline then stays a prefix of the next, which Gemini's
/// cache needs (it reuses an earlier request only whole) and which gives Claude and OpenAI full hits too. A changed file
/// is listed twice until the reset: the outline goes back to sorted, each file once, when the updates grow past
/// <see cref="MaxUpdateShare"/> of the entries it was sorted with, or the last order is older than the cache lifetime.
/// Only Phase 0 with "cache the discovery outline" on arranges the outline at all.</para>
/// </remarks>
public static class DiscoveryOutlineChunker
{
    /// <summary>The target size of a chunk, by <see cref="TokenEstimator"/>; a single larger entry makes a larger chunk.</summary>
    public const int ChunkTokens = 3500;

    /// <summary>The updates may grow to this share of the sorted entries' size before the outline is sorted again.</summary>
    public const double MaxUpdateShare = 0.2;

    /// <summary>Opens the updates: the entries after it replace earlier ones for the same path.</summary>
    public const string UpdatesHeader =
        "=== UPDATED SINCE THE OUTLINE ABOVE: an entry below replaces the entry above for the same path ===";

    private const string RemovedNote = " (removed: no longer in the workspace)";

    // The key of the listed-files section (WorkspaceSymbolFormatter.ListedFilesHeading and its lines): one item of its
    // own, so a change to it re-sends the section alone and a change to the last outlined file leaves it out.
    private const string ListedSectionKey = "\0listed";

    private static readonly string ListedSectionRemoved =
        WorkspaceSymbolFormatter.ListedFilesHeading + "\n(none: no longer in the workspace)";

    /// <summary>The outline in sorted order, cut greedily: the first Phase 0's layout.</summary>
    public static IReadOnlyList<string> Chunk(string? outline, int chunkTokens = ChunkTokens) =>
        Arrange(outline, previous: null, DateTimeOffset.UtcNow, chunkTokens).Chunks.Chunks;

    /// <summary>
    /// The outline laid out against <paramref name="previous"/> (the profile's last Phase 0; null for none). Cache markers
    /// go on the first chunk, on the last chunk kept from <paramref name="previous"/> and on the last entry chunk.
    /// </summary>
    public static ArrangedOutline Arrange(
        string? outline, OutlineOrder? previous, DateTimeOffset now, int chunkTokens = ChunkTokens, TimeSpan? lifetime = null)
    {
        if (chunkTokens <= 0) throw new ArgumentOutOfRangeException(nameof(chunkTokens));

        var (head, entries, closing) = Parse(Normalize(outline));
        bool usable = previous != null && now - previous.At <= (lifetime ?? DiscoveryOutlineCacheTracker.CacheLifetime);

        List<string> order;
        int appendedTokens = 0, kept = 0, moved = 0;
        int baseTokens = entries.Sum(TokenEstimator.EstimateTokens);
        if (usable)
        {
            var updates = Updates(previous!.Entries, entries);
            bool opensUpdates = updates.Count > 0 && !previous.Entries.Contains(UpdatesHeader, StringComparer.Ordinal);
            appendedTokens = previous.AppendedTokens + updates.Sum(TokenEstimator.EstimateTokens)
                + (opensUpdates ? TokenEstimator.EstimateTokens(UpdatesHeader) : 0);
            int sortedWith = previous.BaseTokens > 0 ? previous.BaseTokens : baseTokens;
            if (appendedTokens <= MaxUpdateShare * sortedWith)
            {
                order = previous.Entries.Concat(opensUpdates ? new[] { UpdatesHeader } : Array.Empty<string>()).Concat(updates).ToList();
                (kept, moved, baseTokens) = (previous.Entries.Count, updates.Count, sortedWith);
            }
            else
            {
                usable = false;
                order = entries;
                appendedTokens = 0;
            }
        }
        else
        {
            order = entries;
        }

        // Chunks wholly inside the part shared with the last order keep their exact ends, so they stay byte-identical.
        int shared = usable ? CommonPrefix(previous!.Entries, order) : 0;
        var cuts = usable ? previous!.Cuts.Where(c => c > 0 && c <= shared).ToList() : new List<int>();
        int keptCut = cuts.Count > 0 ? cuts[^1] : -1;
        cuts.AddRange(GreedyCuts(head, order, cuts.Count > 0 ? cuts[^1] : 0, chunkTokens));

        var chunks = new List<string>();
        var marked = new List<bool>();
        int from = 0;
        foreach (int cut in cuts)
        {
            var parts = new List<string>();
            if (from == 0 && head.Length > 0) parts.Add(head);
            parts.AddRange(order.Skip(from).Take(cut - from));
            chunks.Add(string.Join("\n", parts));
            marked.Add(from == 0 || cut == keptCut || cut == order.Count);
            from = cut;
        }
        if (chunks.Count == 0 && head.Length > 0)
        {
            chunks.Add(head);
            marked.Add(true);
        }
        if (closing != null)
        {
            chunks.Add(closing);
            marked.Add(false);
        }

        var newOrder = new OutlineOrder(order, cuts, usable ? appendedTokens : 0, now, baseTokens);
        return new ArrangedOutline(new ContextChunks(chunks, LongLived: true, marked), newOrder, kept, moved, Sorted: newOrder.AppendedTokens == 0);
    }

    /// <summary>
    /// The entries to append after <paramref name="sent"/> so it describes <paramref name="current"/>: each file whose
    /// last sent entry differs or is missing, as it is now, then a note for each file sent before and now gone.
    /// </summary>
    private static List<string> Updates(IReadOnlyList<string> sent, IReadOnlyList<string> current)
    {
        var latest = new Dictionary<string, string>(StringComparer.Ordinal);
        var sentOrder = new List<string>();
        foreach (var item in sent)
        {
            if (PathOf(item) is not { } path) continue;
            if (!latest.ContainsKey(path)) sentOrder.Add(path);
            latest[path] = item;
        }

        var updates = new List<string>();
        var currentPaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in current)
        {
            string? path = PathOf(entry);
            if (path != null) currentPaths.Add(path);
            if (path == null || !latest.TryGetValue(path, out var last) || !string.Equals(last, entry, StringComparison.Ordinal))
            {
                updates.Add(entry);
            }
        }

        foreach (var path in sentOrder)
        {
            if (currentPaths.Contains(path)) continue;
            string removed = path == ListedSectionKey ? ListedSectionRemoved : "[" + path + "]" + RemovedNote;
            if (!string.Equals(latest[path], removed, StringComparison.Ordinal)) updates.Add(removed);
        }
        return updates;
    }

    /// <summary>
    /// The path of a file entry (its first line is <c>[path]</c>, maybe followed by more), <see cref="ListedSectionKey"/>
    /// for the listed-files section; null for other items.
    /// </summary>
    private static string? PathOf(string item)
    {
        if (IsListedSectionStart(item)) return ListedSectionKey;
        if (!item.StartsWith('[')) return null;
        int end = item.IndexOf(']');
        return end > 1 ? item[1..end] : null;
    }

    private static IEnumerable<int> GreedyCuts(string head, IReadOnlyList<string> order, int start, int chunkTokens)
    {
        int tokens = start == 0 ? TokenEstimator.EstimateTokens(head) : 0;
        bool hasEntry = false;
        for (int i = start; i < order.Count; i++)
        {
            int entryTokens = TokenEstimator.EstimateTokens(order[i]);
            if (hasEntry && tokens + entryTokens > chunkTokens)
            {
                yield return i;
                tokens = 0;
            }
            tokens += entryTokens;
            hasEntry = true;
        }
        if (order.Count > start) yield return order.Count;
    }

    private static int CommonPrefix(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        int n = 0;
        while (n < a.Count && n < b.Count && string.Equals(a[n], b[n], StringComparison.Ordinal)) n++;
        return n;
    }

    /// <summary>
    /// The text before the first entry (header, legend), each entry with its symbol lines, the listed-files section (from
    /// <see cref="WorkspaceSymbolFormatter.ListedFilesHeading"/> to the end, one item) and the closing rule (a last line
    /// of '=' only). Joined with newlines, in that order, they are <paramref name="text"/>.
    /// </summary>
    private static (string Head, List<string> Entries, string? Closing) Parse(string text)
    {
        var lines = text.Length == 0 ? new List<string>() : text.Split('\n').ToList();
        string? closing = null;
        if (lines.Count > 0 && lines[^1].Length > 0 && lines[^1].All(c => c == '='))
        {
            closing = lines[^1];
            lines.RemoveAt(lines.Count - 1);
        }

        var head = new List<string>();
        var entries = new List<string>();
        List<string>? entry = null;
        bool inListedSection = false;
        foreach (var line in lines)
        {
            // The listed section comes last: its lines are folder names, never entries, whatever they start with.
            bool startsSection = !inListedSection && IsListedSectionStart(line);
            if (startsSection || (!inListedSection && line.StartsWith('[')))
            {
                if (entry != null) entries.Add(string.Join("\n", entry));
                entry = new List<string> { line };
                inListedSection = startsSection;
            }
            else if (entry != null)
            {
                entry.Add(line);
            }
            else
            {
                head.Add(line);
            }
        }
        if (entry != null) entries.Add(string.Join("\n", entry));
        return (string.Join("\n", head), entries, closing);
    }

    private static bool IsListedSectionStart(string text) =>
        text.StartsWith(WorkspaceSymbolFormatter.ListedFilesHeading, StringComparison.Ordinal);

    // The same normalization PromptLayoutComposer applies to R0, so the joined chunks equal the R0 it accounts for.
    private static string Normalize(string? input) =>
        string.IsNullOrEmpty(input) ? string.Empty : input.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
}
