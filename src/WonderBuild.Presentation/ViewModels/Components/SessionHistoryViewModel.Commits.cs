using System.Collections.ObjectModel;
using System.Windows.Input;
using Microsoft.Extensions.Logging;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Presentation.Services;

namespace WonderBuild.Presentation.ViewModels.Components;

/// <summary>Workspace commit markers and the commit busy and change handlers.</summary>
public sealed partial class SessionHistoryViewModel
{
    // --- Workspace commits (docs/workspace-commits.md) ---

    public bool CanCommitAllChanges =>
        _historyBridge.Gate.CanSwitchTask && !_commits.IsBusy
        && !string.IsNullOrWhiteSpace(_historyBridge.Service.ActiveSession?.WorkspaceRootPath);

    private void OnCommitsBusyChanged() => _dispatcher.Invoke(() =>
    {
        OnPropertyChanged(nameof(CanCommitAllChanges));
        RaiseCommandStates();
    });

    private void OnCommitsChanged(Guid sessionId)
    {
        if (_historyBridge.Service.ActiveSession?.Id == sessionId) SafeFireAndForget(RefreshCommitMarkersAsync(sessionId));
    }

    private async Task RefreshCommitMarkersAsync(Guid sessionId, CancellationToken ct = default)
    {
        int refresh = Interlocked.Increment(ref _commitsRefresh);
        var commits = await _commits.ListCommitsAsync(sessionId, ct);

        _dispatcher.Invoke(() =>
        {
            lock (_tabsLock)
            {
                if (refresh != Volatile.Read(ref _commitsRefresh)) return;
                if (_historyBridge.Service.ActiveSession?.Id != sessionId) return;
                ApplyCommitMarkers(commits);
            }
        });
    }

    /// <summary>
    /// Places each commit after the tab it was made after (or, when that task is gone, after the last tab that started
    /// before it), and marks the tabs whose commit a standing revert undid.
    /// </summary>
    internal void ApplyCommitMarkers(IReadOnlyList<WorkspaceCommitRecord> commits)
    {
        LeadingCommits.Clear();
        foreach (var tab in TaskTabs)
        {
            tab.CommitsAfter.Clear();
            tab.RevertedByCommit = null;
        }

        var byId = commits.ToDictionary(c => c.Id);
        var tabsById = TaskTabs.ToDictionary(t => t.Id);
        foreach (var commit in commits.OrderBy(c => c.CreatedAtUtc))
        {
            var revert = commit.RevertedByCommitId is { } r && byId.TryGetValue(r, out var found) ? found : null;
            var marker = new CommitMarkerViewModel(commit, revert?.ShortSha);
            var host = commit.AfterTaskId is { } after && tabsById.TryGetValue(after, out var tab)
                ? tab
                : commit.AfterTaskId == null ? null : TaskTabs.LastOrDefault(t => t.StartedAtUtc <= commit.CreatedAtUtc);
            (host?.CommitsAfter ?? LeadingCommits).Add(marker);

            // A revert that was itself reverted put the changes back, so only a standing revert marks the tabs.
            if (revert == null || revert.IsReverted) continue;
            foreach (var taskId in commit.CoveredTaskIds)
            {
                if (tabsById.TryGetValue(taskId, out var covered)) covered.RevertedByCommit = revert.ShortSha;
            }
        }
    }
}
