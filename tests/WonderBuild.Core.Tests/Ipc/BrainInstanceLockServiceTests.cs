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
            foreach (string file in new[] { DbPath, BrainInstanceLockService.LockFilePathFor(DbPath) })
            {
                if (File.Exists(file))
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }
    }

    /// <summary>
    /// Two apps on one profile whose mutexes do not see each other, as on Linux and macOS, where a Local\ mutex is scoped
    /// to the Unix session and each app VS Code starts gets its own: the profile's lock file still keeps the second out.
    /// </summary>
    [Fact]
    public void TryAcquire_SameProfile_WithMutexesThatDoNotMeet_FailsOnTheLockFile()
    {
        using var env = new LockEnvironment();
        Assert.True(BrainInstanceLockService.TryAcquire(env.DbPath, out var firstLock, out _, env.MutexName));
        try
        {
            bool second = BrainInstanceLockService.TryAcquire(env.DbPath, out var secondLock, out var conflict, $"other_session_{Guid.NewGuid():N}");

            Assert.False(second);
            Assert.Null(secondLock);
            Assert.Contains("lock file", conflict);
            Assert.True(File.Exists(BrainInstanceLockService.LockFilePathFor(env.DbPath)));
        }
        finally
        {
            firstLock!.Dispose();
        }

        // Released with the app: the next one (another session's mutex again) gets the profile.
        Assert.True(BrainInstanceLockService.TryAcquire(env.DbPath, out var thirdLock, out _, $"other_session_{Guid.NewGuid():N}"));
        thirdLock!.Dispose();
    }

    [Fact]
    public void TryAcquire_AConflictOnTheMutex_LeavesTheLockFileFree()
    {
        using var env = new LockEnvironment();
        // Another app holds only the mutex (an older version without the lock file, on Windows).
        using var held = new Mutex(initiallyOwned: true, env.MutexName, out bool created);
        Assert.True(created);

        Assert.False(BrainInstanceLockService.TryAcquire(env.DbPath, out _, out _, env.MutexName));

        // The refused attempt let go of the lock file it had taken.
        using var probe = new FileStream(BrainInstanceLockService.LockFilePathFor(env.DbPath), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        held.ReleaseMutex();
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
