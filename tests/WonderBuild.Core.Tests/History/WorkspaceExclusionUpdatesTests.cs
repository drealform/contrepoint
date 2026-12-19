using WonderBuild.Core.History;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.Tests.History;

/// <summary>Writers of a workspace's record change their own fields one at a time, so none saves over another's.</summary>
public sealed class WorkspaceExclusionUpdatesTests
{
    /// <summary>A repository whose reads and saves yield, so two unserialized read-change-save runs would interleave.</summary>
    private sealed class SlowRepository : IWorkspaceExclusionRepository
    {
        private readonly Dictionary<string, WorkspaceExclusionRecord> _store = new();
        private readonly object _gate = new();

        public async Task<WorkspaceExclusionRecord> GetExclusionsAsync(string workspaceKey, string? workspaceRoot = null, CancellationToken ct = default)
        {
            await Task.Delay(20, ct);
            lock (_gate) return _store.TryGetValue(workspaceKey, out var record) ? record : new WorkspaceExclusionRecord { Id = workspaceKey, WorkspaceRoot = workspaceRoot };
        }

        public async Task SaveExclusionsAsync(WorkspaceExclusionRecord record, CancellationToken ct = default)
        {
            await Task.Delay(20, ct);
            lock (_gate) _store[record.Id] = record;
        }

        public Task<IReadOnlyList<WorkspaceExclusionRecord>> ListWorkspaceExclusionsAsync(CancellationToken ct = default)
        {
            lock (_gate) return Task.FromResult<IReadOnlyList<WorkspaceExclusionRecord>>(_store.Values.ToList());
        }
    }

    [Fact]
    public async Task Overlapping_updates_of_one_workspace_keep_every_writers_fields()
    {
        var repo = new SlowRepository();

        await Task.WhenAll(
            repo.UpdateExclusionsAsync("ws", null, r => r with { UseRepositoryKnowledge = true }),
            repo.UpdateExclusionsAsync("ws", null, r => r with { HarnessKnowledgeNoticeDismissed = true }),
            repo.UpdateExclusionsAsync("ws", null, r => r with { MaxListedFilesPerFolder = 1_200 }));

        var stored = await repo.GetExclusionsAsync("ws");
        Assert.True(stored.UseRepositoryKnowledge);
        Assert.True(stored.HarnessKnowledgeNoticeDismissed);
        Assert.Equal(1_200, stored.MaxListedFilesPerFolder);
    }

    [Fact]
    public async Task An_update_that_returns_null_saves_nothing()
    {
        var repo = new SlowRepository();

        Assert.Null(await repo.UpdateExclusionsAsync("ws", null, _ => null));

        Assert.Empty(await repo.ListWorkspaceExclusionsAsync());
    }
}
