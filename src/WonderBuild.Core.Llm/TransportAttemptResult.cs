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
