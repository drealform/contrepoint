using System.Threading.Channels;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.Pipelines.Phases.Synthesis;

namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

public sealed class ParallelSynthesisCompletionTests
{
    private sealed class Flag : IDisposable
    {
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public async Task CompleteWhenDone_AWorkerThatThrew_EndsTheStreamWithItsError()
    {
        var channel = Channel.CreateUnbounded<PromptExecutionProgress>();
        var throttle = new Flag();

        await ParallelMutationSynthesisStrategy.CompleteWhenDone(Task.FromException(new InvalidOperationException("worker failed")), channel.Writer, throttle);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await channel.Reader.WaitToReadAsync());
        Assert.Equal("worker failed", error.Message);
        Assert.True(throttle.Disposed);
    }

    [Fact]
    public async Task CompleteWhenDone_WhenAllWorkersSucceeded_EndsTheStreamNormally()
    {
        var channel = Channel.CreateUnbounded<PromptExecutionProgress>();

        await ParallelMutationSynthesisStrategy.CompleteWhenDone(Task.CompletedTask, channel.Writer, new Flag());

        Assert.False(await channel.Reader.WaitToReadAsync());
    }
}
