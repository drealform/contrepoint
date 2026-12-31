namespace WonderBuild.Presentation.Tests;

/// <summary>Waits for a positive condition that an async continuation makes true, instead of sleeping a fixed time.</summary>
internal static class Eventually
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Polls <paramref name="condition"/> until it holds; throws <see cref="TimeoutException"/> if it never does.</summary>
    public static Task WaitAsync(Func<bool> condition, TimeSpan? timeout = null) =>
        WaitAsync(() => Task.FromResult(condition()), timeout);

    /// <summary>Polls an async <paramref name="condition"/> until it holds; throws <see cref="TimeoutException"/> if it never does.</summary>
    public static async Task WaitAsync(Func<Task<bool>> condition, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? DefaultTimeout);
        while (!await condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("Condition was not met within the timeout.");
            }

            await Task.Delay(5);
        }
    }
}
