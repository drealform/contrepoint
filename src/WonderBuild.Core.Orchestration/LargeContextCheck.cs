using System;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;

namespace WonderBuild.Core.Orchestration;

/// <summary>Asks whether a run goes on with a context of <paramref name="tokens"/> (an estimate); false stops it.</summary>
public delegate Task<bool> LargeContextPolicy(int tokens, CancellationToken ct);

/// <summary>
/// The question before a very large context is sent: once a run's files are loaded, so everything is counted (knowledge
/// files, outline, files, documents, journal). It comes before the main call of a run (a task's design, a plan, an Ask's
/// answer); files loaded later in the run are not counted. How often it is asked is the policy's choice.
/// </summary>
internal static class LargeContextCheck
{
    /// <summary>A context above this many tokens is asked about.</summary>
    public const int AskAboveTokens = 150_000;

    /// <summary>The progress that ends the run when the user does not go on; null to go on.</summary>
    public static async Task<PromptExecutionProgress?> StopAsync(
        LargeContextPolicy? policy, LedgerSnapshot ledger, RunSegment run, string userPrompt, CancellationToken ct)
    {
        if (policy == null) return null;

        int tokens = TokenEstimator.EstimateTokens(ledger.L0_SystemInstruction) + TokenEstimator.EstimateTokens(ledger.L1_WorkspaceKnowledge)
            + TokenEstimator.EstimateTokens(run.R0_BaseContext ?? string.Empty) + TokenEstimator.EstimateTokens(run.R1_ReboundContext ?? string.Empty)
            + TokenEstimator.EstimateTokens(run.H0_ConversationJournal ?? string.Empty) + TokenEstimator.EstimateTokens(userPrompt);
        if (tokens <= AskAboveTokens || await policy(tokens, ct)) return null;

        ct.ThrowIfCancellationRequested();
        return new PromptExecutionProgress(
            string.Empty,
            StatusMessage: $"{PromptExecutionEngine.CancelledBeforeStartPrefix} the context was too large ({tokens:N0} tokens).",
            LogMessage: $"[{DateTime.Now:HH:mm:ss.fff}] [WARN] Cancelled by user: the context is about {tokens:N0} tokens (asked above {AskAboveTokens:N0}).");
    }
}
