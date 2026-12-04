using System.Collections.Generic;
using System.Threading;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.Orchestration.Pipelines.Phases.Synthesis;

public interface IMutationSynthesisStrategy
{
    IAsyncEnumerable<PromptExecutionProgress> SynthesizeAsync(
        ILlmClient client,
        ModelProviderConfig profile,
        LedgerSnapshot ledger,
        RunSegment runSegment,
        TaskOutlineSchema outline,
        IReadOnlyList<TargetChangeItem> targets,
        string userPrompt,
        IReadOnlyList<PromptAttachment>? attachments,
        bool isFallback,
        string? cachedContentName,
        Dictionary<string, string> snippetLookup,
        string? reasoningEffort,
        CancellationToken ct,
        RunChat? runChat = null,
        string? architecturalScope = null);
}