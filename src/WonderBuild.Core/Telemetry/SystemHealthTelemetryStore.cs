using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace WonderBuild.Core.Telemetry;

/// <summary>
/// Central thread-safe telemetry store maintaining runtime diagnostics for LLM operations,
/// JSON stabilizer repairs, mutation drift/disarms, and prompt cache pressure.
/// </summary>
public sealed class SystemHealthTelemetryStore
{
    private static readonly Lazy<SystemHealthTelemetryStore> LazyInstance =
        new(() => new SystemHealthTelemetryStore(), LazyThreadSafetyMode.PublicationOnly);

    public static SystemHealthTelemetryStore Instance => LazyInstance.Value;

    private readonly object _syncLock = new();
    private readonly List<LlmDispatchTelemetry> _dispatches = new(20);
    private readonly List<PromptRetryRecord> _retries = new(50);
    private readonly List<Phase1MissingFileRecord> _phase1MissingFiles = new(50);
    private const int MaxRetainedDispatches = 20;
    private const int MaxRetainedRetries = 50;
    private const int MaxRetainedMissingFiles = 50;

    // JSON Stabilizer / Stage Failover Counters
    private int _jsonStabilizationRepairs;
    private int _stageFailovers;
    private int _errorRetries;
    private string? _lastStabilizationReason;
    private string? _lastFailoverReason;
    private int _phase1MissingFilesEventsCount;

    // Mutation Disarm & Drift Tracker
    private int _mutationsDisarmed;
    private string? _lastDisarmedReason;
    private string? _lastDisarmedMutationId;
    private DateTime? _lastDisarmedUtc;

    // AST Context & Cache Invalidation
    private int _lastAstTokens;
    private int _lastAstFileCount;
    private string? _lastCacheInvalidationReason;
    private DateTime? _lastCacheInvalidationUtc;

    public event Action? TelemetryChanged;

    /// <summary>Raised on the dispatching thread for every recorded LLM call.</summary>
    public event Action<LlmDispatchTelemetry>? LlmDispatchRecorded;
    public event Action<string>? JsonStabilizedWithReason;

    public int JsonStabilizationRepairs => Volatile.Read(ref _jsonStabilizationRepairs);
    public int StageFailovers => Volatile.Read(ref _stageFailovers);
    public int ErrorRetries => Volatile.Read(ref _errorRetries);
    public int Phase1MissingFilesEventsCount => Volatile.Read(ref _phase1MissingFilesEventsCount);
    public string? LastStabilizationReason => _lastStabilizationReason;
    public string? LastFailoverReason => _lastFailoverReason;

    public int MutationsDisarmed => Volatile.Read(ref _mutationsDisarmed);
    public string? LastDisarmedReason => _lastDisarmedReason;
    public string? LastDisarmedMutationId => _lastDisarmedMutationId;
    public DateTime? LastDisarmedUtc => _lastDisarmedUtc;

    public int LastAstTokens => Volatile.Read(ref _lastAstTokens);
    public int LastAstFileCount => Volatile.Read(ref _lastAstFileCount);
    public string? LastCacheInvalidationReason => _lastCacheInvalidationReason;
    public DateTime? LastCacheInvalidationUtc => _lastCacheInvalidationUtc;

    public void RecordLlmDispatch(LlmDispatchTelemetry telemetry)
    {
        ArgumentNullException.ThrowIfNull(telemetry);

        lock (_syncLock)
        {
            if (_dispatches.Count >= MaxRetainedDispatches)
            {
                _dispatches.RemoveAt(0);
            }
            _dispatches.Add(telemetry);
        }

        InvokeEach(LlmDispatchRecorded, telemetry);
        InvokeEach(TelemetryChanged);
    }

    public IReadOnlyList<LlmDispatchTelemetry> GetRecentDispatches(int maxCount = 5)
    {
        lock (_syncLock)
        {
            int count = Math.Min(maxCount, _dispatches.Count);
            if (count == 0) return Array.Empty<LlmDispatchTelemetry>();

            var list = new List<LlmDispatchTelemetry>(count);
            for (int i = _dispatches.Count - 1; i >= _dispatches.Count - count; i--)
            {
                list.Add(_dispatches[i]);
            }
            return list;
        }
    }

    public void RecordJsonStabilization(string? reason = null)
    {
        Interlocked.Increment(ref _jsonStabilizationRepairs);
        string effectiveReason = reason ?? "Unescaped syntax / quotes repaired";
        _lastStabilizationReason = effectiveReason;
        InvokeEach(TelemetryChanged);
        JsonStabilizedWithReason?.Invoke(effectiveReason);
    }

    public void RecordStageFailover(string fromProfile, string toProfile, string? reason = null)
    {
        Interlocked.Increment(ref _stageFailovers);
        _lastFailoverReason = $"Failover {fromProfile} -> {toProfile}: {reason ?? "Exhausted"}";
        InvokeEach(TelemetryChanged);
    }

    public void RecordErrorRetry(string profileName, int attemptNumber, string? error = null)
    {
        RecordErrorRetry(profileName, "Unknown", "General", attemptNumber, attemptNumber + 1, error);
    }

    public void RecordErrorRetry(
        string profileName,
        string modelName,
        string phaseName,
        int attemptNumber,
        int maxRetries,
        string? error = null)
    {
        Interlocked.Increment(ref _errorRetries);

        var retry = new PromptRetryRecord(
            Guid.NewGuid(),
            DateTime.UtcNow,
            phaseName,
            profileName,
            modelName,
            attemptNumber,
            maxRetries,
            error
        );

        lock (_syncLock)
        {
            if (_retries.Count >= MaxRetainedRetries)
            {
                _retries.RemoveAt(0);
            }
            _retries.Add(retry);
        }

        InvokeEach(TelemetryChanged);
    }

    public IReadOnlyList<PromptRetryRecord> GetRecentRetries(int maxCount = 50)
    {
        lock (_syncLock)
        {
            int count = Math.Min(maxCount, _retries.Count);
            if (count == 0) return Array.Empty<PromptRetryRecord>();

            var list = new List<PromptRetryRecord>(count);
            for (int i = _retries.Count - 1; i >= _retries.Count - count; i--)
            {
                list.Add(_retries[i]);
            }
            return list;
        }
    }

    public void RecordPhase1MissingFiles(IReadOnlyList<string> missingFiles)
    {
        ArgumentNullException.ThrowIfNull(missingFiles);
        if (missingFiles.Count == 0) return;
        AddPhase1Record(new Phase1MissingFileRecord(Guid.NewGuid(), DateTime.UtcNow, missingFiles.ToArray()));
    }

    public void RecordPhase1ContextOutcomes(IReadOnlyList<Phase1ContextFileOutcome> outcomes)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        if (outcomes.Count == 0) return;
        var snapshot = outcomes.ToArray();
        AddPhase1Record(new Phase1MissingFileRecord(Guid.NewGuid(), DateTime.UtcNow,
            snapshot.Select(outcome => outcome.RequestedPath).ToArray(), snapshot));
    }

    private void AddPhase1Record(Phase1MissingFileRecord record)
    {
        lock (_syncLock)
        {
            if (_phase1MissingFiles.Count >= MaxRetainedMissingFiles)
            {
                _phase1MissingFiles.RemoveAt(0);
            }
            _phase1MissingFiles.Add(record);
            Interlocked.Increment(ref _phase1MissingFilesEventsCount);
        }

        InvokeEach(TelemetryChanged);
    }

    public IReadOnlyList<Phase1MissingFileRecord> GetPhase1MissingFiles(int maxCount = 50)
    {
        lock (_syncLock)
        {
            int count = Math.Min(maxCount, _phase1MissingFiles.Count);
            if (count == 0) return Array.Empty<Phase1MissingFileRecord>();

            var list = new List<Phase1MissingFileRecord>(count);
            for (int i = _phase1MissingFiles.Count - 1; i >= _phase1MissingFiles.Count - count; i--)
            {
                list.Add(_phase1MissingFiles[i]);
            }
            return list;
        }
    }

    public void RecordMutationDisarmed(string mutationId, string? reason)
    {
        Interlocked.Increment(ref _mutationsDisarmed);
        _lastDisarmedMutationId = mutationId;
        _lastDisarmedReason = reason ?? "User/Host disarmed";
        _lastDisarmedUtc = DateTime.UtcNow;
        InvokeEach(TelemetryChanged);
    }

    public void RecordAstMetrics(int fileCount, int tokenCount)
    {
        Volatile.Write(ref _lastAstFileCount, fileCount);
        Volatile.Write(ref _lastAstTokens, tokenCount);
        InvokeEach(TelemetryChanged);
    }

    public void RecordCacheInvalidation(string reason)
    {
        _lastCacheInvalidationReason = reason;
        _lastCacheInvalidationUtc = DateTime.UtcNow;
        InvokeEach(TelemetryChanged);
    }

    public void Clear()
    {
        lock (_syncLock)
        {
            _dispatches.Clear();
            _retries.Clear();
            _phase1MissingFiles.Clear();
            _jsonStabilizationRepairs = 0;
            _stageFailovers = 0;
            _errorRetries = 0;
            _phase1MissingFilesEventsCount = 0;
            _lastStabilizationReason = null;
            _lastFailoverReason = null;
            _mutationsDisarmed = 0;
            _lastDisarmedReason = null;
            _lastDisarmedMutationId = null;
            _lastDisarmedUtc = null;
        }

        InvokeEach(TelemetryChanged);
    }

    /// <summary>Each listener runs on its own: one that throws is logged and never stops the others or the caller.</summary>
    private static void InvokeEach<T>(Action<T>? handlers, T arg)
    {
        if (handlers == null) return;
        foreach (Action<T> handler in handlers.GetInvocationList())
        {
            try { handler(arg); }
            catch (Exception ex) { Serilog.Log.Error(ex, "[Telemetry] A listener failed"); }
        }
    }

    private static void InvokeEach(Action? handlers)
    {
        if (handlers == null) return;
        foreach (Action handler in handlers.GetInvocationList())
        {
            try { handler(); }
            catch (Exception ex) { Serilog.Log.Error(ex, "[Telemetry] A listener failed"); }
        }
    }
}
