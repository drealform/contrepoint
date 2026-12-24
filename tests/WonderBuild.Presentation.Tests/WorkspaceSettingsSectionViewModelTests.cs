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

        /// <summary>Set: each save waits for it before it stores the record.</summary>
        public TaskCompletionSource? HoldSaves { get; set; }

        public bool FailSaves { get; set; }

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

        public async Task SaveExclusionsAsync(WorkspaceExclusionRecord record, CancellationToken ct = default)
        {
            SaveCallCount++;
            if (HoldSaves is { } hold) await hold.Task;
            if (FailSaves) throw new System.IO.IOException("disk full");
            _store[record.Id] = record;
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
    public async Task A_failed_save_is_reported_and_not_only_logged()
    {
        var repo = new FakeExclusionRepo { FailSaves = true };
        var vm = new WorkspaceSettingsSectionViewModel(repo);
        await vm.InitializeAsync();

        var error = await Assert.ThrowsAsync<SettingsSaveException>(() => vm.SaveSecretsOrSideEffectsAsync());

        Assert.Contains("exclusions and scopes", error.Message);
        Assert.Contains("disk full", error.Message);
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
    public async Task The_fold_limit_loads_is_kept_in_range_persists_reaches_the_outline_source_and_resets()
    {
        var repo = new FakeExclusionRepo();
        await repo.SaveExclusionsAsync(new WorkspaceExclusionRecord { Id = "default", MaxListedFilesPerFolder = 750 });
        var source = new WonderBuild.Core.Orchestration.PromptCache.Sources.WorkspaceSymbolContextSource(null);
        var vm = new WorkspaceSettingsSectionViewModel(repo, astSource: source);
        await vm.InitializeAsync();

        Assert.Equal(750, vm.MaxListedFilesPerFolder);

        vm.MaxListedFilesPerFolder = 10;
        Assert.Equal(WorkspaceExclusionRecord.MinMaxListedFilesPerFolder, vm.MaxListedFilesPerFolder);
        vm.MaxListedFilesPerFolder = 5_000_000;
        Assert.Equal(WorkspaceExclusionRecord.MaxMaxListedFilesPerFolder, vm.MaxListedFilesPerFolder);
        vm.MaxListedFilesPerFolder = 0;
        Assert.Equal(WorkspaceExclusionRecord.DefaultMaxListedFilesPerFolder, vm.MaxListedFilesPerFolder);

        vm.MaxListedFilesPerFolder = 2_000;
        await vm.SaveSecretsOrSideEffectsAsync();

        Assert.Equal(2_000, (await repo.GetExclusionsAsync("default")).MaxListedFilesPerFolder);
        Assert.Equal(2_000, source.MaxListedFilesPerFolder); // a map folded at 750 is now out of date

        vm.ResetDefaults();
        Assert.Equal(500, vm.MaxListedFilesPerFolder);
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

    [Fact]
    public async Task Core_knowledge_files_are_listed_with_their_size_added_removed_and_saved_for_the_workspace()
    {
        string root = Path.Combine(Path.GetTempPath(), "wb-knowledge-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "docs"));
        try
        {
            File.WriteAllText(Path.Combine(root, "AGENTS.md"), "Use tabs.");
            File.WriteAllText(Path.Combine(root, "docs", "style.md"), "Short names.");
            var repo = new FakeExclusionRepo();
            await repo.SaveExclusionsAsync(new WorkspaceExclusionRecord { Id = "ws", WorkspaceRoot = root, CoreKnowledgeFiles = { "docs/old.md" } });
            var vm = new WorkspaceSettingsSectionViewModel(repo);
            await vm.InitializeAsync();
            vm.SelectedWorkspace = vm.KnownWorkspaces.Single(w => w.Key == "ws");
            await vm.KnowledgeRefresh;

            Assert.Equal(new[] { "AGENTS.md", "docs/old.md" }, vm.KnowledgeFiles.Select(f => f.Path));
            Assert.Equal((false, false), (vm.KnowledgeFiles[0].CanRemove, vm.KnowledgeFiles[0].IsProblem));
            Assert.EndsWith("tokens · automatic", vm.KnowledgeFiles[0].Detail);
            Assert.Equal("Not sent: not found", vm.KnowledgeFiles[1].Detail);

            vm.NewKnowledgeFileText = Path.Combine(root, "docs", "style.md"); // as the file picker gives it
            vm.AddKnowledgeFile();
            vm.NewKnowledgeFileText = "agents.md"; // sent already
            vm.AddKnowledgeFile();
            await vm.KnowledgeRefresh;
            vm.KnowledgeFiles.Single(f => f.Path == "docs/old.md").RemoveCommand!.Execute(null);
            await vm.KnowledgeRefresh;

            Assert.Equal(new[] { "AGENTS.md", "docs/style.md" }, vm.KnowledgeFiles.Select(f => f.Path));
            Assert.StartsWith("Total: about ", vm.KnowledgeTotalText);
            Assert.Equal(new[] { "docs/old.md" }, (await repo.GetExclusionsAsync("ws")).CoreKnowledgeFiles); // not before Save
            await vm.SaveSecretsOrSideEffectsAsync();
            Assert.Equal(new[] { "docs/style.md" }, (await repo.GetExclusionsAsync("ws")).CoreKnowledgeFiles);

            // An answer given in an editor leaves the list as it is, and the host reads it from there.
            var store = new WonderBuild.Presentation.Services.WorkspaceChoiceStore(repo);
            var key = WonderBuild.Core.Ipc.WorkspaceInfoPayload.ComputeWorkspaceKey(root)!;
            await repo.SaveExclusionsAsync((await repo.GetExclusionsAsync("ws")) with { Id = key });
            await store.SaveAsync(root, new WonderBuild.Hands.Host.Workspace.WorkspaceChoices(HarnessNoticeDismissed: true), CancellationToken.None);
            Assert.Equal(new[] { "docs/style.md" }, (await store.LoadAsync(root, CancellationToken.None)).CoreKnowledgeFiles);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task The_repository_choice_made_in_an_editor_is_shown_kept_on_save_and_reset_at_once()
    {
        var repo = new FakeExclusionRepo();
        await repo.SaveExclusionsAsync(new WorkspaceExclusionRecord { Id = "default", UseRepositoryKnowledge = true, HarnessKnowledgeNoticeDismissed = true });
        var vm = new WorkspaceSettingsSectionViewModel(repo);
        await vm.InitializeAsync();

        Assert.True(vm.HasRepositoryChoice);
        Assert.Contains("knowledge files are sent", vm.RepositoryChoiceText);

        vm.Exclusions.Add("more/**");
        await vm.SaveSecretsOrSideEffectsAsync();
        var saved = await repo.GetExclusionsAsync("default");
        Assert.True(saved.UseRepositoryKnowledge); // the settings window does not edit the editor's answers
        Assert.True(saved.HarnessKnowledgeNoticeDismissed);

        await vm.ResetRepositoryChoiceAsync();

        var reset = await repo.GetExclusionsAsync("default");
        Assert.False(reset.UseRepositoryKnowledge);
        Assert.False(reset.RepositoryWarningOff);
        Assert.True(reset.HarnessKnowledgeNoticeDismissed); // not part of the repository choice
        Assert.Contains("more/**", reset.Exclusions);
        Assert.False(vm.HasRepositoryChoice);
    }

    [Fact]
    public async Task A_repository_reset_finishing_after_a_workspace_switch_leaves_the_new_choice_shown_and_a_second_click_meanwhile_does_nothing()
    {
        var repo = new FakeExclusionRepo();
        await repo.SaveExclusionsAsync(new WorkspaceExclusionRecord { Id = "default", UseRepositoryKnowledge = true });
        await repo.SaveExclusionsAsync(new WorkspaceExclusionRecord { Id = "other", RepositoryWarningOff = true });
        var vm = new WorkspaceSettingsSectionViewModel(repo);
        await vm.InitializeAsync();
        Assert.Equal("default", vm.CurrentWorkspaceKey);
        int saves = repo.SaveCallCount;
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        repo.HoldSaves = hold;

        var reset = vm.ResetRepositoryChoiceAsync();
        Task second = vm.ResetRepositoryChoiceAsync();
        Assert.True(second.IsCompleted);
        vm.SelectedWorkspace = Assert.Single(vm.KnownWorkspaces, w => w.Key == "other");
        Assert.Contains("not to be told again", vm.RepositoryChoiceText);

        hold.SetResult();
        await reset;

        Assert.Equal(saves + 1, repo.SaveCallCount);
        Assert.False((await repo.GetExclusionsAsync("default")).UseRepositoryKnowledge);
        Assert.True(vm.HasRepositoryChoice); // the workspace shown now keeps its own choice
        Assert.Contains("not to be told again", vm.RepositoryChoiceText);
    }

    [Fact]
    public void A_fold_number_kept_at_the_value_it_already_had_is_still_announced_so_the_box_shows_it()
    {
        var vm = new WorkspaceSettingsSectionViewModel();
        vm.MaxListedFilesPerFolder = WorkspaceExclusionRecord.MinMaxListedFilesPerFolder;
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.MaxListedFilesPerFolder = WorkspaceExclusionRecord.MinMaxListedFilesPerFolder - 1;
        Assert.Equal(new[] { nameof(WorkspaceSettingsSectionViewModel.MaxListedFilesPerFolder) }, raised);
        Assert.Equal(WorkspaceExclusionRecord.MinMaxListedFilesPerFolder, vm.MaxListedFilesPerFolder);

        raised.Clear();
        vm.MaxListedFilesPerFolder = WorkspaceExclusionRecord.MinMaxListedFilesPerFolder;
        Assert.Empty(raised);
    }

    [Fact]
    public async Task The_in_app_hosts_answers_are_kept_in_the_workspaces_record()
    {
        var repo = new FakeExclusionRepo();
        var store = new WonderBuild.Presentation.Services.WorkspaceChoiceStore(repo);
        const string root = @"C:\Dev\Repo\src\App";
        string key = WonderBuild.Core.Ipc.WorkspaceInfoPayload.ComputeWorkspaceKey(root)!;

        Assert.Equal(WonderBuild.Hands.Host.Workspace.WorkspaceChoices.None, await store.LoadAsync(root, CancellationToken.None));

        await store.SaveAsync(root, new WonderBuild.Hands.Host.Workspace.WorkspaceChoices(RepositoryWarningOff: true), CancellationToken.None);

        var record = await repo.GetExclusionsAsync(key);
        Assert.True(record.RepositoryWarningOff);
        Assert.Equal(root, record.WorkspaceRoot);
        Assert.Equal(new WonderBuild.Hands.Host.Workspace.WorkspaceChoices(RepositoryWarningOff: true), await store.LoadAsync("C:/Dev/Repo/src/App/", CancellationToken.None));
    }
}
