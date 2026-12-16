using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Llm.Transport;

namespace WonderBuild.Core.Orchestration.Pipelines.Phases;

public sealed record StageAttemptPackage(
    ILlmClient Client,
    ModelProviderConfig Profile,
    TransportAttemptResult Result,
    bool IsFallback
) : IStructuredPayload;

public sealed class StageFailoverExecutor
{
    private readonly LlmServiceFactory _factory;
    private readonly ModelProviderConfig _initialProfile;
    private readonly IReadOnlyList<ModelProviderConfig> _profiles;

    /// <param name="profiles">The run's profiles, where fallbacks are looked up.</param>
    public StageFailoverExecutor(LlmServiceFactory factory, ModelProviderConfig initialProfile, IReadOnlyList<ModelProviderConfig> profiles)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _initialProfile = initialProfile ?? throw new ArgumentNullException(nameof(initialProfile));
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
    }

    private static string GetTimestamp() => DateTime.Now.ToString("HH:mm:ss.fff");

    /// <summary>Sends the prompt-cache warm-up (<see cref="RunContextWarmUp"/>) on the stage's own profile, never its fallback.</summary>
    public System.Threading.Tasks.Task WarmAsync(LlmRequest request, CancellationToken ct)
    {
        var client = _factory.CreateClientForProfile(_initialProfile);
        return client == null ? System.Threading.Tasks.Task.CompletedTask : RunContextWarmUp.SendAsync(client, _initialProfile, request, ct);
    }

    public IAsyncEnumerable<PromptExecutionProgress> ExecuteStageWithFailoverAsync(
        string stageName,
        string systemPrompt,
        string userPayload,
        StructuredOutputSpec? output,
        string? reasoningEffort,
        string? cachedContentName,
        CancellationToken ct)
    {
        var messages = new List<LlmChatMessage>(2)
        {
            new(LlmRole.System, systemPrompt),
            new(LlmRole.User, userPayload)
        };

        return ExecuteStageWithFailoverAsync(
            stageName,
            messages,
            output,
            reasoningEffort,
            cachedContentName,
            ct);
    }

    /// <param name="keepChat">
    /// Asks the gateway to keep each attempt's proxy chat; only a profile with
    /// <see cref="ModelProviderConfig.KeepProxyChats"/> sends it. The package's result carries the handle.
    /// </param>
    /// <param name="phaseName">Names each attempt's call in telemetry; null names it after the output schema.</param>
    /// <param name="phaseId">Each attempt's <see cref="WonderBuild.Core.Telemetry.LlmDispatchTelemetry.PhaseId"/>.</param>
    public async IAsyncEnumerable<PromptExecutionProgress> ExecuteStageWithFailoverAsync(
        string stageName,
        IReadOnlyList<LlmChatMessage> messages,
        StructuredOutputSpec? output,
        string? reasoningEffort,
        string? cachedContentName,
        [EnumeratorCancellation] CancellationToken ct,
        bool keepChat = false,
        string? phaseName = null,
        string? phaseId = null)
    {
        var currentProfile = _initialProfile;
        var currentClient = _factory.CreateClientForProfile(currentProfile)
            ?? throw new InvalidOperationException($"Could not initialize client for profile '{currentProfile.ProfileName}'.");

        var (primarySucceeded, stageResult) = (false, default(TransportAttemptResult));
        int maxRetries = Math.Max(1, currentProfile.MaxErrorRetriesBeforeFallback);

        for (int attempt = 1; attempt <= maxRetries; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            yield return new PromptExecutionProgress(
                string.Empty,
                $"{stageName}: Contacting {currentProfile.ProfileName} ({attempt}/{maxRetries})...",
                false,
                currentProfile.ProfileName,
                LogMessage: $"[{GetTimestamp()}] [{stageName}] Connecting to {currentProfile.ProfileName} at {LlmServiceFactory.ResolveEndpoint(currentProfile)} (Attempt {attempt}/{maxRetries})...");

            stageResult = await PromptExecutionEngine.RunSingleTransportAttemptAsync(
                currentClient,
                currentProfile,
                messages,
                isFallback: false,
                reasoningEffort: reasoningEffort,
                output: output,
                cachedContentName: cachedContentName,
                ct: ct,
                keepChat: keepChat,
                phaseName: phaseName,
                phaseId: phaseId);

            while (await stageResult.ProgressReader.WaitToReadAsync(ct))
            {
                while (stageResult.ProgressReader.TryRead(out var chunk))
                {
                    yield return chunk;
                }
            }

            if (stageResult.Succeeded && stageResult.LastError == null)
            {
                primarySucceeded = true;
                break;
            }

            if (stageResult.LastError != null)
            {
                WonderBuild.Core.Telemetry.SystemHealthTelemetryStore.Instance.RecordErrorRetry(
                    currentProfile.ProfileName,
                    currentProfile.ModelName,
                    stageName,
                    attempt,
                    maxRetries,
                    stageResult.LastError.Message);

                yield return new PromptExecutionProgress(
                    string.Empty,
                    $"Attempt {attempt} failed: {stageResult.LastError.Message}",
                    false,
                    currentProfile.ProfileName,
                    LogMessage: $"[{GetTimestamp()}] [{stageName} WARN] Attempt {attempt}/{maxRetries} failed: {stageResult.LastError.Message}");

                // A stalled profile is likely to stall again: with a fallback, switch now instead of waiting it out once more.
                if (stageResult.LastError is LlmStallTimeoutException && ResolveFallbackProfile(currentProfile) != null)
                {
                    break;
                }
            }

            if (attempt < maxRetries)
            {
                await Task.Delay(1500 * attempt, ct);
            }
        }

        if (!primarySucceeded)
        {
            var fallbackProfile = ResolveFallbackProfile(currentProfile);
            if (fallbackProfile != null && _factory.CreateClientForProfile(fallbackProfile) is { } fallbackClient)
            {
                currentProfile = fallbackProfile;
                currentClient = fallbackClient;

                WonderBuild.Core.Telemetry.SystemHealthTelemetryStore.Instance.RecordStageFailover(_initialProfile.ProfileName, currentProfile.ProfileName, stageName);

                yield return new PromptExecutionProgress(
                    string.Empty,
                    $"Primary exhausted. Switching to fallback '{currentProfile.ProfileName}'...",
                    true,
                    currentProfile.ProfileName,
                    LogMessage: $"[{GetTimestamp()}] [{stageName} FALLBACK] Primary exhausted. Switching to fallback '{currentProfile.ProfileName}' ({currentProfile.ModelName}) at {LlmServiceFactory.ResolveEndpoint(currentProfile)}...");

                stageResult = await PromptExecutionEngine.RunSingleTransportAttemptAsync(
                    currentClient,
                    currentProfile,
                    messages,
                    isFallback: true,
                    reasoningEffort: reasoningEffort,
                    output: output,
                    cachedContentName: cachedContentName,
                    ct: ct,
                    keepChat: keepChat,
                    phaseName: phaseName,
                    phaseId: phaseId);

                while (await stageResult.ProgressReader.WaitToReadAsync(ct))
                {
                    while (stageResult.ProgressReader.TryRead(out var chunk))
                    {
                        yield return chunk;
                    }
                }
            }
        }

        if (stageResult == null || !stageResult.Succeeded || stageResult.LastError != null)
        {
            if (stageResult?.LastError != null && currentProfile != _initialProfile)
            {
                WonderBuild.Core.Telemetry.SystemHealthTelemetryStore.Instance.RecordErrorRetry(
                    currentProfile.ProfileName,
                    currentProfile.ModelName,
                    $"{stageName} (Fallback)",
                    1,
                    1,
                    stageResult.LastError.Message);
            }

            var errMsg = stageResult?.LastError?.Message ?? $"Failed to obtain {stageName} output from configured profiles.";
            yield return new PromptExecutionProgress(
                string.Empty,
                $"Error: {stageName} failed: {errMsg}",
                LogMessage: $"[{GetTimestamp()}] [{stageName} ERROR] {errMsg}");
            yield break;
        }

        yield return new PromptExecutionProgress(
            string.Empty,
            StructuredPayload: new StageAttemptPackage(currentClient, currentProfile, stageResult, currentProfile != _initialProfile));
    }

    private ModelProviderConfig? ResolveFallbackProfile(ModelProviderConfig currentProfile)
    {
        var fallbackName = currentProfile.FallbackProfileName;
        if (string.IsNullOrWhiteSpace(fallbackName) || fallbackName.StartsWith('[')) return null;

        return _profiles.FirstOrDefault(p =>
            string.Equals(p.ProfileName, fallbackName, StringComparison.OrdinalIgnoreCase));
    }
}
