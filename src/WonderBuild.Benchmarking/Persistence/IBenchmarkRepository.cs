using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Benchmarking.Models;

namespace WonderBuild.Benchmarking.Persistence;

public interface IBenchmarkRepository
{
    Task SaveRunAsync(BenchmarkRunRecord run, CancellationToken ct = default);
    Task<IReadOnlyList<BenchmarkRunRecord>> ListRunsAsync(int maxCount = 50, CancellationToken ct = default);
    Task<BenchmarkRunRecord?> GetRunAsync(string id, CancellationToken ct = default);
    Task DeleteRunAsync(string id, CancellationToken ct = default);
}

public sealed class InMemoryBenchmarkRepository : IBenchmarkRepository
{
    private readonly object _gate = new();
    private readonly List<BenchmarkRunRecord> _runs = new();

    public Task SaveRunAsync(BenchmarkRunRecord run, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        ct.ThrowIfCancellationRequested();

        lock (_gate)
        {
            _runs.RemoveAll(r => string.Equals(r.Id, run.Id, StringComparison.OrdinalIgnoreCase));
            _runs.Add(run);
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<BenchmarkRunRecord>> ListRunsAsync(int maxCount = 50, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        lock (_gate)
        {
            IReadOnlyList<BenchmarkRunRecord> result = _runs
                .OrderByDescending(r => r.ExecutedAtUtc)
                .Take(Math.Max(1, maxCount))
                .ToList();
            return Task.FromResult(result);
        }
    }

    public Task<BenchmarkRunRecord?> GetRunAsync(string id, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ct.ThrowIfCancellationRequested();

        lock (_gate)
        {
            return Task.FromResult(_runs.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase)));
        }
    }

    public Task DeleteRunAsync(string id, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ct.ThrowIfCancellationRequested();

        lock (_gate)
        {
            _runs.RemoveAll(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        return Task.CompletedTask;
    }
}
