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


/// <summary>Workspace exclusion, architecture and database health operations of the LiteDB session repository.</summary>
public sealed partial class LiteDbSessionRepository
{
    // --- Workspace AST Exclusions ---

    public async Task<WorkspaceExclusionRecord> GetExclusionsAsync(string workspaceKey, string? workspaceRoot = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceKey);

        await _dbLock.WaitAsync(ct);
        try
        {
            var record = _workspaceExclusions.FindById(workspaceKey);
            if (record != null)
            {
                if (string.IsNullOrEmpty(record.WorkspaceRoot) && !string.IsNullOrEmpty(workspaceRoot))
                {
                    record = record with { WorkspaceRoot = workspaceRoot };
                    _workspaceExclusions.Update(record);
                }
                return record;
            }

            var newRecord = new WorkspaceExclusionRecord
            {
                Id = workspaceKey,
                WorkspaceRoot = workspaceRoot,
                Exclusions = WorkspaceExclusionDefaults.CreateDefaultList(),
                UpdatedAtUtc = DateTime.UtcNow
            };
            _workspaceExclusions.Insert(newRecord);
            return newRecord;
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task SaveExclusionsAsync(WorkspaceExclusionRecord record, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentException.ThrowIfNullOrWhiteSpace(record.Id);

        await _dbLock.WaitAsync(ct);
        try
        {
            _workspaceExclusions.Upsert(record);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task<IReadOnlyList<WorkspaceExclusionRecord>> ListWorkspaceExclusionsAsync(CancellationToken ct = default)
    {
        await _dbLock.WaitAsync(ct);
        try
        {
            return _workspaceExclusions.FindAll().ToList();
        }
        finally
        {
            _dbLock.Release();
        }
    }

    // --- Workspace Architecture DAG ---

    /// <summary>
    /// The <c>workspace_architecture</c> repository over this database, sharing its connection and lock (never a second
    /// open of the file). Registered as <see cref="IWorkspaceArchitectureRepository"/> by <c>AddLiteDbSessionRepository</c>.
    /// </summary>
    public IWorkspaceArchitectureRepository ArchitectureRepository => _architectureRepo;

    public async Task<DatabaseHealthSnapshot> GetDatabaseHealthSnapshotAsync(CancellationToken ct = default)
    {
        await _dbLock.WaitAsync(ct);
        try
        {
            long fileSize = 0;
            try
            {
                if (File.Exists(_databasePath))
                {
                    fileSize = new FileInfo(_databasePath).Length;
                }
            }
            catch { }

            int sessionCount = _sessions.Count();
            int taskCount = _tasks.Count();
            int contextCount = _contexts.Count();
            int blobCount = _db.GetCollection("context_blobs").Count();

            return new DatabaseHealthSnapshot(
                IsDirectMode: true,
                FallbackReason: null,
                DatabasePath: _databasePath,
                FileSizeBytes: fileSize,
                SessionCount: sessionCount,
                TaskCount: taskCount,
                ContextSnapshotCount: contextCount,
                BlobCount: blobCount,
                LastCheckedUtc: DateTime.UtcNow
            );
        }
        finally
        {
            _dbLock.Release();
        }
    }
}
