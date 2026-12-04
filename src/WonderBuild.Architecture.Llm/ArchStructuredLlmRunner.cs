using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Orchestration;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Core.Prompts;
using WonderBuild.Core.Telemetry;

namespace WonderBuild.Architecture.Llm;

/// <summary>
/// Shared structured-output JSON transport, token estimation, and retry/usage loop for Architecture LLM services
/// (<see cref="ArchLevel1ExtractionService"/> and <see cref="ArchSubsystemRefineService"/>).
/// </summary>
internal static class ArchStructuredLlmRunner
{
    public static readonly JsonSerializerOptions DraftJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver()
    };

    public static StructuredOutputSpec CreateOutputSpec<TSchema>(IPromptCatalog prompts, string outputName)
    {
        ArgumentNullException.ThrowIfNull(prompts);
        return new StructuredOutputSpec(
            typeof(TSchema), ModelSchemaFactory.Create(typeof(TSchema), prompts), outputName, string.Empty)
        {
            Prompts = new StructuredOutputPrompts(
                prompts.Format(PromptIds.SystemOutputTool, ("tool_name", outputName)),
                prompts.Get(PromptIds.SystemOutputJson),
                prompts.Get(PromptIds.SystemOutputJsonEscaping))
        };
    }

    public static ModelProviderConfig AsJsonReplyProfile(ModelProviderConfig profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return profile.SupportsForcedToolChoice ? profile with { SupportsForcedToolChoice = false } : profile;
    }

    public static int EstimateSentTokens(
        IReadOnlyList<LlmChatMessage> messages,
        StructuredOutputSpec output,
        ModelProviderConfig? profile,
        string? reasoningEffort)
    {
        if (profile == null)
        {
            return TokenEstimator.EstimateTokens(StructuredOutputInstructions.Apply(
                messages, StructuredOutputInstructions.BuildJsonInstruction(output, includeEscapingDirective: true)));
        }

        return TokenEstimator.EstimateTokens(
            StructuredOutputInstructions.AsSent(messages, AsJsonReplyProfile(profile), output, reasoningEffort));
    }

    public static ArchExtractionTransport CreateDefaultTransport(LlmServiceFactory factory) =>
        async (profile, reasoningEffort, messages, output, ct) =>
        {
            var client = factory.CreateClientForProfile(profile)
                ?? throw new InvalidOperationException($"Could not initialize LLM client for profile '{profile.ProfileName}'.");

            var attempt = await PromptExecutionEngine.RunSingleTransportAttemptAsync(
                client,
                profile,
                messages,
                isFallback: false,
                reasoningEffort,
                output: output,
                ct: ct,
                phaseName: LlmDispatchPhases.ArchitectureExtraction).ConfigureAwait(false);

            TokenUsageInfo? usage = null;
            await foreach (var progress in attempt.ProgressReader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
            {
                if (progress.Usage != null) usage = progress.Usage;
            }

            ct.ThrowIfCancellationRequested();
            if (!attempt.Succeeded)
            {
                throw attempt.LastError ?? new InvalidOperationException("Architecture extraction request failed.");
            }

            return (attempt.Content, usage);
        };

    public static async Task<(TDraft Draft, TokenUsageInfo? Usage)> ExecuteAsync<TDraft>(
        ArchExtractionTransport transport,
        ModelProviderConfig profile,
        string? reasoningEffort,
        string userPrompt,
        Func<string, IReadOnlyList<LlmChatMessage>> buildMessages,
        Func<string, string> formatRetrySuffix,
        StructuredOutputSpec output,
        Func<string?, (TDraft? Draft, string? Error)> parse,
        int maxAttempts,
        string operationLabel,
        CancellationToken ct)
        where TDraft : class
    {
        TokenUsageInfo? usage = null;
        string? retryError = null;

        for (int attempt = 1; ; attempt++)
        {
            string prompt = retryError == null ? userPrompt : userPrompt + formatRetrySuffix(retryError);
            var (rawAnswer, attemptUsage) = await transport(
                AsJsonReplyProfile(profile), reasoningEffort, buildMessages(prompt), output, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            usage = WorkspaceDiscoveryPhase.SumUsage(usage, attemptUsage);

            var (draft, error) = parse(rawAnswer);
            if (draft != null) return (draft, usage);
            if (attempt >= maxAttempts)
            {
                throw new InvalidOperationException($"{operationLabel} answer rejected after {maxAttempts} attempts: {error}");
            }

            Serilog.Log.Warning(
                "[ARCH] {Operation} answer rejected on attempt {Attempt}/{Max} ({Profile}): {Error} Re-dispatching.",
                operationLabel, attempt, maxAttempts, profile.ProfileName, error);
            retryError = error;
        }
    }
}
