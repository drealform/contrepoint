using System;
using System.IO;
using System.Threading;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Core.Ipc;

public enum InstanceConflictChoice
{
    Retry,
    Exit
}

/// <summary>
/// Represents an acquired exclusive system-wide lock for the running Brain instance.
/// Releases the underlying OS synchronization objects upon disposal.
/// </summary>
public interface IBrainInstanceLock : IDisposable
{
    bool IsAcquired { get; }
}

/// <summary>
/// Service that probes and acquires shared single-instance resources (database and IPC channels),
/// detecting whether another instance of WonderBuild Brain (WPF or Godot) is currently running.
/// </summary>
public static class BrainInstanceLockService
{
    public const string InstanceMutexName = BrainLaunchOptions.DefaultInstanceMutexName;

    public static string GetDefaultDatabasePath()
    {
        var settingsMgr = UserSettingsManager.Instance;
        var settings = settingsMgr.Current;
        return !string.IsNullOrWhiteSpace(settings.HistoryDatabasePath)
            ? settings.HistoryDatabasePath
            : Path.Combine(settingsMgr.AppFolder, "history.db");
    }

    /// <summary>
    /// Attempts to acquire both the IPC instance mutex and exclusive access to the session database.
    /// If another instance is running, returns <c>false</c> with an explanatory conflict reason.
    /// </summary>
    public static bool TryAcquire(
        string? dbPath,
        out IBrainInstanceLock? instanceLock,
        out string? conflictReason,
        string? mutexName = null)
    {
        instanceLock = null;
        conflictReason = null;

        // 1. Probe & acquire IPC instance Mutex
        Mutex? mutex = null;
        try
        {
            string effectiveMutex = !string.IsNullOrWhiteSpace(mutexName) ? mutexName : InstanceMutexName;
            mutex = new Mutex(initiallyOwned: true, effectiveMutex, out bool mutexCreated);
            if (!mutexCreated)
            {
                mutex.Dispose();
                conflictReason = "The IPC communication channel is occupied by another running Contrepoint app (Windows or cross-platform).";
                return false;
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[InstanceLock] Mutex acquisition threw: {Message}", ex.Message);
            mutex?.Dispose();
            conflictReason = "The IPC communication channel is occupied by another running Contrepoint app.";
            return false;
        }

        // 2. Probe Database file lock
        if (!string.IsNullOrWhiteSpace(dbPath))
        {
            try
            {
                string? dir = Path.GetDirectoryName(dbPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                if (File.Exists(dbPath))
                {
                    // If another process holds the DB open, requesting FileShare.None triggers an immediate sharing violation
                    using var stream = new FileStream(dbPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                }
            }
            catch (IOException ex) when (IsFileLockedException(ex))
            {
                try
                {
                    mutex.ReleaseMutex();
                }
                catch { }
                mutex.Dispose();
                conflictReason = $"The session database at '{Path.GetFileName(dbPath)}' is locked by another running Contrepoint app (Windows or cross-platform).";
                return false;
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "[InstanceLock] Could not probe database file '{Path}'.", dbPath);
            }
        }

        instanceLock = new BrainInstanceLock(mutex);
        return true;
    }

    public static bool IsFileLockedException(IOException ex)
    {
        // 0x80070020 = ERROR_SHARING_VIOLATION, 0x80070021 = ERROR_LOCK_VIOLATION
        return ex.HResult == unchecked((int)0x80070020) ||
               ex.HResult == unchecked((int)0x80070021) ||
               ex.Message.Contains("used by another process", StringComparison.OrdinalIgnoreCase) ||
               ex.Message.Contains("lock", StringComparison.OrdinalIgnoreCase);
    }

    private sealed class BrainInstanceLock : IBrainInstanceLock
    {
        private Mutex? _mutex;

        public bool IsAcquired => _mutex != null;

        public BrainInstanceLock(Mutex mutex)
        {
            _mutex = mutex;
        }

        public void Dispose()
        {
            if (_mutex != null)
            {
                try
                {
                    _mutex.ReleaseMutex();
                }
                catch { }
                _mutex.Dispose();
                _mutex = null;
            }
        }
    }
}
