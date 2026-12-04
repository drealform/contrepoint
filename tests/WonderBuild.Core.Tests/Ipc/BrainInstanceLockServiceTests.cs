using WonderBuild.Core.Ipc;

namespace WonderBuild.Core.Tests.Ipc;

public class BrainInstanceLockServiceTests
{
    /// <summary>A unique database path and mutex name per test; the database file is removed on dispose.</summary>
    private sealed class LockEnvironment : IDisposable
    {
        public string DbPath { get; } = Path.Combine(Path.GetTempPath(), $"test_lock_{Guid.NewGuid():N}.db");
        public string MutexName { get; } = $"test_mutex_{Guid.NewGuid():N}";

        public void Dispose()
        {
            if (File.Exists(DbPath))
            {
                try { File.Delete(DbPath); } catch { }
            }
        }
    }

    [Fact]
    public void TryAcquire_WhenAlreadyAcquired_FailsWithConflictReason()
    {
        using var env = new LockEnvironment();
        bool firstAcquired = BrainInstanceLockService.TryAcquire(env.DbPath, out var firstLock, out var firstConflict, env.MutexName);
        Assert.True(firstAcquired);
        Assert.NotNull(firstLock);

        try
        {
            bool secondAcquired = BrainInstanceLockService.TryAcquire(env.DbPath, out var secondLock, out var secondConflict, env.MutexName);

            Assert.False(secondAcquired);
            Assert.Null(secondLock);
            Assert.False(string.IsNullOrWhiteSpace(secondConflict));
        }
        finally
        {
            firstLock.Dispose();
        }
    }

    [Fact]
    public void TryAcquire_WhenFirstInstanceDisposed_AllowsSecondInstanceToAcquire()
    {
        using var env = new LockEnvironment();
        bool firstAcquired = BrainInstanceLockService.TryAcquire(env.DbPath, out var firstLock, out _, env.MutexName);
        Assert.True(firstAcquired);
        Assert.NotNull(firstLock);

        // Dispose first lock (simulates other instance closing)
        firstLock.Dispose();

        bool secondAcquired = BrainInstanceLockService.TryAcquire(env.DbPath, out var secondLock, out var secondConflict, env.MutexName);

        Assert.True(secondAcquired);
        Assert.NotNull(secondLock);
        Assert.Null(secondConflict);

        secondLock.Dispose();
    }

    [Fact]
    public void TryAcquire_WhenDatabaseFileLockedByAnotherProcess_FailsWithDatabaseConflictReason()
    {
        using var env = new LockEnvironment();
        File.WriteAllText(env.DbPath, "mock-database-content");

        // Simulate another process locking the database file exclusively
        using var fileLock = new FileStream(env.DbPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        bool acquired = BrainInstanceLockService.TryAcquire(env.DbPath, out var instanceLock, out var conflictReason, env.MutexName);

        Assert.False(acquired);
        Assert.Null(instanceLock);
        Assert.False(string.IsNullOrWhiteSpace(conflictReason));
    }

    [Theory]
    [InlineData("Sharing violation", unchecked((int)0x80070020), true)]
    [InlineData("Lock violation", unchecked((int)0x80070021), true)]
    [InlineData("The process cannot access the file because it is being used by another process.", null, true)]
    [InlineData("Disk full", null, false)]
    public void IsFileLockedException_DetectsLockedFile(string message, int? hResult, bool expected)
    {
        var ex = hResult is { } hr ? new IOException(message, hr) : new IOException(message);

        Assert.Equal(expected, BrainInstanceLockService.IsFileLockedException(ex));
    }
}
