using System;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Core.Llm.PromptCache;

public sealed record ContextSourceSnapshot(
    string SourceId,
    string Content,
    string Hash,
    int EstimatedTokens
);

public interface IContextSource
{
    string SourceId { get; }
    Task<ContextSourceSnapshot> CaptureAsync(CancellationToken ct = default);
    event Action? Changed;
}