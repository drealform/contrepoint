using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.ViewModels.Settings;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public sealed class WorkspaceSettingsSectionViewModelTests
{
    private sealed class FakeExclusionRepo : IWorkspaceExclusionRepository
    {
        private readonly Dictionary<string, WorkspaceExclusionRecord> _store = new();
        public bool FailNextGet { get; set; }
        public int SaveCallCount { get; private set; }

        public Task<WorkspaceExclusionRecord> GetExclusionsAsync(string workspaceKey, string? workspaceRoot = null, CancellationToken ct = default)
        {
            if (FailNextGet)
            {
                FailNextGet = false;
                throw new InvalidOperationException("Simulated LiteDB read failure");
            }

            if (!_store.TryGetValue(workspaceKey, out var record))
            {
                record = new WorkspaceExclusionRecord
                {
                    Id = workspaceKey,
                    WorkspaceRoot = workspaceRoot,
                    Exclusions = WorkspaceExclusionDefaults.CreateDefaultList(),
                    UpdatedAtUtc = DateTime.UtcNow
                };
                _store[workspaceKey] = record;
            }
            return Task.FromResult(record);
        }

        public Task SaveExclusionsAsync(WorkspaceExclusionRecord record, CancellationToken ct = default)
        {
            SaveCallCount++;
            _store[record.Id] = record;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<WorkspaceExclusionRecord>> ListWorkspaceExclusionsAsync(CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<WorkspaceExclusionRecord>>(new List<WorkspaceExclusionRecord>(_store.Values));
        }
    }

    private sealed class FakeFileFolderPicker : IFileFolderPickerService
    {
        public string? PickedFile { get; set; }
        public string? PickedFolder { get; set; }

        public Task<string?> PickFileAsync(string? initialDirectory = null, string? title = null, CancellationToken ct = default) =>
            Task.FromResult(PickedFile);

        public Task<string?> PickFolderAsync(string? initialDirectory = null, string? title = null, CancellationToken ct = default) =>
            Task.FromResult(PickedFolder);
    }

    [Fact]
    public async Task InitializeAsync_LoadsExclusionsFromRepository()
    {
        var repo = new FakeExclusionRepo();
        var vm = new WorkspaceSettingsSectionViewModel(repo);

        await vm.InitializeAsync();

        Assert.NotEmpty(vm.Exclusions);
        Assert.Contains("**/bin/**", vm.Exclusions);
    }

    [Fact]
    public async Task AddAndRemoveExclusion_UpdatesPatterns()
    {
        var repo = new FakeExclusionRepo();
        var vm = new WorkspaceSettingsSectionViewModel(repo);
        await vm.InitializeAsync();

        vm.NewExclusionText = @"src\legacy\old.js";
        vm.AddExclusion();

        Assert.Contains("src/legacy/old.js", vm.Exclusions);
        Assert.Equal(string.Empty, vm.NewExclusionText);

        vm.SelectedExclusion = "src/legacy/old.js";
        vm.RemoveExclusion();
        Assert.DoesNotContain("src/legacy/old.js", vm.Exclusions);
    }

    [Fact]
    public async Task PickFileAndAddAsync_FormatsRelativeToWorkspace()
    {
        var repo = new FakeExclusionRepo();
        var picker = new FakeFileFolderPicker
        {
            PickedFile = "C:/Dev/MyApp/src/Generated/File.cs"
        };
        var vm = new WorkspaceSettingsSectionViewModel(repo, fileFolderPicker: picker);
        await vm.InitializeAsync();
        vm.SelectedWorkspace = new WorkspaceOptionItem("test", "Test", "C:/Dev/MyApp");

        await vm.PickFileAndAddAsync();

        Assert.Contains("src/Generated/File.cs", vm.Exclusions);
    }

    [Fact]
    public async Task SaveSecretsOrSideEffectsAsync_PersistsToRepository()
    {
        var repo = new FakeExclusionRepo();
        var vm = new WorkspaceSettingsSectionViewModel(repo);
        await vm.InitializeAsync();

        vm.Exclusions.Clear();
        vm.Exclusions.Add("custom-pattern");
        await vm.SaveSecretsOrSideEffectsAsync();

        var stored = await repo.GetExclusionsAsync(vm.CurrentWorkspaceKey!);
        Assert.Single(stored.Exclusions);
        Assert.Equal("custom-pattern", stored.Exclusions[0]);
    }

    [Fact]
    public async Task LargeAstTokenThreshold_PersistsAndResets()
    {
        var repo = new FakeExclusionRepo();
        var vm = new WorkspaceSettingsSectionViewModel(repo);
        await vm.InitializeAsync();

        Assert.Equal(25_000, vm.LargeAstTokenThreshold);

        vm.LargeAstTokenThreshold = 40_000;
        await vm.SaveSecretsOrSideEffectsAsync();

        var stored = await repo.GetExclusionsAsync(vm.CurrentWorkspaceKey!);
        Assert.Equal(40_000, stored.LargeAstTokenThreshold);

        vm.ResetDefaults();
        Assert.Equal(25_000, vm.LargeAstTokenThreshold);
    }

    [Fact]
    public async Task AddScope_And_RemoveScope_UpdatesCollectionAndPersists()
    {
        var repo = new FakeExclusionRepo();
        var vm = new WorkspaceSettingsSectionViewModel(repo);
        await vm.InitializeAsync();

        vm.NewScopeName = "Core";
        vm.NewScopePatterns = "src/Core/**, src/Abstractions/**";
        vm.AddScope();

        Assert.Single(vm.Scopes);
        Assert.Equal("Core", vm.Scopes[0].Name);
        var patterns = vm.Scopes[0].ParsePatterns();
        Assert.Equal(2, patterns.Count);
        Assert.Contains("src/Core/**", patterns);

        await vm.SaveSecretsOrSideEffectsAsync();

        var stored = await repo.GetExclusionsAsync(vm.CurrentWorkspaceKey!);
        Assert.Single(stored.Scopes);
        Assert.Equal("Core", stored.Scopes[0].Name);

        // Remove scope
        vm.SelectedScope = vm.Scopes[0];
        vm.RemoveScope();
        Assert.Empty(vm.Scopes);
    }

    [Fact]
    public async Task ScopeEditWorkflow_UpdatesInPlaceOrClearsSelection()
    {
        var repo = new FakeExclusionRepo();
        var vm = new WorkspaceSettingsSectionViewModel(repo);
        await vm.InitializeAsync();

        vm.NewScopeName = "Core";
        vm.NewScopePatterns = "src/Core/**";
        vm.AddScope();

        // Select the scope for editing
        vm.SelectedScope = vm.Scopes[0];
        Assert.True(vm.IsEditingScope);
        Assert.Equal("Update Scope", vm.ScopeActionText);

        // Clear edit resets selection
        vm.ClearScopeEdit();
        Assert.Null(vm.SelectedScope);
        Assert.False(vm.IsEditingScope);
        Assert.Equal("Add Scope", vm.ScopeActionText);

        // Select again and update
        vm.SelectedScope = vm.Scopes[0];
        vm.NewScopeName = "CoreBackend";
        vm.NewScopePatterns = "src/Core/**, src/Core.Llm/**";
        vm.AddScope();

        Assert.Single(vm.Scopes);
        Assert.Equal("CoreBackend", vm.Scopes[0].Name);
        Assert.Equal("src/Core/**, src/Core.Llm/**", vm.Scopes[0].FolderPatternsText);
        Assert.Null(vm.SelectedScope);
    }

    [Fact]
    public async Task PickScopeFolderAsync_AppendsRelativePatternsWithoutDuplicates()
    {
        var repo = new FakeExclusionRepo();
        var picker = new FakeFileFolderPicker
        {
            PickedFolder = "C:/Dev/MyApp/src/WonderBuild.Core"
        };
        var vm = new WorkspaceSettingsSectionViewModel(repo, fileFolderPicker: picker);
        await vm.InitializeAsync();
        vm.SelectedWorkspace = new WorkspaceOptionItem("test", "Test", "C:/Dev/MyApp");

        // First pick
        await vm.PickScopeFolderAsync();
        Assert.Equal("Core", vm.NewScopeName);
        Assert.Equal("src/WonderBuild.Core/**", vm.NewScopePatterns);

        // Second pick - different folder
        picker.PickedFolder = "C:/Dev/MyApp/src/WonderBuild.Core.Llm";
        await vm.PickScopeFolderAsync();
        Assert.Equal("Core", vm.NewScopeName);
        Assert.Equal("src/WonderBuild.Core/**, src/WonderBuild.Core.Llm/**", vm.NewScopePatterns);

        // Third pick - duplicate folder should be ignored
        picker.PickedFolder = "C:/Dev/MyApp/src/WonderBuild.Core";
        await vm.PickScopeFolderAsync();
        Assert.Equal("src/WonderBuild.Core/**, src/WonderBuild.Core.Llm/**", vm.NewScopePatterns);
    }

    [Fact]
    public async Task Failed_exclusions_load_does_not_overwrite_stored_exclusions_or_scopes_on_save()
    {
        var repo = new FakeExclusionRepo();
        await repo.SaveExclusionsAsync(new WorkspaceExclusionRecord
        {
            Id = "default",
            Exclusions = new List<string> { "custom-keep/**" },
            Scopes = new List<WorkspaceScopeDefinition>
            {
                new() { Name = "Core", FolderPatterns = new List<string> { "src/Core/**" } }
            },
            SelectedScopeNames = new List<string> { "Core" }
        });
        int initialSaves = repo.SaveCallCount;

        repo.FailNextGet = true;
        var vm = new WorkspaceSettingsSectionViewModel(repo);
        await vm.InitializeAsync();

        Assert.NotNull(vm.LoadError);
        Assert.Empty(vm.Scopes);

        await vm.SaveSecretsOrSideEffectsAsync();
        Assert.Equal(initialSaves, repo.SaveCallCount);

        var stored = await repo.GetExclusionsAsync("default");
        Assert.Equal(new[] { "custom-keep/**" }, stored.Exclusions);
        Assert.Single(stored.Scopes);
        Assert.Equal("Core", stored.Scopes[0].Name);

        // Once reloaded cleanly, saving works again.
        await vm.InitializeAsync();
        Assert.Null(vm.LoadError);
        vm.NewExclusionText = "added-after-reload/**";
        vm.AddExclusion();
        await vm.SaveSecretsOrSideEffectsAsync();

        Assert.Equal(initialSaves + 1, repo.SaveCallCount);
        var updated = await repo.GetExclusionsAsync("default");
        Assert.Contains("added-after-reload/**", updated.Exclusions);
    }
}
