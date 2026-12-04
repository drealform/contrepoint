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


/// <summary>Task log, context snapshot, blob and active session pointer operations of the LiteDB session repository.</summary>
public sealed partial class LiteDbSessionRepository
{
    // --- Task Log Operations ---

    public async Task<TaskLogDocument?> GetTaskLogAsync(Guid logId, CancellationToken ct = default)
    {
        await _dbLock.WaitAsync(ct);
        try
        {
            return _logs.FindById(logId);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task SaveTaskLogAsync(TaskLogDocument logDoc, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(logDoc);

        await _dbLock.WaitAsync(ct);
        try
        {
            _logs.Upsert(logDoc);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    // --- Context Snapshots ---

    public async Task<TaskContextSnapshot?> GetTaskContextAsync(Guid contextId, CancellationToken ct = default)
    {
        await _dbLock.WaitAsync(ct);
        try
        {
            return _contexts.FindById(contextId);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task SaveTaskContextAsync(TaskContextSnapshot context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        await _dbLock.WaitAsync(ct);
        try
        {
            _contexts.Upsert(context);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task DeleteTaskContextAsync(Guid contextId, CancellationToken ct = default)
    {
        await _dbLock.WaitAsync(ct);
        try
        {
            DeleteTaskContextInternal(contextId);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    private void DeleteTaskContextInternal(Guid contextId)
    {
        var ctx = _contexts.FindById(contextId);
        if (ctx != null)
        {
            _blobStore.ReleaseBlob(ctx.L0Ref);
            _blobStore.ReleaseBlob(ctx.L1Ref);
            _blobStore.ReleaseBlob(ctx.R0Ref);
            if (!string.IsNullOrEmpty(ctx.R1Ref))
            {
                _blobStore.ReleaseBlob(ctx.R1Ref);
            }

            _contexts.Delete(contextId);
        }
    }

    // --- Blob Operations ---

    public async Task<string> SaveBlobAsync(string content, CancellationToken ct = default)
    {
        await _dbLock.WaitAsync(ct);
        try
        {
            return _blobStore.PutBlob(content);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task<string?> GetBlobAsync(string hash, CancellationToken ct = default)
    {
        await _dbLock.WaitAsync(ct);
        try
        {
            return _blobStore.GetBlob(hash);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task ReleaseBlobAsync(string hash, CancellationToken ct = default)
    {
        await _dbLock.WaitAsync(ct);
        try
        {
            _blobStore.ReleaseBlob(hash);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    // --- Active Session Pointer ---

    public async Task<Guid?> GetCurrentSessionIdAsync(CancellationToken ct = default)
    {
        await _dbLock.WaitAsync(ct);
        try
        {
            var meta = _meta.FindById("app");
            return meta != null && meta["current_session_id"].IsGuid ? meta["current_session_id"].AsGuid : null;
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task SetCurrentSessionIdAsync(Guid? sessionId, CancellationToken ct = default)
    {
        await _dbLock.WaitAsync(ct);
        try
        {
            var meta = _meta.FindById("app") ?? new BsonDocument { ["_id"] = "app" };
            meta["current_session_id"] = sessionId.HasValue ? new BsonValue(sessionId.Value) : BsonValue.Null;
            _meta.Upsert(meta);
        }
        finally
        {
            _dbLock.Release();
        }
    }
}
