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

    public Task<TaskLogDocument?> GetTaskLogAsync(Guid logId, CancellationToken ct = default)
    {
        return _gate.RunAsync<TaskLogDocument?>(() =>
        {
            return _logs.FindById(logId);
        }, ct);
    }

    public Task SaveTaskLogAsync(TaskLogDocument logDoc, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(logDoc);

        return _gate.RunAsync(() =>
        {
            _logs.Upsert(logDoc);
        }, ct);
    }

    // --- Context Snapshots ---

    public Task<TaskContextSnapshot?> GetTaskContextAsync(Guid contextId, CancellationToken ct = default)
    {
        return _gate.RunAsync<TaskContextSnapshot?>(() =>
        {
            return _contexts.FindById(contextId);
        }, ct);
    }

    public Task SaveTaskContextAsync(TaskContextSnapshot context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        return _gate.RunAsync(() =>
        {
            _contexts.Upsert(context);
        }, ct);
    }

    public Task DeleteTaskContextAsync(Guid contextId, CancellationToken ct = default)
    {
        return _gate.RunAsync(() =>
        {
            DeleteTaskContextInternal(contextId);
        }, ct);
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

    public Task<string> SaveBlobAsync(string content, CancellationToken ct = default)
    {
        return _gate.RunAsync<string>(() =>
        {
            return _blobStore.PutBlob(content);
        }, ct);
    }

    public Task<string?> GetBlobAsync(string hash, CancellationToken ct = default)
    {
        return _gate.RunAsync<string?>(() =>
        {
            return _blobStore.GetBlob(hash);
        }, ct);
    }

    public Task ReleaseBlobAsync(string hash, CancellationToken ct = default)
    {
        return _gate.RunAsync(() =>
        {
            _blobStore.ReleaseBlob(hash);
        }, ct);
    }

    // --- Active Session Pointer ---

    public Task<Guid?> GetCurrentSessionIdAsync(CancellationToken ct = default)
    {
        return _gate.RunAsync<Guid?>(() =>
        {
            var meta = _meta.FindById("app");
            return meta != null && meta["current_session_id"].IsGuid ? meta["current_session_id"].AsGuid : null;
        }, ct);
    }

    public Task SetCurrentSessionIdAsync(Guid? sessionId, CancellationToken ct = default)
    {
        return _gate.RunAsync(() =>
        {
            var meta = _meta.FindById("app") ?? new BsonDocument { ["_id"] = "app" };
            meta["current_session_id"] = sessionId.HasValue ? new BsonValue(sessionId.Value) : BsonValue.Null;
            _meta.Upsert(meta);
        }, ct);
    }
}
