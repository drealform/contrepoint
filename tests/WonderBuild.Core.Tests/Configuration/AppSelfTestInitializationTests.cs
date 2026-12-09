using WonderBuild.Core.Configuration;

namespace WonderBuild.Core.Tests.Configuration;

/// <summary>--self-test: the main view model's startup step is awaited and its outcome reported.</summary>
public sealed class AppSelfTestInitializationTests
{
    private static readonly TimeSpan Generous = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task NullTask_SaysItDidNotStart()
    {
        var message = await AppSelfTest.CheckInitializationAsync(null, Generous);
        Assert.NotNull(message);
        Assert.Contains("did not start", message);
    }

    [Fact]
    public async Task CompletedWithNull_ReturnsNull()
    {
        var message = await AppSelfTest.CheckInitializationAsync(Task.FromResult<Exception?>(null), Generous);
        Assert.Null(message);
    }

    [Fact]
    public async Task CompletedWithException_ReportsItsMessage()
    {
        var message = await AppSelfTest.CheckInitializationAsync(
            Task.FromResult<Exception?>(new InvalidOperationException("history is corrupt")), Generous);
        Assert.NotNull(message);
        Assert.Contains("history is corrupt", message);
    }

    [Fact]
    public async Task NeverCompletes_ReportsItDidNotFinish()
    {
        var never = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var message = await AppSelfTest.CheckInitializationAsync(never.Task, TimeSpan.FromMilliseconds(50));
        Assert.NotNull(message);
        Assert.Contains("did not finish", message);
    }

    [Fact]
    public async Task CancelledWhileWaiting_Throws()
    {
        var never = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = new CancellationTokenSource();
        var wait = AppSelfTest.CheckInitializationAsync(never.Task, Generous, cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
    }
}
