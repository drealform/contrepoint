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

    /// <summary>The lock file beside the session database (<c>history.db.lock</c>), held open while the app runs.</summary>
    public static string LockFilePathFor(string dbPath) => dbPath + ".lock";

    /// <summary>
    /// Attempts to acquire the profile's lock file, the IPC instance mutex and exclusive access to the session database.
    /// If another instance is running, returns <c>false</c> with an explanatory conflict reason.
    /// INVARIANT: the lock file is what keeps a second app off the profile on every system. The mutex alone did not on
    /// Linux and macOS: there .NET scopes a Local\ name to the Unix session, and an app VS Code starts (detached) gets a
    /// session of its own, so two apps on one profile never saw each other's mutex. The file lock is the OS's and is
    /// released when the process ends, a crash included; the file itself stays.
    /// </summary>
    public static bool TryAcquire(
        string? dbPath,
        out IBrainInstanceLock? instanceLock,
        out string? conflictReason,
        string? mutexName = null)
    {
        instanceLock = null;
        conflictReason = null;

        // 1. The profile's lock file: exclusive for as long as this app runs.
        FileStream? lockFile = null;
        if (!string.IsNullOrWhiteSpace(dbPath))
        {
            string lockPath = LockFilePathFor(dbPath);
            try
            {
                string? dir = Path.GetDirectoryName(lockPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                lockFile = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, bufferSize: 1);
                lockFile.SetLength(0);
                byte[] pid = System.Text.Encoding.ASCII.GetBytes(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
                lockFile.Write(pid, 0, pid.Length); // who holds it, for a person looking (nothing reads it)
                lockFile.Flush();
            }
            catch (IOException ex) when (IsFileLockedException(ex))
            {
                lockFile?.Dispose();
                conflictReason = $"This profile is in use by another running Contrepoint app (its lock file '{Path.GetFileName(lockPath)}' is held).";
                return false;
            }
            catch (Exception ex)
            {
                // A profile folder that cannot hold the file (read-only, no access) does not stop the app: the mutex and
                // the database probe below still guard it, as before the lock file.
                Serilog.Log.Warning(ex, "[InstanceLock] Could not open the lock file '{Path}'.", lockPath);
                lockFile?.Dispose();
                lockFile = null;
            }
        }

        // 2. Probe & acquire IPC instance Mutex
        Mutex? mutex = null;
        try
        {
            string effectiveMutex = !string.IsNullOrWhiteSpace(mutexName) ? mutexName : InstanceMutexName;
            mutex = new Mutex(initiallyOwned: true, effectiveMutex, out bool mutexCreated);
            if (!mutexCreated)
            {
                mutex.Dispose();
                lockFile?.Dispose();
                conflictReason = "The IPC communication channel is occupied by another running Contrepoint app (Windows or cross-platform).";
                return false;
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[InstanceLock] Mutex acquisition threw: {Message}", ex.Message);
            mutex?.Dispose();
            lockFile?.Dispose();
            conflictReason = "The IPC communication channel is occupied by another running Contrepoint app.";
            return false;
        }

        // 3. Probe Database file lock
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
                lockFile?.Dispose();
                conflictReason = $"The session database at '{Path.GetFileName(dbPath)}' is locked by another running Contrepoint app (Windows or cross-platform).";
                return false;
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "[InstanceLock] Could not probe database file '{Path}'.", dbPath);
            }
        }

        instanceLock = new BrainInstanceLock(mutex, lockFile);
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
        private FileStream? _lockFile;

        public bool IsAcquired => _mutex != null;

        public BrainInstanceLock(Mutex mutex, FileStream? lockFile)
        {
            _mutex = mutex;
            _lockFile = lockFile;
        }

        public void Dispose()
        {
            _lockFile?.Dispose();
            _lockFile = null;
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
