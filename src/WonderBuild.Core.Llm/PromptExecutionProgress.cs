using System.Collections.Generic;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.Llm;

public record PromptExecutionProgress(
    string ContentSnapshot,
    string? StatusMessage = null,
    bool IsFallback = false,
    string? ActiveProfile = null,
    TokenUsageInfo? Usage = null,
    string? Chunk = null,
    IStructuredPayload? StructuredPayload = null,
    string? LogMessage = null,
    bool IsReasoningChunk = false,
    IReadOnlyList<string>? HydrationFiles = null,

    // A proxy chat the gateway kept for the call that just succeeded (docs/ask-context-modes.md, Continue chat).
    KeptChatHandle? KeptChat = null,

    // The provider replaced the streamed answer: ContentSnapshot is the answer, and text built from earlier chunks is not.
    bool ReplacesContent = false,

    // The change baselines of the run's target files, sent once with the finished change set.
    IReadOnlyList<FileBaseline>? FileBaselines = null,
    // The model stopped at its output limit, so the answer of the call that just finished is cut off. Set on the
    // call's final progress (TransportAttemptResult.StopReason holds the provider's own word).
    bool CutAtOutputLimit = false
);
