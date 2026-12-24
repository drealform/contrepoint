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
    private readonly DatabaseGate _gate;
    private readonly bool _ownsDatabase;
    private ILiteCollection<BsonDocument>? _collection;
    private bool _isDisposed;

    internal LiteDbWorkspaceArchitectureRepository(LiteDatabase db, DatabaseGate gate)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _ownsDatabase = false;
    }

    public LiteDbWorkspaceArchitectureRepository(LiteDatabase db)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _gate = new DatabaseGate();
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
        return new LiteDbWorkspaceArchitectureRepository(db, new DatabaseGate(), ownsDatabase: true);
    }

    private LiteDbWorkspaceArchitectureRepository(LiteDatabase db, DatabaseGate gate, bool ownsDatabase)
    {
        _db = db;
        _gate = gate;
        _ownsDatabase = ownsDatabase;
    }

    private ILiteCollection<BsonDocument> GetCollection()
    {
        return _collection ??= _db.GetCollection<BsonDocument>(CollectionName);
    }

    public Task<WorkspaceArchitectureRecord?> GetArchitectureAsync(string workspaceKey, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceKey);

        return _gate.RunAsync<WorkspaceArchitectureRecord?>(() =>
        {
            var doc = GetCollection().FindById(workspaceKey);
            if (doc == null || !doc.TryGetValue("PayloadJson", out var payloadValue) || !payloadValue.IsString)
            {
                return null;
            }

            return System.Text.Json.JsonSerializer.Deserialize<WorkspaceArchitectureRecord>(payloadValue.AsString, JsonOptions);
        }, ct);
    }

    public Task SaveArchitectureAsync(WorkspaceArchitectureRecord record, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentException.ThrowIfNullOrWhiteSpace(record.WorkspaceKey);

        return _gate.RunAsync(() =>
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
        }, ct);
    }

    public Task DeleteArchitectureAsync(string workspaceKey, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceKey);

        return _gate.RunAsync(() =>
        {
            GetCollection().Delete(workspaceKey);
        }, ct);
    }

    public void Dispose()
    {
        if (_isDisposed || !_ownsDatabase) return;
        _isDisposed = true;
        _db.Dispose();
        _gate.Dispose();
    }
}
