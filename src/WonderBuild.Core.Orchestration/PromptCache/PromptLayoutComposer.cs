using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Orchestration.Pipelines;

namespace WonderBuild.Core.Orchestration.PromptCache;

public sealed record PhaseTail(
    string UserPrompt,
    string? TargetScope = null,
    StructuredOutputSpec? OutputSpec = null,
    string? OutputDirective = null,
    IReadOnlyList<PromptAttachment>? Attachments = null,
    string? ArchitecturalScope = null
);

/// <summary>
/// The run context sent as messages of its own, before the dynamic message, so a provider's prompt cache can stop at
/// their ends. The chunks, joined with a newline, are the run segment's R0 (and R1,
/// when it has one); they are left out of the dynamic message. <paramref name="LongLived"/>: the chunks (and the
/// workspace knowledge before them) are reused across tasks, so their cache markers ask for the long lifetime.
/// <paramref name="Marked"/>: which chunks end with a cache marker, by index; null marks every chunk.
/// </summary>
public sealed record ContextChunks(IReadOnlyList<string> Chunks, bool LongLived = false, IReadOnlyList<bool>? Marked = null);

public sealed record ComposedPrompt(
    string SystemInstruction,
    string UserContent,
    IReadOnlyList<LlmChatMessage> Messages,
    StructuredOutputSpec? OutputSpec,
    PrefixProofRecord Proof,
    PromptCompositionRecord Composition
);

public static class PromptLayoutComposer
{
    public static ComposedPrompt Compose(
        LedgerSnapshot ledger,
        RunSegment run,
        PhaseTail tail,
        bool supportsForcedTools = true,
        int actualCachedTokens = 0,
        string phaseId = PipelinePhases.Design,
        string phaseName = PipelinePhases.DesignName,
        IPrefixHashTracker? hashTracker = null,
        bool sendJsonSchemaInPrompt = true,
        ContextChunks? contextChunks = null)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(tail);

        // 1. Segment T0: Unified Tools Header
        string t0Content = supportsForcedTools
            ? UnifiedToolRegistry.ToolsManifestJson
            : "";

        // 2. Message 0: L0 System Instruction (Immutable)
        string l0Content = Normalize(ledger.L0_SystemInstruction);

        // 3. Session Prefix Segment: L1 Workspace Knowledge
        string l1Content = Normalize(ledger.L1_WorkspaceKnowledge);
        var sessionPrefix = ledger.SessionPrefixText;

        // 4. Run Prefix Segments: R0 (Lean/Targeted AST + Editor Context + Hydrated Files), R1 (Rebound), H0 (Journal)
        string r0Content = Normalize(run.R0_BaseContext);
        string r1Content = Normalize(run.R1_ReboundContext ?? string.Empty);
        string h0Content = Normalize(run.H0_ConversationJournal ?? string.Empty);

        var runParts = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(r0Content)) runParts.Add(r0Content);
        if (!string.IsNullOrWhiteSpace(r1Content)) runParts.Add(r1Content);
        string runPrefix = string.Join("\n\n", runParts);

        var dynamicPrefixParts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(h0Content)) dynamicPrefixParts.Add(h0Content);
        if (!string.IsNullOrWhiteSpace(r0Content)) dynamicPrefixParts.Add(r0Content);
        if (!string.IsNullOrWhiteSpace(r1Content)) dynamicPrefixParts.Add(r1Content);
        string fullRunPrefixText = string.Join("\n\n", dynamicPrefixParts);

        // 5. Tail Segment: T1 User Prompt + Target Scope + Architectural Scope + Volatile Directive
        var bodyParts = new List<string>(4);
        if (tail.OutputSpec == null)
        {
            // Consultation / Ask Mode: system directive precedes user prompt so query is the final call-to-action
            if (!string.IsNullOrWhiteSpace(tail.OutputDirective))
            {
                bodyParts.Add(Normalize(tail.OutputDirective));
            }
            if (!string.IsNullOrWhiteSpace(tail.TargetScope))
            {
                bodyParts.Add(Normalize(tail.TargetScope));
            }
            if (!string.IsNullOrWhiteSpace(tail.ArchitecturalScope))
            {
                bodyParts.Add(Normalize(tail.ArchitecturalScope));
            }
            if (!string.IsNullOrWhiteSpace(tail.UserPrompt))
            {
                bodyParts.Add($"Request: {Normalize(tail.UserPrompt)}");
            }
        }
        else
        {
            // Task / Plan Mode: user prompt is input payload, followed by TargetScope, ArchitecturalScope, and output directive
            if (!string.IsNullOrWhiteSpace(tail.UserPrompt))
            {
                bodyParts.Add($"Request: {Normalize(tail.UserPrompt)}");
            }
            if (!string.IsNullOrWhiteSpace(tail.TargetScope))
            {
                bodyParts.Add(Normalize(tail.TargetScope));
            }
            if (!string.IsNullOrWhiteSpace(tail.ArchitecturalScope))
            {
                bodyParts.Add(Normalize(tail.ArchitecturalScope));
            }
            if (!string.IsNullOrWhiteSpace(tail.OutputDirective))
            {
                bodyParts.Add(Normalize(tail.OutputDirective));
            }
        }

        string? outputInstruction = null;
        if (tail.OutputSpec != null)
        {
            outputInstruction = !supportsForcedTools
                ? (sendJsonSchemaInPrompt ? StructuredOutputInstructions.BuildJsonInstruction(tail.OutputSpec, includeEscapingDirective: true) : null)
                : StructuredOutputInstructions.BuildToolInstruction(tail.OutputSpec);
        }

        string messageTailContent = string.Join("\n\n", bodyParts);
        string t1Content = !string.IsNullOrWhiteSpace(outputInstruction)
            ? (string.IsNullOrWhiteSpace(messageTailContent) ? outputInstruction : $"{messageTailContent}\n\n{outputInstruction}")
            : messageTailContent;

        // Stable run context (R0 AST/hydrated files) precedes the volatile journal (H0) so a provider's
        // implicit prefix caching can cover the run context across turns when only the journal grows.
        // The request tail stays last for adherence. Content and hashes are unchanged by this ordering.
        // With context chunks the run context goes in their own messages instead (they hold R0 and R1). A run segment
        // kept in parts for the prompt cache (Cache B) brings its own.
        if (contextChunks == null && run.CacheParts is { Count: > 0 } parts)
        {
            contextChunks = new ContextChunks(string.IsNullOrWhiteSpace(r1Content) ? parts : parts.Append(r1Content).ToList());
        }
        var chunks = contextChunks?.Chunks
            .Select((text, i) => (Text: text, Marked: contextChunks.Marked is { } marks && i < marks.Count ? marks[i] : true))
            .Where(c => !string.IsNullOrWhiteSpace(c.Text))
            .ToList();
        bool chunked = chunks is { Count: > 0 };
        var dynamicParts = new List<string>(3);
        if (!chunked && !string.IsNullOrWhiteSpace(runPrefix)) dynamicParts.Add(runPrefix);
        if (!string.IsNullOrWhiteSpace(h0Content)) dynamicParts.Add(h0Content);
        if (!string.IsNullOrWhiteSpace(messageTailContent)) dynamicParts.Add(messageTailContent);
        string dynamicUserContent = string.Join("\n\n", dynamicParts);

        string fullUserContent = !string.IsNullOrWhiteSpace(sessionPrefix)
            ? (string.IsNullOrWhiteSpace(dynamicUserContent) ? sessionPrefix : $"{sessionPrefix}\n\n{dynamicUserContent}")
            : dynamicUserContent;

        var messages = new List<LlmChatMessage>(4 + (chunks?.Count ?? 0));
        messages.Add(new LlmChatMessage(LlmRole.System, l0Content));
        bool longLived = chunked && contextChunks!.LongLived;

        if (!string.IsNullOrWhiteSpace(sessionPrefix))
        {
            messages.Add(new LlmChatMessage(LlmRole.User, sessionPrefix, IsCacheBreakpoint: true, LongCacheLifetime: longLived));
            messages.Add(new LlmChatMessage(LlmRole.Assistant, "Workspace baseline loaded. Ready for task context."));
        }

        if (chunked)
        {
            // A marked chunk end is a possible cache stop; a client that caps its markers (Claude: 4) picks among them.
            foreach (var chunk in chunks!)
            {
                messages.Add(new LlmChatMessage(LlmRole.User, Normalize(chunk.Text), IsCacheBreakpoint: chunk.Marked, LongCacheLifetime: longLived));
            }
        }

        messages.Add(new LlmChatMessage(LlmRole.User, dynamicUserContent, Attachments: tail.Attachments));

        // 6. Mathematical Proof Computation
        byte[] sessionBytes = Encoding.UTF8.GetBytes(supportsForcedTools
                    ? $"{t0Content}\n\n{l0Content}\n\n{sessionPrefix}"
                    : $"{l0Content}\n\n{sessionPrefix}");
        byte[] runBytes = Encoding.UTF8.GetBytes(fullRunPrefixText);

        long attachmentBytes = tail.Attachments?.Sum(a => a.ByteLength) ?? 0;
        int attachmentTokens = tail.Attachments?.Sum(TokenEstimator.EstimateTokens) ?? 0;

        byte[] baseTotalBytes = Encoding.UTF8.GetBytes($"{t0Content}\n\n{l0Content}\n\n{fullUserContent}");
        int totalPayloadBytes = (int)Math.Min(int.MaxValue, baseTotalBytes.Length + attachmentBytes);

        int estimatedSessionTokens = TokenEstimator.EstimateTokens(sessionPrefix);
        int estimatedRunTokens = TokenEstimator.EstimateTokens(fullRunPrefixText);
        int estimatedTotalTokens = TokenEstimator.EstimateTokens(messages)
            + (supportsForcedTools ? TokenEstimator.EstimateTokens(t0Content) : 0);

        string currentSessionHash = Convert.ToHexString(SHA256.HashData(sessionBytes));
        string currentRunHash = Convert.ToHexString(SHA256.HashData(runBytes));

        var proof = new PrefixProofRecord(
            SessionPrefixBytes: sessionBytes.Length,
            SessionPrefixHash: currentSessionHash,
            RunPrefixBytes: runBytes.Length,
            RunPrefixHash: currentRunHash,
            TotalBytes: totalPayloadBytes,
            EstimatedSessionTokens: estimatedSessionTokens,
            EstimatedRunTokens: estimatedRunTokens,
            EstimatedTotalTokens: estimatedTotalTokens
        );

        // 7. Granular Segment Breakdown (All 6 active segments)
        int t1ByteCount = Encoding.UTF8.GetByteCount(t1Content) + (int)Math.Min(int.MaxValue, attachmentBytes);
        int t1TokenCount = TokenEstimator.EstimateTokens(t1Content) + attachmentTokens;

        // Display split of the run context; the prompt itself keeps runPrefix as one contiguous block.
        var (runStructure, runSourceCode) = RunContextSections.Split(runPrefix);

        var rawSegments = new List<(string Id, string Name, string Content, int Bytes, int Tokens, string CacheStatus, string ColorHex)>
        {
            ("T0", "Unified Tools Header", t0Content, Encoding.UTF8.GetByteCount(t0Content), TokenEstimator.EstimateTokens(t0Content), "Cached Prefix", "#007ACC"),
            ("L0", "System Instruction", l0Content, Encoding.UTF8.GetByteCount(l0Content), TokenEstimator.EstimateTokens(l0Content), "Cached Prefix", "#4EC9B0"),
            ("L1", "Workspace Knowledge", l1Content, Encoding.UTF8.GetByteCount(l1Content), TokenEstimator.EstimateTokens(l1Content), "Cached Prefix", "#9CDCFE"),
            ("H0", "Conversation Journal", h0Content, Encoding.UTF8.GetByteCount(h0Content), TokenEstimator.EstimateTokens(h0Content), "Session History", "#B5CEA8"),
            ("RA", "Run Context: AST & Structure", runStructure, Encoding.UTF8.GetByteCount(runStructure), TokenEstimator.EstimateTokens(runStructure), "Run Context", "#DCDCAA"),
            ("RC", "Run Context: Source Code", runSourceCode, Encoding.UTF8.GetByteCount(runSourceCode), TokenEstimator.EstimateTokens(runSourceCode), "Run Context", "#DCDCAA"),
            ("T1", "User Prompt & Tail Directives", t1Content, t1ByteCount, t1TokenCount, "Call Specific", "#D4D4D4")
        };

        // Normalize percentages against the sum of all segment bytes (including T1 output instructions & attachments)
        // so that segment percentages never exceed 100% and always sum to ~100%.
        long segmentByteSum = 0;
        for (int i = 0; i < rawSegments.Count; i++)
        {
            segmentByteSum += Math.Max(0, rawSegments[i].Bytes);
        }
        double segmentByteDenominator = Math.Max(1L, segmentByteSum);

        var segmentItems = new List<PromptSegmentItem>(rawSegments.Count);
        foreach (var (id, name, content, bCount, tCount, cacheStatus, colorHex) in rawSegments)
        {
            double pct = Math.Round((bCount / segmentByteDenominator) * 100.0, 1);

            segmentItems.Add(new PromptSegmentItem(
                Id: id,
                Name: name,
                Content: content,
                Bytes: bCount,
                EstimatedTokens: tCount,
                PercentOfTotal: pct,
                CacheStatus: cacheStatus,
                AccentColorHex: colorHex
            ));
        }

        // A marker caches everything before it, so the cacheable prefix runs to the last marked chunk: unmarked chunks
        // before it count, chunks after it do not.
        int markedContextTokens = 0;
        if (chunked)
        {
            int lastMarked = chunks!.FindLastIndex(c => c.Marked);
            for (int i = 0; i <= lastMarked; i++)
            {
                markedContextTokens += TokenEstimator.EstimateTokens(Normalize(chunks[i].Text));
            }
        }

        int expectedCacheTokens = (supportsForcedTools ? TokenEstimator.EstimateTokens(t0Content) : 0)
                    + TokenEstimator.EstimateTokens(l0Content)
                    + TokenEstimator.EstimateTokens(l1Content)
                    + markedContextTokens;

        var effectiveTracker = hashTracker ?? ledger.HashTracker;
        var (verdict, detail, isHit) = EvaluateCacheVerdict(
            currentSessionHash,
            expectedCacheTokens,
            actualCachedTokens,
            tracker: effectiveTracker);

        var composition = new PromptCompositionRecord(
            Proof: proof,
            Segments: segmentItems,
            ExpectedCacheableTokens: expectedCacheTokens,
            ActualCachedTokens: actualCachedTokens,
            CacheVerdict: verdict,
            CacheVerdictDetail: detail,
            IsCacheHit: isHit,
            PhaseId: phaseId,
            PhaseName: phaseName
        );

        return new ComposedPrompt(
            SystemInstruction: l0Content,
            UserContent: fullUserContent,
            Messages: messages,
            OutputSpec: tail.OutputSpec,
            Proof: proof,
            Composition: composition
        );
    }

    public static (string Verdict, string Detail, bool IsHit) EvaluateCacheVerdict(
        string currentSessionHash,
        int expectedCacheTokens,
        int actualCachedTokens,
        bool isResponseReceived = false,
        IPrefixHashTracker? tracker = null)
    {
        if (actualCachedTokens > 0)
        {
            tracker?.CommitSessionPrefixHash(currentSessionHash);

            double hitRate = expectedCacheTokens > 0
                ? Math.Min(100.0, Math.Round((actualCachedTokens / (double)expectedCacheTokens) * 100.0, 1))
                : 100.0;

            return (
                "✓ ACTIVE CACHE HIT",
                $"{actualCachedTokens:N0} tokens matched by provider cache ({hitRate}% match rate).",
                true
            );
        }

        if (expectedCacheTokens < 1024)
        {
            return (
                "⚠ BELOW PROVIDER CACHE THRESHOLD",
                $"Prefix size is ~{expectedCacheTokens:N0} tokens (Providers require minimum 1,024 tokens to cache).",
                false
            );
        }

        bool isFirstTimeSeeingHash = tracker == null || !tracker.HasCommitted(currentSessionHash);

        if (isFirstTimeSeeingHash)
        {
            return (
                "ℹ CACHE WARMING (Initial Prefill)",
                "Prefix hash sent for the first time. Provider cache is prefilled for subsequent requests.",
                false
            );
        }

        if (!isResponseReceived)
        {
            return (
                "ℹ PREFIX WARMED (Awaiting Response)",
                "Prefix hash matches previous completed request. Awaiting provider cached token verification.",
                false
            );
        }

        return (
            "⚠ CACHE MISS / EVICTED",
            "Provider cache TTL expired, server evicted the prefix, or model server warming up.",
            false
        );
    }

    private static string Normalize(string input)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;
        return input.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
    }
}
