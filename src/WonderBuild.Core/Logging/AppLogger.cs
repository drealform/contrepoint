using System;
using System.IO;
using System.Threading;
using Serilog;
using Serilog.Events;

namespace WonderBuild.Core.Logging;

public static class AppLogger
{
    private static readonly string LogDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Contrepoint",
        "Logs"
    );

    private static string? _overrideLogPath;
    private static ILogger? _promptLogger;

    public static string? OverrideLogPath
    {
        get => _overrideLogPath;
        set => _overrideLogPath = value;
    }

    public static string LogPath => _overrideLogPath ?? LogDirectory;

    /// <summary>Debug lines (IPC payloads, first-chance exceptions) are written in Debug builds only.</summary>
    public static LogEventLevel MinimumLevel =>
#if DEBUG
        LogEventLevel.Debug;
#else
        LogEventLevel.Information;
#endif

    // Both logs hold prompts, code and answers: a day's file rolls into parts at the size cap, and parts and days go once
    // they are older than the time limit (or past the count, which also covers a day split into many parts).
    private static readonly TimeSpan RetainedFileTimeLimit = TimeSpan.FromDays(14);
    private const int RetainedFileCountLimit = 31;
    private const long FileSizeLimitBytes = 50L * 1024 * 1024;

    public static ILogger PromptLogger
    {
        get => _promptLogger ?? Log.Logger;
        internal set => _promptLogger = value;
    }

    private static readonly object SelfLogGate = new();

    /// <summary>The size past which serilog-errors.txt rolls over to serilog-errors.prev.txt.</summary>
    internal const long SelfLogMaxBytes = 5L * 1024 * 1024;

    public static void Initialize()
    {
        var baseDir = LogPath;
        Directory.CreateDirectory(baseDir);

        // Serilog's own failures (a sink that cannot open, lock or write its file, a worker that stops) are otherwise
        // silent: the log just ends. They go to serilog-errors.txt beside the logs, with the process id, so a stopped
        // log says why.
        string selfLogFile = Path.Combine(baseDir, "serilog-errors.txt");
        Serilog.Debugging.SelfLog.Enable(message =>
        {
            try
            {
                lock (SelfLogGate)
                {
                    // Capped: past SelfLogMaxBytes the file becomes serilog-errors.prev.txt (replacing the older one) and
                    // starts over, so an error storm keeps the newest lines and never fills the disk.
                    var info = new FileInfo(selfLogFile);
                    if (info.Exists && info.Length > SelfLogMaxBytes)
                    {
                        // Another instance rolled it over first, or a viewer holds the .prev file open: the entry is
                        // still written (the file stays over the cap until the next roll succeeds).
                        try
                        {
                            File.Move(selfLogFile, Path.ChangeExtension(selfLogFile, ".prev.txt"), overwrite: true);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                        }
                    }
                    AppendShared(selfLogFile,$"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [pid {Environment.ProcessId}] {message}{Environment.NewLine}");
                }
            }
            catch
            {
                // Nowhere left to report to.
            }
        });

        // INVARIANT: file writes run on the async sink's worker thread, never on the caller's (often the UI) thread.
        // Shutdown() flushes the queue; with blockWhenFull a burst beyond the buffer waits instead of dropping lines.
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Is(MinimumLevel)
            .WriteTo.Async(sink => sink.File(
                path: Path.Combine(baseDir, "brain-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: RetainedFileCountLimit,
                retainedFileTimeLimit: RetainedFileTimeLimit,
                fileSizeLimitBytes: FileSizeLimitBytes,
                rollOnFileSizeLimit: true,
                shared: true,
                flushToDiskInterval: TimeSpan.FromSeconds(1),
                outputTemplate: "[{Timestamp:yyyy-MM-dd HH:mm:ss.fff}] [{Level:u3}] {Message:lj}{NewLine}{Exception}"),
                blockWhenFull: true)
            .CreateLogger();

        if (_promptLogger is IDisposable oldPromptLogger)
        {
            oldPromptLogger.Dispose();
        }

        // The prompts log keeps every level: it is the record of prompts and full answers.
        _promptLogger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .WriteTo.Async(sink => sink.File(
                path: Path.Combine(baseDir, "prompts-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: RetainedFileCountLimit,
                retainedFileTimeLimit: RetainedFileTimeLimit,
                fileSizeLimitBytes: FileSizeLimitBytes,
                rollOnFileSizeLimit: true,
                shared: true,
                flushToDiskInterval: TimeSpan.FromSeconds(1),
                outputTemplate: "[{Timestamp:yyyy-MM-dd HH:mm:ss.fff}] {Message:lj}{NewLine}{Exception}"),
                blockWhenFull: true)
            .CreateLogger();

        Log.Information("=== {AppInfo} ===", BuildInfo.GetDisplayString("Contrepoint"));
        Log.Information("Runtime: {Runtime}", BuildInfo.GetRuntimeString());
        Log.Information("Contrepoint Logger initialized at: {LogDir}", baseDir);
        PromptLogger.Information("=== Contrepoint Prompts & Full Answers Logger Initialized at: {PromptLogDir} ===", baseDir);
    }

    public static void Shutdown()
    {
        Log.Information("Contrepoint Logger shutting down.");
        if (_promptLogger is IDisposable disp)
        {
            disp.Dispose();
            _promptLogger = null;
        }
        Log.CloseAndFlush();
        // Serilog's own failures go nowhere once the logs are closed (a test's temporary folder may be gone).
        Serilog.Debugging.SelfLog.Disable();
    }

    /// <summary>
    /// Appends a line other processes may be appending to as well (each app instance logs its own Serilog failures
    /// here): opened shared for writing, retried briefly while another holds it.
    /// </summary>
    private static void AppendShared(string path, string text)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                using var writer = new StreamWriter(stream);
                writer.Write(text);
                return;
            }
            catch (IOException) when (attempt < 3)
            {
                Thread.Sleep(15);
            }
        }
    }
}
