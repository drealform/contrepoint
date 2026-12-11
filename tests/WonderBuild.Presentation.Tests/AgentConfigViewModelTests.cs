using System.ComponentModel;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

public sealed class AgentConfigViewModelTests
{
    private sealed class FakeExclusionRepo : IWorkspaceExclusionRepository
    {
        private readonly Dictionary<string, WorkspaceExclusionRecord> _records = new(StringComparer.OrdinalIgnoreCase);

        public WorkspaceExclusionRecord Record
        {
            get => _records.TryGetValue("default", out var r) ? r : new WorkspaceExclusionRecord { Id = "default" };
            set => _records[value.Id] = value;
        }

        public FakeExclusionRepo()
        {
            _records["default"] = new WorkspaceExclusionRecord
            {
                Id = "default",
                Scopes = new List<WorkspaceScopeDefinition>
                {
                    new() { Name = "Hands", FolderPatterns = new List<string> { "WonderBuild.Hands/**" } },
                    new() { Name = "Core", FolderPatterns = new List<string> { "src/Core/**" } }
                }
            };
        }

        public Task<WorkspaceExclusionRecord> GetExclusionsAsync(string workspaceKey, string? workspaceRoot = null, CancellationToken ct = default)
        {
            if (!_records.TryGetValue(workspaceKey, out var record))
            {
                record = new WorkspaceExclusionRecord
                {
                    Id = workspaceKey,
                    WorkspaceRoot = workspaceRoot
                };
                _records[workspaceKey] = record;
            }
            return Task.FromResult(record);
        }

        public Task SaveExclusionsAsync(WorkspaceExclusionRecord record, CancellationToken ct = default)
        {
            _records[record.Id] = record;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<WorkspaceExclusionRecord>> ListWorkspaceExclusionsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<WorkspaceExclusionRecord>>(_records.Values.ToList());
    }

    private sealed class FakePeripheralSync : IPeripheralSyncCoordinator
    {
        private string? _workspaceKey = "default";
        private string? _workspaceRootPath = "C:/Dev/Test";

        public IEditorPeripheral Peripheral => throw new NotImplementedException();
        public bool IsConnected => true;
        public string ConnectionStatus => "Connected";
        public string ActiveFilePath => "test.cs";
        public int ActiveFileVersion => 1;
        public string? WorkspaceName => "Test";

        public string? WorkspaceRootPath
        {
            get => _workspaceRootPath;
            set
            {
                _workspaceRootPath = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(WorkspaceRootPath)));
            }
        }

        public string? WorkspaceKey
        {
            get => _workspaceKey;
            set
            {
                _workspaceKey = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(WorkspaceKey)));
            }
        }

        public event Action<MutationStatusEventPayload>? MutationStatusReceived { add { } remove { } }
        public event Action<MutationDisarmedEventPayload>? MutationDisarmed { add { } remove { } }
        public event Action? HostDisconnected { add { } remove { } }
        public event PropertyChangedEventHandler? PropertyChanged;

        public Task StartAsync(int timeoutMs = 2500, CancellationToken ct = default) => Task.CompletedTask;
        public Task RefreshWorkspaceInfoAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static AgentConfigViewModel NewVm(FakeExclusionRepo repo, FakePeripheralSync? peripheral = null)
    {
        var settings = TestSettings.NewManager();
        return new(new AgentProfileService(new LlmServiceFactory(settings), settings), settings, repo, peripheral);
    }

    [Fact]
    public async Task GetActiveScopePatterns_ReturnsNull_WhenEmptyOrCleared()
    {
        var repo = new FakeExclusionRepo();
        using var vm = NewVm(repo);

        await vm.RefreshScopesAsync();

        Assert.Equal(2, vm.AvailableScopes.Count);
        Assert.Equal("Scope: ALL", vm.SelectedScopesDisplay);
        Assert.Null(vm.GetActiveScopePatterns());

        // Clear all explicitly
        vm.ClearAllScopes();
        Assert.Equal("Scope: ALL", vm.SelectedScopesDisplay);
        Assert.Null(vm.GetActiveScopePatterns());
    }

    [Fact]
    public async Task GetActiveScopePatterns_WhenTwoScopesOverlap_ReturnsDeduplicatedUnionOfPatterns()
    {
        var repo = new FakeExclusionRepo
        {
            Record = new WorkspaceExclusionRecord
            {
                Id = "default",
                Scopes = new List<WorkspaceScopeDefinition>
                {
                    new() { Name = "Core", FolderPatterns = new List<string> { "src/Core/**", "src/Core.Llm/**" } },
                    new() { Name = "LlmStack", FolderPatterns = new List<string> { "src/Core.Llm/**", "src/Core.Orchestration/**" } }
                }
            }
        };
        using var vm = NewVm(repo);

        await vm.RefreshScopesAsync();

        // Select both scopes that share "src/Core.Llm/**"
        vm.AvailableScopes[0].IsSelected = true;
        vm.AvailableScopes[1].IsSelected = true;

        Assert.Equal("Scope: Core, LlmStack", vm.SelectedScopesDisplay);

        var patterns = vm.GetActiveScopePatterns();
        Assert.NotNull(patterns);
        // Union should contain 3 distinct patterns, with "src/Core.Llm/**" only once
        Assert.Equal(3, patterns!.Count);
        Assert.Contains("src/Core/**", patterns);
        Assert.Contains("src/Core.Llm/**", patterns);
        Assert.Contains("src/Core.Orchestration/**", patterns);
    }

    [Fact]
    public void QuickMode_DefaultsToFalse_AndReflectsSettings()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "wb_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var settingsMgr = new UserSettingsManager(tempDir);
            var repo = new FakeExclusionRepo();
            var llmFactory = new LlmServiceFactory(settingsMgr);
            using var vm = new AgentConfigViewModel(new AgentProfileService(llmFactory, settingsMgr), settingsMgr, repo);

            settingsMgr.Current.IsQuickMode = true;
            vm.RefreshFromSettings();
            Assert.True(vm.IsQuickMode);

            settingsMgr.Current.IsQuickMode = false;
            vm.RefreshFromSettings();
            Assert.False(vm.IsQuickMode);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void PromptType_DefaultsToTask_AndSwitchesEasily()
    {
        var repo = new FakeExclusionRepo();
        using var vm = NewVm(repo);

        Assert.Equal(PromptType.Task, vm.SelectedPromptType);
        Assert.True(vm.IsTaskSelected);
        Assert.False(vm.IsAskSelected);

        // Switch via command
        vm.SelectAskMode();
        Assert.Equal(PromptType.Ask, vm.SelectedPromptType);
        Assert.False(vm.IsTaskSelected);
        Assert.True(vm.IsAskSelected);

        vm.SelectTaskMode();
        Assert.Equal(PromptType.Task, vm.SelectedPromptType);
        Assert.True(vm.IsTaskSelected);
        Assert.False(vm.IsAskSelected);

        // Switch via property setter
        vm.IsAskSelected = true;
        Assert.Equal(PromptType.Ask, vm.SelectedPromptType);
        Assert.False(vm.IsTaskSelected);
        Assert.True(vm.IsAskSelected);

        vm.SelectPlanMode();
        Assert.Equal(PromptType.Plan, vm.SelectedPromptType);
        Assert.True(vm.IsPlanSelected);
        Assert.False(vm.IsAskSelected);
    }

    [Fact]
    public void CyclePromptType_GoesTaskBugAskPlanAndBack()
    {
        using var vm = NewVm(new FakeExclusionRepo());

        vm.CyclePromptType();
        Assert.Equal(PromptType.Bug, vm.SelectedPromptType);
        vm.CyclePromptType();
        Assert.Equal(PromptType.Ask, vm.SelectedPromptType);
        vm.CyclePromptType();
        Assert.Equal(PromptType.Plan, vm.SelectedPromptType);
        vm.CyclePromptType();
        Assert.Equal(PromptType.Task, vm.SelectedPromptType);
    }

    [Theory]
    [InlineData("Plan", PromptType.Plan)]
    [InlineData("ask", PromptType.Ask)]
    [InlineData("Task", PromptType.Task)]
    [InlineData("Bug", PromptType.Bug)]
    [InlineData("Unknown", PromptType.Task)]
    [InlineData("", PromptType.Task)]
    [InlineData(null, PromptType.Task)]
    public void The_last_prompt_mode_is_restored_or_falls_back_to_Task(string? saved, PromptType expected) =>
        Assert.Equal(expected, AgentConfigViewModel.RestoreLastPromptType(saved));

    [Fact]
    public void The_toggle_lists_Plan_first()
    {
        using var vm = NewVm(new FakeExclusionRepo());

        Assert.Equal(new[] { PromptType.Plan, PromptType.Task, PromptType.Bug, PromptType.Ask }, vm.AvailablePromptTypes);
    }

    [Fact]
    public void SelectedPromptType_AcceptsBugInTheToggle()
    {
        using var vm = NewVm(new FakeExclusionRepo());

        vm.SelectBugMode();

        Assert.Equal(PromptType.Bug, vm.SelectedPromptType);
        Assert.True(vm.IsBugSelected);
        Assert.False(vm.IsTaskSelected);
        Assert.True(vm.SelectBugModeCommand.CanExecute(null));
    }

    [Fact]
    public async Task RefreshScopesAsync_RestoresPreviouslySelectedScopes_FromRepository()
    {
        var repo = new FakeExclusionRepo();
        repo.Record = repo.Record with
        {
            SelectedScopeNames = new List<string> { "Hands" }
        };
        using var vm = NewVm(repo);

        await vm.RefreshScopesAsync();

        Assert.Equal(2, vm.AvailableScopes.Count);
        Assert.True(vm.AvailableScopes[0].IsSelected);
        Assert.False(vm.AvailableScopes[1].IsSelected);
        Assert.Equal("Scope: Hands", vm.SelectedScopesDisplay);

        var patterns = vm.GetActiveScopePatterns();
        Assert.NotNull(patterns);
        Assert.Single(patterns!);
        Assert.Equal("WonderBuild.Hands/**", patterns![0]);
    }

    [Fact]
    public async Task TogglingScopeSelection_PersistsToRepository()
    {
        var repo = new FakeExclusionRepo();
        using var vm = NewVm(repo);

        await vm.RefreshScopesAsync();
        Assert.Empty(repo.Record.SelectedScopeNames);

        // Select "Core"
        vm.AvailableScopes[1].IsSelected = true;
        // Wait for async persistence to finish
        await vm.SaveSelectedScopesAsync();

        Assert.Single(repo.Record.SelectedScopeNames);
        Assert.Equal("Core", repo.Record.SelectedScopeNames[0]);

        // Deselect "Core"
        vm.AvailableScopes[1].IsSelected = false;
        await vm.SaveSelectedScopesAsync();

        Assert.Empty(repo.Record.SelectedScopeNames);
    }

    [Fact]
    public async Task SelectAllAndClearAllCommands_PersistToRepository()
    {
        var repo = new FakeExclusionRepo();
        using var vm = NewVm(repo);

        await vm.RefreshScopesAsync();

        vm.SelectAllScopes();
        await vm.SaveSelectedScopesAsync();

        Assert.Equal(2, repo.Record.SelectedScopeNames.Count);
        Assert.Contains("Hands", repo.Record.SelectedScopeNames);
        Assert.Contains("Core", repo.Record.SelectedScopeNames);

        vm.ClearAllScopes();
        await vm.SaveSelectedScopesAsync();

        Assert.Empty(repo.Record.SelectedScopeNames);
    }

    [Fact]
    public async Task PerWorkspace_DifferentWorkspacesMaintainIndependentSelections()
    {
        var repo = new FakeExclusionRepo();
        await repo.SaveExclusionsAsync(new WorkspaceExclusionRecord
        {
            Id = "WS_ALPHA",
            Scopes = new List<WorkspaceScopeDefinition>
            {
                new() { Name = "AlphaScope", FolderPatterns = new List<string> { "alpha/**" } }
            },
            SelectedScopeNames = new List<string> { "AlphaScope" }
        });

        await repo.SaveExclusionsAsync(new WorkspaceExclusionRecord
        {
            Id = "WS_BETA",
            Scopes = new List<WorkspaceScopeDefinition>
            {
                new() { Name = "BetaScope1", FolderPatterns = new List<string> { "beta1/**" } },
                new() { Name = "BetaScope2", FolderPatterns = new List<string> { "beta2/**" } }
            },
            SelectedScopeNames = new List<string> { "BetaScope2" }
        });

        var peripheral = new FakePeripheralSync { WorkspaceKey = "WS_ALPHA" };
        using var vm = NewVm(repo, peripheral);

        await vm.RefreshScopesAsync();

        Assert.Single(vm.AvailableScopes);
        Assert.Equal("AlphaScope", vm.AvailableScopes[0].Name);
        Assert.True(vm.AvailableScopes[0].IsSelected);
        Assert.Equal("Scope: AlphaScope", vm.SelectedScopesDisplay);

        // Switch workspace to WS_BETA
        peripheral.WorkspaceKey = "WS_BETA";
        // Allow event handler to trigger RefreshScopesAsync
        await vm.RefreshScopesAsync();

        Assert.Equal(2, vm.AvailableScopes.Count);
        Assert.Equal("BetaScope1", vm.AvailableScopes[0].Name);
        Assert.False(vm.AvailableScopes[0].IsSelected);
        Assert.Equal("BetaScope2", vm.AvailableScopes[1].Name);
        Assert.True(vm.AvailableScopes[1].IsSelected);
        Assert.Equal("Scope: BetaScope2", vm.SelectedScopesDisplay);
    }
}
