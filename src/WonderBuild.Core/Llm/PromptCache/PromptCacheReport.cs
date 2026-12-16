using System;
using System.Collections.Generic;
using System.Linq;

namespace WonderBuild.Core.Llm.PromptCache;

/// <summary>
/// What a phase's calls measured about the prompt cache, put on its <see cref="PromptCompositionRecord"/>: the figures
/// the calls reported (summed over the phase's calls, each counted once), where the cached part came from (the
/// provider's cache, or a kept proxy chat by Brain's estimate), the pipeline's own note on the cache, and how far into
/// the prompt the cached part reaches. Nothing here predicts a provider's cache: what the calls report is what is shown.
/// </summary>
public static class PromptCacheReport
{
    public const string AwaitingStatus = "Awaiting call";
    public const string SentStatus = "Sent";
    public const string CachedStatus = "Cached";
    public const string PartlyCachedStatus = "Partly cached";
    public const string HeldStatus = "Held by chat";
    public const string PartlyHeldStatus = "Partly held";
    public const string NotSentStatus = "Not sent";

    // The prompt's own order: tools, system, workspace knowledge, run context (outline, then files), journal, the call's tail.
    private static readonly string[] PromptOrder = ["T0", "L0", "L1", "RA", "R", "RC", "H0", "T1"];

    /// <summary><paramref name="record"/> with one more finished call's figures added, and the report they give.</summary>
    public static PromptCompositionRecord WithCall(PromptCompositionRecord record, TokenUsageInfo usage, int contextWindow)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(usage);
        return Report(record with
        {
            Calls = record.Calls + 1,
            InputTokens = record.InputTokens + Math.Max(0, usage.InputTokens),
            OutputTokens = record.OutputTokens + Math.Max(0, usage.OutputTokens),
            ActualCachedTokens = record.ActualCachedTokens + Math.Max(0, usage.CachedTokens),
            HeldByChatTokens = record.HeldByChatTokens + Math.Clamp(usage.HeldByChatTokens, 0, Math.Max(0, usage.CachedTokens)),
            ContextWindow = Math.Max(0, contextWindow)
        });
    }

    /// <summary>
    /// <paramref name="incoming"/>, the composition of the phase's next call, with the calls of <paramref name="previous"/>
    /// (the same phase's record so far) carried over, so a phase of several calls shows them all. With no call counted
    /// yet, <paramref name="incoming"/> itself (its composer already reported it).
    /// </summary>
    public static PromptCompositionRecord CarryCalls(PromptCompositionRecord? previous, PromptCompositionRecord incoming)
    {
        ArgumentNullException.ThrowIfNull(incoming);
        if (previous == null || previous.Calls == 0) return incoming;
        return Report(incoming with
        {
            Calls = previous.Calls + incoming.Calls,
            InputTokens = previous.InputTokens + incoming.InputTokens,
            OutputTokens = previous.OutputTokens + incoming.OutputTokens,
            ActualCachedTokens = previous.ActualCachedTokens + incoming.ActualCachedTokens,
            HeldByChatTokens = previous.HeldByChatTokens + incoming.HeldByChatTokens,
            ContextWindow = incoming.ContextWindow > 0 ? incoming.ContextWindow : previous.ContextWindow,
            ExpectedCacheableTokens = incoming.ExpectedCacheableTokens > 0 ? incoming.ExpectedCacheableTokens : previous.ExpectedCacheableTokens,
            CacheNote = string.IsNullOrEmpty(incoming.CacheNote) ? previous.CacheNote : incoming.CacheNote,
            CallSummary = string.IsNullOrEmpty(incoming.CallSummary) ? previous.CallSummary : incoming.CallSummary
        });
    }

    /// <summary><paramref name="record"/> with the verdict, its detail and each segment's status from its own figures.</summary>
    public static PromptCompositionRecord Report(PromptCompositionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var (verdict, detail) = Describe(record);
        return record with
        {
            CacheVerdict = verdict,
            CacheVerdictDetail = detail,
            IsCacheHit = CallsOf(record) > 0 && record.ActualCachedTokens > 0,
            Segments = SegmentStatuses(record)
        };
    }

    /// <summary>The verdict and its detail for <paramref name="record"/>'s measured figures and note.</summary>
    public static (string Verdict, string Detail) Describe(PromptCompositionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        string note = string.IsNullOrWhiteSpace(record.CacheNote) ? string.Empty : $" {record.CacheNote.Trim()}";
        int callCount = CallsOf(record);
        if (callCount == 0)
        {
            return ("Awaiting the call", $"The cache figures appear when the call finishes.{note}");
        }

        int input = Math.Max(0, record.InputTokens);
        int cached = Math.Max(0, record.ActualCachedTokens);
        int held = Math.Clamp(record.HeldByChatTokens, 0, cached);
        int provider = cached - held;
        string calls = callCount > 1 ? $" over {callCount} calls" : string.Empty;

        if (cached == 0)
        {
            return ("✗ Not cached", $"The provider reported no cached input{calls}.{note}");
        }

        string share = input > 0 ? $" of {input:N0} input tokens ({Share(cached, input):0.#}%)" : " input tokens";
        if (provider == 0)
        {
            return ("✓ Held by chat",
                $"~{held:N0}{share} were already in the kept proxy chat{calls}: Brain's estimate, as the proxy reports no cache.{note}");
        }

        if (held > 0)
        {
            return ("✓ Cached",
                $"{cached:N0}{share}{calls}: {provider:N0} from the provider's cache, ~{held:N0} held by a kept proxy chat (estimated).{note}");
        }

        return ("✓ Cached", $"{cached:N0}{share} read from the provider's cache{calls}.{note}");
    }

    /// <summary>
    /// Each segment's status: how far into the prompt the cached part of an average call reaches, its segments walked in
    /// prompt order with Brain's estimates scaled to the measured input. "Awaiting call" until a call finished.
    /// </summary>
    public static IReadOnlyList<PromptSegmentItem> SegmentStatuses(PromptCompositionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var segments = record.Segments;
        if (segments.Count == 0) return segments;
        int calls = CallsOf(record);
        if (calls == 0)
        {
            return segments.Select(s => s with { CacheStatus = s.EstimatedTokens > 0 ? AwaitingStatus : NotSentStatus }).ToList();
        }

        int cached = Math.Max(0, record.ActualCachedTokens);
        bool heldOnly = cached > 0 && record.HeldByChatTokens >= cached;
        int estimated = segments.Sum(s => Math.Max(0, s.EstimatedTokens));
        double perCallInput = record.InputTokens / (double)calls;
        double scale = estimated > 0 && perCallInput > 0 ? perCallInput / estimated : 1.0;
        double reach = cached / (double)calls;

        var status = new Dictionary<PromptSegmentItem, string>(ReferenceEqualityComparer.Instance);
        double position = 0;
        foreach (var segment in segments.OrderBy(PromptPosition))
        {
            double size = Math.Max(0, segment.EstimatedTokens) * scale;
            string text;
            if (size <= 0) text = NotSentStatus;
            else if (position + size <= reach * 1.02) text = heldOnly ? HeldStatus : CachedStatus;
            else if (position < reach) text = heldOnly ? PartlyHeldStatus : PartlyCachedStatus;
            else text = SentStatus;
            status[segment] = text;
            position += size;
        }

        return segments.Select(s => s with { CacheStatus = status[s] }).ToList();
    }

    /// <summary>The finished calls in <paramref name="record"/>'s figures; a record saved before calls were counted had one when it has figures.</summary>
    public static int CallsOf(PromptCompositionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return record.Calls > 0 ? record.Calls : record.InputTokens > 0 ? 1 : 0;
    }

    private static int PromptPosition(PromptSegmentItem segment)
    {
        int index = Array.IndexOf(PromptOrder, segment.Id?.ToUpperInvariant());
        return index < 0 ? PromptOrder.Length : index;
    }

    private static double Share(int part, int whole) => whole > 0 ? Math.Clamp(part * 100.0 / whole, 0.0, 100.0) : 0.0;
}
