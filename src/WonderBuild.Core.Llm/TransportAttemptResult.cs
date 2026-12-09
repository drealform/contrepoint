using System;
using System.Text;
using System.Threading.Channels;

namespace WonderBuild.Core.Llm;

/// <summary>
/// Encapsulates the execution result and streaming channel of a single network transport attempt.
/// </summary>
public sealed class TransportAttemptResult
{
    public bool Succeeded { get; internal set; }
    public Exception? LastError { get; internal set; }

    /// <summary>The kept proxy chat's handle (wbchat-...) of a call that kept or continued one; set when it succeeded.</summary>
    public string? ChatHandle { get; internal set; }

    /// <summary>
    /// Why the model stopped, in the provider's own word (max_tokens, length, stop...); null when the provider gave
    /// none. Set once the call has ended, whether or not it succeeded.
    /// </summary>
    public string? StopReason { get; internal set; }

    /// <summary>The model stopped at its output limit: the answer is cut off (and structured output is incomplete).</summary>
    public bool CutAtOutputLimit => Providers.OutputLimitNotice.IsOutputLimit(StopReason);
    public ChannelReader<PromptExecutionProgress> ProgressReader { get; }
    public StringBuilder ContentBuilder { get; }

    public TransportAttemptResult(
        bool succeeded,
        Exception? lastError,
        ChannelReader<PromptExecutionProgress> progressReader,
        StringBuilder contentBuilder)
    {
        Succeeded = succeeded;
        LastError = lastError;
        ProgressReader = progressReader;
        ContentBuilder = contentBuilder;
    }

    public string Content => ContentBuilder.ToString();
}
