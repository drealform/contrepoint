using System;
using System.ClientModel.Primitives;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace WonderBuild.Core.Llm.Providers;

/// <summary>
/// Keeps the usage limits the provider reported in the headers of its latest response (see
/// <see cref="ProviderUsageLimits"/>). A response without them leaves the last reading in place.
/// </summary>
public sealed class ProviderUsageLimitsPolicy : PipelinePolicy
{
    private volatile ProviderUsageLimits? _latest;

    public ProviderUsageLimits? Latest => _latest;

    public override void Process(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        ProcessNext(message, pipeline, currentIndex);
        Capture(message);
    }

    public override async ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        await ProcessNextAsync(message, pipeline, currentIndex).ConfigureAwait(false);
        Capture(message);
    }

    private void Capture(PipelineMessage message)
    {
        var headers = message.Response?.Headers;
        if (headers == null) return;

        var limits = ProviderUsageLimits.FromHeaders(
            name => headers.TryGetValue(name, out string? value) ? value : null,
            DateTime.UtcNow);
        if (limits != null) _latest = limits;
    }
}
