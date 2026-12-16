using System.ComponentModel;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Logging;
using WonderBuild.Core.Telemetry;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels;
using WonderBuild.Presentation.ViewModels.Components;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Presentation.Tests;

[Collection("SystemHealthTelemetryTests")]
public sealed class SystemHealthPresentationTests
{
    private static FakeEditorPeripheral CreatePeripheral()
    {
        var peripheral = new FakeEditorPeripheral();
        peripheral.HealthSnapshotHandler = () =>
            new IpcHealthSnapshot(peripheral.IsConnected, "TestPipe", 42, 100, 0, 0, 0, DateTime.UtcNow);
        return peripheral;
    }

    private static SystemHealthViewModel CreateSystemHealthViewModel(
        out DummyClipboardService clipboard,
        FakeEditorPeripheral? peripheral = null,
        ISessionRepository? repository = null)
    {
        clipboard = new DummyClipboardService();
        var settings = TestSettings.NewManager();
        return new SystemHealthViewModel(
            peripheral ?? CreatePeripheral(),
            repository ?? new EphemeralInMemorySessionRepository("Test fallback"),
            clipboard,
            new ImmediateUiDispatcher(),
            new DummyLogAnalysisDialogService(),
            new FakePeripheralSyncCoordinator(),
            new AgentConfigViewModel(new AgentProfileService(new WonderBuild.Core.Llm.LlmServiceFactory(settings), settings), settings),
            settings);
    }

    private sealed class FakePeripheralSyncCoordinator: IPeripheralSyncCoordinator
    {
        public IEditorPeripheral Peripheral { get; } = CreatePeripheral();
        public bool IsConnected => true;
        public string ConnectionStatus => "Connected";
        public string ActiveFilePath => "C:/Dev/TestFile.cs";
        public int ActiveFileVersion => 1;
        public string? WorkspaceRootPath => "C:/Dev";
        public string? WorkspaceKey => "TestKey";
        public string? WorkspaceName => "TestWorkspace";

        public event Action<MutationStatusEventPayload>? MutationStatusReceived { add { } remove { } }
        public event Action<MutationDisarmedEventPayload>? MutationDisarmed { add { } remove { } }
        public event Action? HostDisconnected { add { } remove { } }
        public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }

        public Task StartAsync(int hostPid = 0, CancellationToken ct = default) => Task.CompletedTask;
        public Task StopAsync() => Task.CompletedTask;
        public Task RefreshWorkspaceInfoAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public void LogAnalysisViewModel_FiltersCorrectly()
    {
        var clipboard = new DummyClipboardService();
        var issues = new[]
        {
            new LogIssueEntry(DateTime.UtcNow, "ERR", "Llm", "Error 1", null, "raw 1"),
            new LogIssueEntry(DateTime.UtcNow, "WRN", "Ast", "Warning 1", null, "raw 2"),
            new LogIssueEntry(DateTime.UtcNow, "FTL", "Core", "Fatal 1", null, "raw 3")
        };
        var result = new LogAnalysisResult("dummy.log", 100, 2, 1, issues, DateTime.UtcNow);
        var vm = new LogAnalysisViewModel(result, clipboard);

        Assert.Equal(3, vm.DisplayedIssues.Count);
        Assert.True(vm.IsAllFilterSelected);

        vm.FilterErrors();
        Assert.True(vm.IsErrorsFilterSelected);
        Assert.Equal(2, vm.DisplayedIssues.Count);

        vm.FilterWarnings();
        Assert.True(vm.IsWarningsFilterSelected);
        Assert.Single(vm.DisplayedIssues);

        vm.FilterAll();
        Assert.Equal(3, vm.DisplayedIssues.Count);
    }

    [Fact]
    public async Task SystemHealthViewModel_SyncsTelemetryAndGeneratesReport()
    {
        // Emit telemetry
        SystemHealthTelemetryStore.Instance.Clear();
        SystemHealthTelemetryStore.Instance.RecordLlmDispatch(new LlmDispatchTelemetry(
            Guid.NewGuid(),
            DateTime.UtcNow,
            "Phase 1 Planning",
            "Default Profile",
            "gemini-2.5-pro",
            "https://test.api",
            false,
            250,
            1200,
            1000,
            200,
            500,
            4000.0,
            210.5,
            true,
            null
        ));
        SystemHealthTelemetryStore.Instance.RecordJsonStabilization("Unescaped trailing comma");
        SystemHealthTelemetryStore.Instance.RecordStageFailover("Primary", "Secondary", "Planning");

        using var vm = CreateSystemHealthViewModel(out var clipboard);
        await vm.RefreshHealthAsync();

        Assert.Equal("TestPipe", vm.IpcPipeName);
        Assert.Equal("Nominal", vm.IpcLampStatus);
        Assert.True(vm.RecentDispatches.Count > 0);
        Assert.Equal("250 ms", vm.TtfsDisplay);
        Assert.Equal("TTFS 250 ms · Total 1.2 s · TPS 210", vm.LlmLastCallMetrics);
        Assert.True(vm.JsonRepairsCount >= 1);
        Assert.Equal("Unescaped trailing comma", vm.LastStabilizationReason);

        vm.CopyDiagnosticBundleCommand.Execute(null);
        var bundle = await clipboard.GetTextAsync();
        Assert.Contains("Phase 1 Planning", bundle);
        Assert.Contains("Unescaped trailing comma", bundle);
        Assert.Contains("Failover Primary -> Secondary: Planning", bundle);
    }

    // The calling profile's Phase 1 thresholds are 7s warning / 15s danger.
    [Theory]
    [InlineData(5000, "Nominal", false, false, null)]
    [InlineData(7000, "Warning", true, false, "Warning (≥7 s)")]
    [InlineData(15000, "Danger", false, true, "Danger (≥15 s)")]
    public void LlmDispatchTelemetryViewModel_ClassifiesLatencySeverity_Accurately(
        int latencyMs, string severity, bool slowWarning, bool slowDanger, string? statusText)
    {
        var settings = new WonderBuild.Core.Configuration.UserSettings
        {
            AgentProfiles = new() { new() { ProfileName = "Default", Phase1LatencyWarningSeconds = 7.0, Phase1LatencyDangerSeconds = 15.0 } }
        };
        var telemetry = new LlmDispatchTelemetry(
            Guid.NewGuid(), DateTime.UtcNow, "Phase 1 Planning", "Default", "model-a", "https://api",
            false, 200, latencyMs, 100, 50, 100, 1000.0, 100.0, true, null, PhaseId: LlmDispatchPhases.Design);

        var vm = new LlmDispatchTelemetryViewModel(telemetry, settings);

        Assert.Equal(severity, vm.LatencySeverity);
        Assert.Equal(slowWarning, vm.IsSlowWarning);
        Assert.Equal(slowDanger, vm.IsSlowDanger);
        if (statusText is not null)
        {
            Assert.Equal(statusText, vm.LatencyStatusText);
        }
    }

    [Fact]
    public void LlmDispatchTelemetryViewModel_UsesTheCallingProfilesThresholds_AndDefaultsForAnUnknownProfile()
    {
        var settings = new WonderBuild.Core.Configuration.UserSettings
        {
            AgentProfiles = new()
            {
                new() { ProfileName = "Slow", Phase1LatencyWarningSeconds = 60.0, Phase1LatencyDangerSeconds = 90.0 },
                new() { ProfileName = "Fast", Phase1LatencyWarningSeconds = 3.0, Phase1LatencyDangerSeconds = 5.0 }
            }
        };
        LlmDispatchTelemetryViewModel Call(string profile) => new(new LlmDispatchTelemetry(
            Guid.NewGuid(), DateTime.UtcNow, "Phase 1 Planning", profile, "model-a", "https://api",
            false, 200, 30000, 100, 50, 100, 1000.0, 100.0, true, null, PhaseId: LlmDispatchPhases.Design), settings);

        Assert.Equal("Nominal", Call("slow").LatencySeverity);
        Assert.Equal("Danger", Call("Fast").LatencySeverity);
        var removed = Call("Removed");
        Assert.Equal((10.0, 20.0), (removed.WarningThresholdSeconds, removed.DangerThresholdSeconds));
    }

    [Fact]
    public async Task SystemHealthViewModel_SupportsModeSwitching_AndTelemetryCollections()
    {
        var store = SystemHealthTelemetryStore.Instance;
        store.Clear();
        store.RecordErrorRetry("FallbackProfile", "gemini-2.5-flash", "Phase 2 Mutation", 2, 2, "Timeout exceeded");
        store.RecordPhase1MissingFiles(new[] { "missing/path.ts" });
        store.RecordLlmDispatch(new LlmDispatchTelemetry(
            Guid.NewGuid(), DateTime.UtcNow, "Phase 2 Mutation", "Profile", "model", "url",
            false, 100, 600000, 100, 50, 100, 100.0, 50.0, true, null));

        using var vm = CreateSystemHealthViewModel(out var clipboard);
        await vm.RefreshHealthAsync();

        Assert.Equal("Tasks", vm.HealthViewMode);
        Assert.Equal(1, vm.ErrorRetriesCount);
        Assert.Equal(1, vm.Phase1MissingFilesCount);
        Assert.Equal(1, vm.SlowPromptsCount);
        Assert.Equal(1, vm.DangerPromptsCount);
        Assert.Single(vm.RecentRetries);
        Assert.Single(vm.RecentMissingFiles);
        Assert.Single(vm.LatencyAnomalies);

        // Switch modes
        vm.SetHealthViewModeCommand.Execute("Retries");
        Assert.Equal("Retries", vm.HealthViewMode);

        vm.SetHealthViewModeCommand.Execute("MissingFiles");
        Assert.Equal("MissingFiles", vm.HealthViewMode);

        vm.SetHealthViewModeCommand.Execute("LatencyAnomalies");
        Assert.Equal("LatencyAnomalies", vm.HealthViewMode);

        // Diagnostic bundle carries the retry, missing-file and latency-anomaly data
        vm.CopyDiagnosticBundleCommand.Execute(null);
        var bundle = await clipboard.GetTextAsync();
        Assert.Contains("Timeout exceeded", bundle);
        Assert.Contains("missing/path.ts", bundle);
        Assert.DoesNotContain("Ejected & Hydrated", bundle);
        Assert.Contains("600000ms", bundle);
    }

    [Fact]
    public async Task StatusUsesLatestOutcomeAndDistinguishesCancellation()
    {
        var store = SystemHealthTelemetryStore.Instance;
        store.Clear();
        var peripheral = CreatePeripheral();
        peripheral.HealthSnapshotHandler = () =>
            new IpcHealthSnapshot(peripheral.IsConnected, "TestPipe", 42, 100, 1, 2, 0, DateTime.UtcNow);

        using var vm = CreateSystemHealthViewModel(out _, peripheral);
        await vm.RefreshHealthAsync();
        Assert.Equal("Neutral", vm.LlmLampStatus);
        Assert.Equal("No calls yet", vm.LlmStatusText);
        Assert.Equal(string.Empty, vm.LlmLastCallMetrics);
        Assert.Equal("Connected", vm.IpcStatusText);
        Assert.Equal(2, vm.IpcTotalErrors);
        Assert.Equal("History is temporary", vm.DatabaseStatusText);
        Assert.Contains("Test fallback", vm.DatabaseStatusDetail);

        var call = new LlmDispatchTelemetry(Guid.NewGuid(), DateTime.UtcNow, "Phase 1 Planning",
            "Primary", "model", "url", false, 0, 600_000, 0, 0, 0, 0, 0, false, "Provider timeout");
        store.RecordLlmDispatch(call);
        Assert.Equal("Degraded", vm.LlmLampStatus);
        Assert.Contains("Provider timeout", vm.LlmStatusDetail);
        Assert.Equal("TTFS — · Total 10m 0s · TPS —", vm.LlmLastCallMetrics);

        store.RecordLlmDispatch(call with { DispatchId = Guid.NewGuid(), WasCancelled = true, ErrorMessage = "User cancelled" });
        Assert.Equal("Neutral", vm.LlmLampStatus);
        Assert.StartsWith("Last call cancelled", vm.LlmStatusText);
        Assert.Single(vm.LatencyAnomalies);

        var success = call with { DispatchId = Guid.NewGuid(), TotalElapsedMs = 700, TtfsMs = 200, WasSuccessful = true, ErrorMessage = null };
        store.RecordLlmDispatch(success);
        Assert.Equal("Nominal", vm.LlmLampStatus);
        Assert.StartsWith("Last call succeeded", vm.LlmStatusText);
        Assert.Equal("TTFS 200 ms · Total 700 ms · TPS —", vm.LlmLastCallMetrics);
        Assert.Equal(success.DispatchId, vm.SelectedDispatch?.DispatchId);
        Assert.StartsWith("1 slow out of the last 3 calls", vm.LatencyAnomaliesCountDisplay);

        store.Clear();
        Assert.Null(vm.SelectedDispatch);
        Assert.Equal("—", vm.TtfsDisplay);
        Assert.Equal(string.Empty, vm.LlmLastCallMetrics);
    }

    [Fact]
    public async Task TaskDetailsPreserveSelectionOnRefreshAndClearWhenSessionEnds()
    {
        SystemHealthTelemetryStore.Instance.Clear();
        var repository = new EphemeralInMemorySessionRepository();
        var task = new TaskRecord
        {
            Id = Guid.NewGuid(), SessionId = Guid.NewGuid(), Sequence = 1, Title = "Update parser",
            ModelName = "model", ProfileName = "Primary", DurationMs = 9_500, ErrorMessage = "Run error",
            LlmCalls = new[] { new TaskLlmCallRecord("Phase 1", "Backup", "second-model", null, "tools",
                true, 2_000, 300, 50, 25, false, "Provider timeout") }
        };
        await repository.SetCurrentSessionIdAsync(task.SessionId);
        await repository.SaveTaskAsync(task);

        using var vm = CreateSystemHealthViewModel(out _, repository: repository);
        await vm.RefreshHealthAsync();
        vm.SelectedRecentTask = Assert.Single(vm.RecentTasks);
        Assert.Contains("Primary / model", vm.SelectedRecentTask.DetailText);
        Assert.Equal("Run error", vm.SelectedRecentTask.IssueText);
        Assert.Contains("Phase 1", vm.SelectedRecentTask.CallDetails);
        Assert.Contains("Backup / second-model", vm.SelectedRecentTask.CallDetails);
        Assert.Contains("Fallback", vm.SelectedRecentTask.CallDetails);
        Assert.Contains("Provider timeout", vm.SelectedRecentTask.CallDetails);

        Guid? opened = null;
        void OnRequested(Guid taskId) => opened = taskId;
        vm.OpenTaskRequested += OnRequested;
        try
        {
            Assert.False(vm.OpenSelectedTaskCommand.CanExecute(null));
            vm.OpenSelectedTaskCommand.Execute(null);
            Assert.Null(opened);
            vm.TaskNavigationAvailable = true;
            Assert.True(vm.OpenSelectedTaskCommand.CanExecute(null));
            vm.OpenSelectedTaskCommand.Execute(null);
            Assert.Equal(task.Id, opened);
        }
        finally
        {
            vm.OpenTaskRequested -= OnRequested;
        }

        await vm.RefreshHealthAsync();
        Assert.Same(Assert.Single(vm.RecentTasks), vm.SelectedRecentTask);
        await repository.SetCurrentSessionIdAsync(null);
        await vm.RefreshHealthAsync();
        Assert.Null(vm.SelectedRecentTask);
        Assert.Empty(vm.RecentTasks);
        Assert.Equal("No current session", vm.LedgerScopeDisplay);
    }

    [Fact]
    public async Task ContextLedgerShowsActualPathsAndPrioritizesUnresolvedFiles()
    {
        var store = SystemHealthTelemetryStore.Instance;
        store.Clear();
        store.RecordPhase1ContextOutcomes(new[]
        {
            new Phase1ContextFileOutcome("loaded.ts", "/workspace/src/loaded.ts", Phase1ContextFileStatus.Loaded),
            new Phase1ContextFileOutcome("existing.ts", "/workspace/src/existing.ts", Phase1ContextFileStatus.ReadFailed),
            new Phase1ContextFileOutcome("unknown.ts", null, Phase1ContextFileStatus.Unresolved)
        });

        using var vm = CreateSystemHealthViewModel(out var clipboard);
        await vm.RefreshHealthAsync();
        Assert.Equal(new[] { "Unresolved", "Read failed", "Loaded" }, vm.RecentMissingFiles.Select(row => row.StatusText));
        Assert.Equal("/workspace/src/loaded.ts", vm.RecentMissingFiles[2].WorkspacePath);
        await vm.CopyDiagnosticBundleAsync();
        Assert.Contains("/workspace/src/loaded.ts", await clipboard.GetTextAsync());
    }

    private sealed class DummyLogAnalysisDialogService : ILogAnalysisDialogService
    {
        public void ShowDialog(LogAnalysisResult result)
        {
        }
    }
}
