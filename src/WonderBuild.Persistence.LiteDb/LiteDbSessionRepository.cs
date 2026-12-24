using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LiteDB;
using Serilog;
using WonderBuild.Architecture;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Models;

namespace WonderBuild.Persistence.LiteDb;

public sealed partial class LiteDbSessionRepository : ISessionRepository
{
    private const int CurrentSchemaVersion = 1;
    private readonly LiteDatabase _db;
    private readonly string _databasePath;
    private readonly ContextBlobStore _blobStore;
    private readonly DatabaseGate _gate = new();
    private bool _isDisposed;

    private readonly ILiteCollection<SessionRecord> _sessions;
    private readonly ILiteCollection<TaskRecord> _tasks;
    private readonly ILiteCollection<PlanRecord> _plans;
    private readonly ILiteCollection<WorkspaceCommitRecord> _commits;
    private readonly ILiteCollection<TaskLogDocument> _logs;
    private readonly ILiteCollection<TaskContextSnapshot> _contexts;
    private readonly ILiteCollection<BsonDocument> _meta;
    private readonly ILiteCollection<WorkspaceExclusionRecord> _workspaceExclusions;
    private readonly LiteDbWorkspaceArchitectureRepository _architectureRepo;

    public bool IsEphemeralFallback => false;
    public string? FallbackReason => null;

    static LiteDbSessionRepository()
    {
        // Safe numeric coercion from Int32 to Int64
        BsonMapper.Global.RegisterType<long>(
            serialize: value => new BsonValue(value),
            deserialize: bson => bson.IsInt32 ? (long)bson.AsInt32 : bson.AsInt64
        );

        BsonMapper.Global.RegisterType<long?>(
            serialize: value => value.HasValue ? new BsonValue(value.Value) : BsonValue.Null,
            deserialize: bson => bson.IsNull ? null : (bson.IsInt32 ? (long)bson.AsInt32 : bson.AsInt64)
        );

        BsonMapper.Global.RegisterType<TaskRecord>(
            serialize: TaskRecordBsonMapper.ToBsonDocument,
            deserialize: TaskRecordBsonMapper.FromBsonDocument
        );

        BsonMapper.Global.RegisterType<SessionRecord>(
            serialize: SessionRecordBsonMapper.ToBsonDocument,
            deserialize: SessionRecordBsonMapper.FromBsonDocument
        );

        BsonMapper.Global.RegisterType<PlanRecord>(
            serialize: PlanRecordBsonMapper.ToBsonDocument,
            deserialize: PlanRecordBsonMapper.FromBsonDocument
        );

        BsonMapper.Global.RegisterType<WorkspaceCommitRecord>(
            serialize: WorkspaceCommitRecordBsonMapper.ToBsonDocument,
            deserialize: WorkspaceCommitRecordBsonMapper.FromBsonDocument
        );

        BsonMapper.Global.Entity<WorkspaceExclusionRecord>().Id(x => x.Id);
        BsonMapper.Global.RegisterType<TaskContextSnapshot>(
            serialize: TaskContextSnapshotBsonMapper.ToBsonDocument,
            deserialize: TaskContextSnapshotBsonMapper.FromBsonDocument
        );
    }

    private LiteDbSessionRepository(LiteDatabase db, string databasePath)
    {
        _db = db;
        _databasePath = databasePath;
        _blobStore = new ContextBlobStore(_db);

        _sessions = _db.GetCollection<SessionRecord>("sessions");
        _tasks = _db.GetCollection<TaskRecord>("tasks");
        _plans = _db.GetCollection<PlanRecord>("plans");
        _commits = _db.GetCollection<WorkspaceCommitRecord>("workspace_commits");
        _logs = _db.GetCollection<TaskLogDocument>("task_logs");
        _contexts = _db.GetCollection<TaskContextSnapshot>("task_context");
        _meta = _db.GetCollection<BsonDocument>("meta");
        _workspaceExclusions = _db.GetCollection<WorkspaceExclusionRecord>("workspace_exclusions");
        _architectureRepo = new LiteDbWorkspaceArchitectureRepository(_db, _gate);

        EnsureIndexes();
        CompactIfDue(DateTime.UtcNow);
    }

    private const string LastCompactedKey = "last_compacted_utc";
    internal static readonly TimeSpan CompactionInterval = TimeSpan.FromDays(7);

    /// <summary>
    /// At most once a week, when the database opens. LiteDB reuses the pages that deleted sessions, tasks and contexts free
    /// but never gives them back to the disk, so the file stays at its peak size (an e2e profile: 165 MB, 18 MB after a
    /// rebuild that took 0.3 s). A failed rebuild is logged and the database is used as it is.
    /// </summary>
    private void CompactIfDue(DateTime nowUtc)
    {
        var last = _meta.FindById("app")?[LastCompactedKey];
        if (last is { IsDateTime: true } && nowUtc - last.AsDateTime.ToUniversalTime() < CompactionInterval) return;

        try
        {
            long before = FileLength();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            _db.Checkpoint();
            _db.Rebuild();
            var meta = _meta.FindById("app");
            if (meta != null)
            {
                meta[LastCompactedKey] = nowUtc;
                _meta.Update(meta);
            }
            Log.Information("[History] Database compacted: {Before:N1} MB to {After:N1} MB in {Elapsed} ms.",
                before / 1048576.0, FileLength() / 1048576.0, watch.ElapsedMilliseconds);
            // The rebuild left the old file beside the new one; without this, one more full copy stays every week.
            new HistoryBackups(_databasePath).DeleteExpired(nowUtc);
        }
        catch (Exception ex) when (ex is LiteException or IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "[History] Database compaction failed; the history is used as it is and the next start retries.");
        }
    }

    private long FileLength() => File.Exists(_databasePath) ? new FileInfo(_databasePath).Length : 0;

    /// <summary>
    /// Loads LiteDB and runs its open, index and read paths once against an in-memory database, so the real open at
    /// startup (OpenOrCreate) is shorter. Touches no file; safe to call on a worker thread before the services exist.
    /// </summary>
    public static void WarmUp()
    {
        try
        {
            using var db = new LiteDatabase(":memory:"); // the static constructor (type mappings) runs before this
            var sessions = db.GetCollection<SessionRecord>("sessions");
            sessions.EnsureIndex(s => s.UpdatedAtUtc);
            db.GetCollection<TaskRecord>("tasks").EnsureIndex(t => t.SessionId);
            db.GetCollection<BsonDocument>("meta").FindById("app");
            sessions.Query().OrderByDescending(s => s.UpdatedAtUtc).Limit(1).ToList();
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "[History] LiteDB warm-up skipped.");
        }
    }

    public static ISessionRepository OpenOrCreate(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        try
        {
            string? dir = Path.GetDirectoryName(databasePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var connectionString = new ConnectionString
            {
                Filename = databasePath,
                Connection = ConnectionType.Direct,
                Upgrade = true
            };

            var db = new LiteDatabase(connectionString);
            return new LiteDbSessionRepository(db, databasePath);
        }
        catch (LiteException ex) when (ex.ErrorCode == LiteException.LOCK_TIMEOUT ||
                                       ex.Message.Contains("lock", StringComparison.OrdinalIgnoreCase) ||
                                       ex.Message.Contains("timeout", StringComparison.OrdinalIgnoreCase))
        {
            Log.Warning(ex, "[History] LiteDB file '{Path}' is locked by another running Brain instance. Entering ephemeral mode.", databasePath);
            return new EphemeralInMemorySessionRepository("LiteDB file is locked by another running instance.");
        }
        catch (IOException ex) when (ex.HResult == unchecked((int)0x80070020) || // ERROR_SHARING_VIOLATION
                                     ex.HResult == unchecked((int)0x80070021) || // ERROR_LOCK_VIOLATION
                                     ex.Message.Contains("used by another process", StringComparison.OrdinalIgnoreCase) ||
                                     ex.Message.Contains("lock", StringComparison.OrdinalIgnoreCase))
        {
            Log.Warning(ex, "[History] LiteDB file '{Path}' is locked by another running process (sharing violation). Entering ephemeral mode.", databasePath);
            return new EphemeralInMemorySessionRepository("LiteDB file is locked by another running process.");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[History] Failed to initialize LiteDB at '{Path}'. Falling back to ephemeral repository.", databasePath);
            return new EphemeralInMemorySessionRepository(ex.Message, isUnreadable: true);
        }
    }

    private void EnsureIndexes()
    {
        _sessions.EnsureIndex(s => s.UpdatedAtUtc);
        _sessions.EnsureIndex(s => s.WorkspaceKey);

        _tasks.EnsureIndex(t => t.SessionId);
        _tasks.EnsureIndex("session_sequence", "$.SessionId + '_' + $.Sequence");
        // Plans need no data migration: LiteDB has no fixed schema, so tasks saved before plans existed read PlanId as null.
        _tasks.EnsureIndex(t => t.PlanId);
        _plans.EnsureIndex(p => p.SessionId);
        _commits.EnsureIndex(c => c.SessionId);

        _logs.EnsureIndex(l => l.TaskId);
        _contexts.EnsureIndex(c => c.TaskId);
        _workspaceExclusions.EnsureIndex(w => w.Id);

        var meta = _meta.FindById("app");
        if (meta == null)
        {
            _meta.Insert(new BsonDocument
            {
                ["_id"] = "app",
                ["schema_version"] = CurrentSchemaVersion,
                ["current_session_id"] = BsonValue.Null
            });
        }

        MoveAstThresholdOffPreviousDefault();
    }

    /// <summary>
    /// Once per database: workspaces still on the previous default confirmation threshold get the current default. A value
    /// the user picks afterwards (10,000 included) is kept.
    /// </summary>
    private void MoveAstThresholdOffPreviousDefault()
    {
        const string Marker = "ast_threshold_default_moved";
        var meta = _meta.FindById("app") ?? new BsonDocument { ["_id"] = "app" };
        if (meta.ContainsKey(Marker)) return;

        foreach (var record in _workspaceExclusions.Find(w => w.LargeAstTokenThreshold == WorkspaceExclusionRecord.PreviousDefaultLargeAstTokenThreshold).ToList())
        {
            _workspaceExclusions.Update(record with { LargeAstTokenThreshold = WorkspaceExclusionRecord.DefaultLargeAstTokenThreshold });
        }

        meta[Marker] = true;
        _meta.Upsert(meta);
    }

    // --- Teardown ---

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    /// <summary>How long closing waits for a running operation; part of the app's 3 s exit budget.</summary>
    private static readonly TimeSpan DisposeLockTimeout = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// INVARIANT: the database is not closed under a running operation. When one still holds the lock, it is left
    /// open: every commit is already in LiteDB's log, which the next open replays. A later call closes it.
    /// </summary>
    public void Dispose()
    {
        if (_isDisposed) return;
        if (!_gate.TryClose(DisposeLockTimeout))
        {
            Log.Warning("[LiteDbSessionRepository] An operation was still running at exit; the database is left open for it.");
            return;
        }

        _isDisposed = true;
        _db.Dispose();
        _gate.Dispose();
    }
}
