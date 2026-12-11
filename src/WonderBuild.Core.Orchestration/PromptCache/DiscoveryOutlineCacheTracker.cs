using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using WonderBuild.Core.Llm;

namespace WonderBuild.Core.Orchestration.PromptCache;

/// <summary>
/// Per profile and workspace (in memory, keyed by <see cref="KeyFor"/>): the order the last Phase 0 sent the outline in,
/// so the next one keeps unchanged entries in place (<see cref="DiscoveryOutlineChunker.Arrange"/>), and its chunks, to
/// say how much of the next Phase 0 the provider's prompt cache should cover (Cache A). The estimate is
/// information only: the provider decides what it caches.
/// </summary>
public sealed class DiscoveryOutlineCacheTracker
{
    /// <summary>Past this, the last Phase 0's cache is taken as gone (Claude's long marker lives 1 hour).</summary>
    public static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(1);

    public static DiscoveryOutlineCacheTracker Shared { get; } = new();

    /// <summary>
    /// The key of a profile's Phase 0 in a workspace. INVARIANT: another workspace starts afresh (its outline never
    /// follows the last workspace's entries, nor is it padded to that one's size); the folder scope is not part of the
    /// key, so narrowing or widening it within one workspace keeps the cached outline.
    /// </summary>
    public static string KeyFor(string profileName, string? workspaceRoot)
    {
        ArgumentNullException.ThrowIfNull(profileName);
        if (string.IsNullOrWhiteSpace(workspaceRoot)) return profileName;

        string root = workspaceRoot.Trim();
        try
        {
            root = Path.GetFullPath(root);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // Not a path this machine reads: the editor's spelling, normalized below, still tells workspaces apart.
        }
        return profileName + "\n" + root.Replace('\\', '/').TrimEnd('/');
    }

    private sealed record LastSend(IReadOnlyList<string> ChunkHashes, DateTimeOffset At);

    private sealed record LastPrompt(int RealTokens, int EstimatedTokens, DateTimeOffset At);

    /// <summary>Padding only while the last Phase 0 may still be cached: Gemini's implicit entries lasted 5 to 15 minutes.</summary>
    public static readonly TimeSpan PaddingWindow = TimeSpan.FromMinutes(10);

    /// <summary>Added to the last Phase 0's size, for the error of scaling Brain's estimate to the provider's count.</summary>
    public const int PaddingMargin = 128;

    /// <summary>A larger shortfall means the session moved on; padding it would cost more than the cache is likely worth.</summary>
    public const int MaxPadding = 2000;

    private readonly ConcurrentDictionary<string, LastPrompt> _prompts = new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<string, LastSend> _last = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, OutlineOrder> _orders = new(StringComparer.OrdinalIgnoreCase);

    // The outline prefix last warmed up per key (RunContextWarmUp), misses of warmed Phase 0s in a row, and keys whose
    // warm-ups stopped paying off (warming resumes after CacheLifetime).
    private sealed record Warmed(string Hash, int Tokens, DateTimeOffset At);
    private readonly ConcurrentDictionary<string, Warmed> _warmed = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, int> _warmMisses = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _warmOffUntil = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Warmed Phase 0s in a row that found less than half the warmed outline cached before warming pauses.</summary>
    public const int MaxWarmMisses = 2;

    /// <summary>
    /// Whether the outline prefix <paramref name="prefixHash"/> needs a warm-up: it was never warmed for this key, the
    /// base outline changed, or the last warm-up is older than <see cref="CacheLifetime"/>. False while warming is paused.
    /// </summary>
    public bool NeedsWarmUp(string key, string prefixHash, DateTimeOffset now)
    {
        if (_warmOffUntil.TryGetValue(key, out var until) && now < until) return false;
        return !_warmed.TryGetValue(key, out var w) || w.Hash != prefixHash || now - w.At > CacheLifetime;
    }

    public void RecordWarmUp(string key, string prefixHash, int estimatedTokens, DateTimeOffset now) =>
        _warmed[key] = new Warmed(prefixHash, estimatedTokens, now);

    /// <summary>
    /// What a Phase 0 after a warm-up of <paramref name="prefixHash"/> found cached. Less than half the warmed prefix: the
    /// cache is gone, so the next Phase 0 warms again; after <see cref="MaxWarmMisses"/> such misses in a row warming
    /// pauses for <see cref="CacheLifetime"/>, so a provider whose cache does not work this way is not charged for
    /// warm-ups task after task. Nothing when the provider reports no cached tokens.
    /// </summary>
    public bool RecordWarmedPhase0(string key, string prefixHash, int? cachedTokens, DateTimeOffset now)
    {
        if (cachedTokens == null || !_warmed.TryGetValue(key, out var w) || w.Hash != prefixHash) return false;
        if (cachedTokens >= w.Tokens / 2)
        {
            _warmMisses.TryRemove(key, out _);
            return false;
        }

        _warmed.TryRemove(key, out _);
        int misses = _warmMisses.AddOrUpdate(key, 1, (_, m) => m + 1);
        if (misses < MaxWarmMisses) return false;
        _warmMisses.TryRemove(key, out _);
        _warmOffUntil[key] = now + CacheLifetime;
        return true;
    }

    /// <summary>The outline's chunks for this profile's Phase 0, laid out against its last one, which this replaces.</summary>
    public ArrangedOutline Arrange(string key, string? outline, DateTimeOffset now, int chunkTokens = DiscoveryOutlineChunker.ChunkTokens)
    {
        _orders.TryGetValue(key, out var previous);
        var arranged = DiscoveryOutlineChunker.Arrange(outline, previous, now, chunkTokens);
        _orders[key] = arranged.Order;
        return arranged;
    }

    /// <summary>
    /// The chunks of this Phase 0 compared with the profile's last one, which this one then replaces.
    /// <paramref name="toolTokens"/>: the tool definitions sent before the messages, part of every cached prefix.
    /// </summary>
    public DiscoveryOutlineCacheExpectation Track(string key, IReadOnlyList<LlmChatMessage> messages, DateTimeOffset now, int toolTokens = 0)
    {
        ArgumentNullException.ThrowIfNull(messages);

        // The chunks are the user messages after the workspace knowledge and its acknowledgement; the last message is
        // the dynamic one. Everything before the first chunk is the same in every Phase 0 of the session.
        int firstChunk = messages.Count > 2 && messages[2].Role == LlmRole.Assistant ? 3 : 1;
        var chunkMessages = messages.Skip(firstChunk).Take(Math.Max(0, messages.Count - 1 - firstChunk)).ToList();
        var hashes = chunkMessages.Select(m => Hash(m.Content)).ToList();
        int prefixTokens = toolTokens + TokenEstimator.EstimateTokens(messages.Take(firstChunk));

        _last.TryGetValue(key, out var last);
        _last[key] = new LastSend(hashes, now);

        if (last == null)
        {
            return new DiscoveryOutlineCacheExpectation(hashes.Count, 0, prefixTokens, Reason: "first Phase 0 of this profile in this workspace");
        }

        if (now - last.At > CacheLifetime)
        {
            return new DiscoveryOutlineCacheExpectation(hashes.Count, 0, 0, Reason: $"last Phase 0 {(now - last.At).TotalMinutes:0} min ago");
        }

        int unchanged = 0;
        while (unchanged < hashes.Count && unchanged < last.ChunkHashes.Count && hashes[unchanged] == last.ChunkHashes[unchanged])
        {
            unchanged++;
        }

        int expected = prefixTokens + TokenEstimator.EstimateTokens(chunkMessages.Take(unchanged));
        return new DiscoveryOutlineCacheExpectation(hashes.Count, unchanged, expected, Reason: null);
    }

    /// <summary>The size of a Phase 0 request as the provider counted it, next to Brain's estimate of the same request.</summary>
    public void RecordPrompt(string key, int realTokens, int estimatedTokens, DateTimeOffset now)
    {
        if (realTokens > 0 && estimatedTokens > 0) _prompts[key] = new LastPrompt(realTokens, estimatedTokens, now);
    }

    /// <summary>
    /// The tokens to add to a Phase 0 of <paramref name="estimatedTokens"/> (Brain's estimate) so it is at least as long
    /// as this profile's last Phase 0 plus <see cref="PaddingMargin"/>, in the provider's own tokens: the estimate is
    /// scaled by the last request's real/estimated ratio, since the two share most of their text. 0 when it is long
    /// enough already, the last one is older than <see cref="PaddingWindow"/>, or the gap passes <see cref="MaxPadding"/>.
    /// </summary>
    public int PaddingFor(string key, int estimatedTokens, DateTimeOffset now)
    {
        if (!_prompts.TryGetValue(key, out var last) || now - last.At > PaddingWindow) return 0;
        double ratio = last.RealTokens / (double)last.EstimatedTokens;
        int need = last.RealTokens + PaddingMargin - (int)Math.Round(estimatedTokens * ratio);
        return need is > 0 and <= MaxPadding ? need : 0;
    }

    /// <summary>
    /// Marked filler lines worth at least <paramref name="tokens"/> provider tokens (Brain's estimate times
    /// <paramref name="ratio"/>), each telling the model to ignore it.
    /// </summary>
    public static string Filler(int tokens, double ratio)
    {
        const string line = "(prompt cache alignment, ignore this line)\n";
        var filler = new StringBuilder();
        while (TokenEstimator.EstimateTokens(filler.ToString()) * ratio < tokens) filler.Append(line);
        return filler.ToString();
    }

    /// <summary>The last Phase 0's real/estimated ratio for <paramref name="key"/>; 1 when none.</summary>
    public double Ratio(string key) =>
        _prompts.TryGetValue(key, out var last) ? last.RealTokens / (double)last.EstimatedTokens : 1.0;

    private static string Hash(string content) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
}

/// <summary>
/// <paramref name="UnchangedChunks"/> of <paramref name="Chunks"/> match the last Phase 0 from the first on;
/// <paramref name="ExpectedCachedTokens"/> estimates what the provider should report as cached (by Brain's estimator,
/// which counts fewer tokens than Claude's tokenizer).
/// </summary>
public sealed record DiscoveryOutlineCacheExpectation(int Chunks, int UnchangedChunks, int ExpectedCachedTokens, string? Reason)
{
    /// <summary>One log line, e.g. <c>chunks 1-2/4 unchanged, expected ~8,400, cached 8,412 (HIT)</c>.</summary>
    public string Describe(int? cachedTokens, string? layout = null)
    {
        string chunks = UnchangedChunks == 0 ? $"no chunk of {Chunks} unchanged"
            : UnchangedChunks == 1 ? $"chunk 1/{Chunks} unchanged"
            : $"chunks 1-{UnchangedChunks}/{Chunks} unchanged";
        string reason = Reason != null ? $" ({Reason})" : string.Empty;
        string order = layout != null ? $"; {layout}" : string.Empty;
        string cached = cachedTokens is { } c ? $", cached {c:N0} ({(c > 0 ? "HIT" : "MISS")})" : ", cached not reported";
        return $"{chunks}{reason}{order}, expected ~{ExpectedCachedTokens:N0}{cached}";
    }
}
