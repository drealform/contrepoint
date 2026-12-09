using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>A staleness pass of the workspace shown before never lands on the next workspace's record (H35).</summary>
public sealed partial class ArchTabViewModelTests
{
    [Fact]
    public async Task A_pass_of_the_previous_workspace_that_ends_after_a_switch_does_not_apply_its_report()
    {
        var actions = new GatedWorkspaceActions();
        var harness = CreateHarness(enableArchDag: true, workspaceActions: actions);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());
        var before = vm.CurrentArchitecture!.Subsystems.Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // A pass of this workspace (a rule edit's re-evaluation) waits on the editor's unsaved-file list.
        var first = actions.HoldNext();
        var edge = vm.ArchitectureGraph!.Edges.OfType<StagingEdge>().First(e => e.ArchEdgeId?.StartsWith("dep:", StringComparison.Ordinal) == true);
        Assert.True(ArchEdgeIds.TryParseDependency(edge.ArchEdgeId!, out string source, out string target));
        vm.ForbidEdge(source, target);
        await first.Entered.WaitAsync(TimeSpan.FromSeconds(10));
        var oldPass = vm.PendingReevaluation;

        // The editor switches workspaces; the new workspace's own pass is still waiting too.
        var second = actions.HoldNext();
        harness.Bridge.WorkspaceKey = "ws-other";
        var switched = vm.RefreshWithSymbolMapAsync(CreateGroupedSymbolMap());
        await second.Entered.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("ws-other", vm.CurrentArchitecture!.WorkspaceKey);

        // The old pass ends first: its report is of the previous workspace's projects and must not be applied.
        var shown = vm.LastReport;
        first.Release();
        await oldPass.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Same(shown, vm.LastReport);

        second.Release();
        await switched.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("ws-other", vm.CurrentArchitecture!.WorkspaceKey);
        Assert.DoesNotContain(vm.LastReport.SubsystemResults.Keys, before.Contains);
        Assert.NotEmpty(vm.LastReport.SubsystemResults);
    }

    /// <summary>Editor actions whose unsaved-file list can be held until the test releases it.</summary>
    private sealed class GatedWorkspaceActions : IEditorWorkspaceActions
    {
        private readonly object _gate = new();
        private readonly Queue<Hold> _holds = new();

        public sealed class Hold
        {
            private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public Task Entered => _entered.Task;
            public void Release() => _release.TrySetResult();
            internal async Task<IReadOnlyList<string>> WaitAsync()
            {
                _entered.TrySetResult();
                await _release.Task.ConfigureAwait(false); // the timeout token is ignored: held until released
                return Array.Empty<string>();
            }
        }

        public bool IsConnected => true;

        /// <summary>The next list call waits until the returned hold is released.</summary>
        public Hold HoldNext()
        {
            var hold = new Hold();
            lock (_gate) _holds.Enqueue(hold);
            return hold;
        }

        public Task<IReadOnlyList<string>> ListDirtyFilesAsync(CancellationToken ct = default)
        {
            Hold? hold;
            lock (_gate) _holds.TryDequeue(out hold);
            return hold?.WaitAsync() ?? Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        }

        public Task<IReadOnlyList<string>> SaveAllAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task ShowCommitChangesAsync(ShowCommitChangesPayload payload, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
