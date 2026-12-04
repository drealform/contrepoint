using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LiteDB;
using WonderBuild.Architecture;

namespace WonderBuild.Persistence.LiteDb;

/// <summary>
/// LiteDB persistence for per-workspace architecture DAG records (<c>workspace_architecture</c> collection).
/// Collection initialization is deferred until first access so disabled Architecture DAG incurs zero DB I/O.
/// </summary>
public sealed class LiteDbWorkspaceArchitectureRepository : IWorkspaceArchitectureRepository, IDisposable
{
    public const string CollectionName = "workspace_architecture";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly LiteDatabase _db;
    private readonly SemaphoreSlim _dbLock;
    private readonly bool _ownsDatabase;
    private ILiteCollection<BsonDocument>? _collection;
    private bool _isDisposed;

    internal LiteDbWorkspaceArchitectureRepository(LiteDatabase db, SemaphoreSlim dbLock)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _dbLock = dbLock ?? throw new ArgumentNullException(nameof(dbLock));
        _ownsDatabase = false;
    }

    public LiteDbWorkspaceArchitectureRepository(LiteDatabase db)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _dbLock = new SemaphoreSlim(1, 1);
        _ownsDatabase = false;
    }

    public static LiteDbWorkspaceArchitectureRepository OpenOrCreate(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        string? dir = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var db = new LiteDatabase(new ConnectionString
        {
            Filename = databasePath,
            Connection = ConnectionType.Direct,
            Upgrade = true
        });
        return new LiteDbWorkspaceArchitectureRepository(db, new SemaphoreSlim(1, 1), ownsDatabase: true);
    }

    private LiteDbWorkspaceArchitectureRepository(LiteDatabase db, SemaphoreSlim dbLock, bool ownsDatabase)
    {
        _db = db;
        _dbLock = dbLock;
        _ownsDatabase = ownsDatabase;
    }

    private ILiteCollection<BsonDocument> GetCollection()
    {
        return _collection ??= _db.GetCollection<BsonDocument>(CollectionName);
    }

    public async Task<WorkspaceArchitectureRecord?> GetArchitectureAsync(string workspaceKey, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceKey);

        await _dbLock.WaitAsync(ct);
        try
        {
            var doc = GetCollection().FindById(workspaceKey);
            if (doc == null || !doc.TryGetValue("PayloadJson", out var payloadValue) || !payloadValue.IsString)
            {
                return null;
            }

            return System.Text.Json.JsonSerializer.Deserialize<WorkspaceArchitectureRecord>(payloadValue.AsString, JsonOptions);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task SaveArchitectureAsync(WorkspaceArchitectureRecord record, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentException.ThrowIfNullOrWhiteSpace(record.WorkspaceKey);

        await _dbLock.WaitAsync(ct);
        try
        {
            var updated = record.UpdatedAtUtc == default ? record with { UpdatedAtUtc = DateTime.UtcNow } : record;
            string json = System.Text.Json.JsonSerializer.Serialize(updated, JsonOptions);

            var doc = new BsonDocument
            {
                ["_id"] = updated.WorkspaceKey,
                ["WorkspaceRoot"] = updated.WorkspaceRoot != null ? new BsonValue(updated.WorkspaceRoot) : BsonValue.Null,
                ["SchemaVersion"] = updated.SchemaVersion,
                ["UpdatedAtUtc"] = updated.UpdatedAtUtc,
                ["PayloadJson"] = json
            };

            GetCollection().Upsert(doc);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task DeleteArchitectureAsync(string workspaceKey, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceKey);

        await _dbLock.WaitAsync(ct);
        try
        {
            GetCollection().Delete(workspaceKey);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public void Dispose()
    {
        if (_isDisposed || !_ownsDatabase) return;
        _isDisposed = true;
        _db.Dispose();
        _dbLock.Dispose();
    }
}
