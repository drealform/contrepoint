using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Core.Llm;

public interface ILlmClient
{
    string ProviderId { get; }
    string DefaultModel { get; }

    /// <summary>The usage limits this client's provider last reported in its response headers; null when it reports none.</summary>
    ProviderUsageLimits? LatestUsageLimits => null;

    /// <summary>Whether this client puts the tool definitions in <paramref name="request"/>'s payload (the prompts log writes them out).</summary>
    bool SendsTools(LlmRequest request) => request.UseToolCall;

    Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default);

    IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, CancellationToken ct = default);

    async IAsyncEnumerable<LlmStreamChunk> GenerateStreamWithUsageAsync(
        LlmRequest request,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var text in GenerateStreamAsync(request, ct).WithCancellation(ct))
        {
            yield return new LlmStreamChunk(text);
        }
    }
}