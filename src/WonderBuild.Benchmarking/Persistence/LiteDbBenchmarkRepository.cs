using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LiteDB;
using Serilog;
using WonderBuild.Benchmarking.Models;

namespace WonderBuild.Benchmarking.Persistence;

/// <summary>
/// Standalone LiteDB persistence for saved model benchmark runs (<c>benchmarks.db</c>, <c>model_benchmarks</c> collection).
/// Keeps benchmark storage decoupled from <c>history.db</c> and defers opening until first use.
/// </summary>
public sealed class LiteDbBenchmarkRepository : IBenchmarkRepository, IDisposable
{
    public const string CollectionName = "model_benchmarks";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly string _databasePath;
    private readonly SemaphoreSlim _dbLock = new(1, 1);
    private LiteDatabase? _db;
    private ILiteCollection<BsonDocument>? _collection;
    private bool _isDisposed;

    private LiteDbBenchmarkRepository(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _databasePath = databasePath;
    }

    public static LiteDbBenchmarkRepository ForPath(string databasePath) => new(databasePath);

    public static IBenchmarkRepository OpenOrFallback(string databasePath)
    {
        try
        {
            var repo = new LiteDbBenchmarkRepository(databasePath);
            repo.EnsureOpen();
            return repo;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[Benchmark] Could not open benchmark database at '{Path}'; falling back to in-memory store.", databasePath);
            return new InMemoryBenchmarkRepository();
        }
    }

    private ILiteCollection<BsonDocument> EnsureOpen()
    {
        if (_collection != null) return _collection;

        string? dir = Path.GetDirectoryName(_databasePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        _db = new LiteDatabase(new ConnectionString
        {
            Filename = _databasePath,
            Connection = ConnectionType.Direct,
            Upgrade = true
        });
        var col = _db.GetCollection<BsonDocument>(CollectionName);
        col.EnsureIndex("ExecutedAtUtc");
        _collection = col;
        return col;
    }

    public async Task SaveRunAsync(BenchmarkRunRecord run, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentException.ThrowIfNullOrWhiteSpace(run.Id);

        await _dbLock.WaitAsync(ct);
        try
        {
            string json = System.Text.Json.JsonSerializer.Serialize(run, JsonOptions);
            var doc = new BsonDocument
            {
                ["_id"] = run.Id,
                ["ExecutedAtUtc"] = run.ExecutedAtUtc,
                ["SubjectProfileName"] = run.SubjectProfileName,
                ["SubjectModelName"] = run.SubjectModelName,
                ["OverallQualityScore"] = run.OverallQualityScore,
                ["OverallSpeedScore"] = run.OverallSpeedScore,
                ["PayloadJson"] = json
            };
            EnsureOpen().Upsert(doc);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task<IReadOnlyList<BenchmarkRunRecord>> ListRunsAsync(int maxCount = 50, CancellationToken ct = default)
    {
        await _dbLock.WaitAsync(ct);
        try
        {
            var docs = EnsureOpen()
                .Query()
                .OrderByDescending("ExecutedAtUtc")
                .Limit(Math.Max(1, maxCount))
                .ToList();

            var results = new List<BenchmarkRunRecord>(docs.Count);
            foreach (var doc in docs)
            {
                // One unreadable run is skipped, so it never hides the whole history and leaderboard.
                var run = TryReadPayload(doc);
                if (run != null) results.Add(run);
            }
            return results;
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task<BenchmarkRunRecord?> GetRunAsync(string id, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        await _dbLock.WaitAsync(ct);
        try
        {
            var doc = EnsureOpen().FindById(id);
            return doc == null ? null : TryReadPayload(doc);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    /// <summary>The run saved in a document, or null when it has no payload or the payload cannot be read.</summary>
    private static BenchmarkRunRecord? TryReadPayload(BsonDocument doc)
    {
        if (!doc.TryGetValue("PayloadJson", out var payload) || !payload.IsString) return null;
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<BenchmarkRunRecord>(payload.AsString, JsonOptions);
        }
        catch (System.Text.Json.JsonException ex)
        {
            string id = doc.TryGetValue("_id", out var idValue) ? idValue.ToString() : "?";
            Log.Warning(ex, "[Benchmark] Skipped saved run '{RunId}': its data could not be read.", id);
            return null;
        }
    }

    public async Task DeleteRunAsync(string id, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        await _dbLock.WaitAsync(ct);
        try
        {
            EnsureOpen().Delete(id);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _db?.Dispose();
        _dbLock.Dispose();
    }
}
