using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Tests.TestSupport;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Architecture;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>
/// Code is stamped from the editor's files as they are at the click (a paid map, Still correct), not as the last
/// refresh read them; and the "checking calls" flag ends with a check that was cancelled.
/// </summary>
public sealed class ArchTabFreshInputsTests : ArchTabTestBase
{
    private const string RunAnswer =
        "{\"steps\":[{\"id\":\"step:run\",\"title\":\"Run\",\"behaviorSummary\":\"Runs.\",\"kind\":\"Step\"," +
        "\"anchors\":[{\"relativeFilePath\":\"src/Core/Engine.cs\",\"symbolPath\":\"Engine.Run\"}]}],\"edges\":[]}";

    /// <summary>The sample map after lines were added above Engine.Run: it starts at line 8, not 3.</summary>
    private static WorkspaceSymbolMapPayload MovedMap()
    {
        var sample = CreateSampleSymbolMap();
        return sample with
        {
            Outlines = sample.Outlines.Select(o => o.FilePath == "src/Core/Engine.cs"
                ? new FileSymbolOutline(o.FilePath, new[]
                {
                    new OutlineSymbol("Engine : IDto", "class", 1, 25, new[] { new OutlineSymbol("Run(IDto dto)", "method", 8, 15) })
                })
                : o).ToList()
        };
    }

    [Fact]
    public async Task Map_flow_reads_the_editors_files_again_and_stamps_the_anchors_from_them()
    {
        var calls = new List<string>();
        var harness = CreateHarness(enableArchDag: true, extraction: ExtractionReplying(calls, RunAnswer), profile: TestProfile);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());
        string coreId = ArchSubsystemMembership.For(vm.CurrentArchitecture!, CreateSampleSymbolMap()).OwnerOf("src/Core/Engine.cs")!;
        harness.Peripheral.IsConnected = true;
        harness.Peripheral.SymbolMapSource = _ => Task.FromResult<WorkspaceSymbolMapPayload?>(MovedMap());

        await vm.MapLevel1Async(coreId);

        Assert.Single(calls);
        Assert.Equal(1, harness.Peripheral.SymbolMapCalls);
        var anchor = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!.Steps.Single().SafeAnchors.Single();
        Assert.Equal(8, anchor.LastKnownStartLine);
        Assert.Equal(15, anchor.LastKnownEndLine);
    }

    [Fact]
    public async Task Still_correct_reads_the_editors_files_again_first()
    {
        var (repo, coreId) = await SeedRepoWithEngineStepAsync();
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());
        string stepId = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!.Steps.Single().Id;
        harness.Peripheral.IsConnected = true;
        harness.Peripheral.SymbolMapSource = _ => Task.FromResult<WorkspaceSymbolMapPayload?>(MovedMap());

        ((IArchNodeActions)vm).MarkStepsStillCorrect(coreId, new[] { stepId });
        await vm.PendingReevaluation;

        Assert.Equal(1, harness.Peripheral.SymbolMapCalls);
    }

    private static readonly DateTime ReadAt = new(2026, 1, 10, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// The tab's map is read from the editor at <see cref="ReadAt"/>; every file and folder was last written an hour
    /// before, except those the returned table gives another time.
    /// </summary>
    private static async Task<Dictionary<string, DateTime>> ReadFromEditorAsync(ArchTabViewModel vm, FakeArchPeripheral peripheral)
    {
        var written = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        vm.UtcNow = () => ReadAt;
        vm.LastWriteUtc = path => written.TryGetValue(path, out var at) ? at : ReadAt.AddHours(-1);
        peripheral.IsConnected = true;
        peripheral.SymbolMapSource = _ => Task.FromResult<WorkspaceSymbolMapPayload?>(CreateSampleSymbolMap());
        await vm.RefreshAsync();
        Assert.Equal(1, peripheral.SymbolMapCalls);
        return written;
    }

    [Fact]
    public async Task Still_correct_asks_the_editor_again_only_when_the_steps_file_was_written_since_the_map_was_read()
    {
        var (repo, coreId) = await SeedRepoWithEngineStepAsync();
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        var written = await ReadFromEditorAsync(vm, harness.Peripheral);
        string stepId = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!.Steps.Single().Id;

        // Another file was written since: the step's code is not in it.
        written["C:/FakeRepo/src/Orchestration/Runner.cs"] = ReadAt.AddMinutes(1);
        ((IArchNodeActions)vm).MarkStepsStillCorrect(coreId, new[] { stepId });
        await vm.PendingReevaluation;
        Assert.Equal(1, harness.Peripheral.SymbolMapCalls);

        written["C:/FakeRepo/src/Core/Engine.cs"] = ReadAt.AddMinutes(1);
        ((IArchNodeActions)vm).MarkStepsStillCorrect(coreId, new[] { stepId });
        await vm.PendingReevaluation;
        Assert.Equal(2, harness.Peripheral.SymbolMapCalls);
    }

    [Fact]
    public async Task Map_flow_asks_the_editor_again_only_when_a_file_or_folder_was_written_since_the_map_was_read()
    {
        var calls = new List<string>();
        var harness = CreateHarness(enableArchDag: true, extraction: ExtractionReplying(calls, RunAnswer), profile: TestProfile);
        using var vm = harness.ViewModel;
        var written = await ReadFromEditorAsync(vm, harness.Peripheral);
        string coreId = ArchSubsystemMembership.For(vm.CurrentArchitecture!, CreateSampleSymbolMap()).OwnerOf("src/Core/Engine.cs")!;

        await vm.MapLevel1Async(coreId);
        Assert.Single(calls);
        Assert.Equal(1, harness.Peripheral.SymbolMapCalls);

        // A file the map does not list yet was added: only its folder's time says so.
        written["C:/FakeRepo/src/Core"] = ReadAt.AddMinutes(1);
        await vm.MapLevel1Async(coreId);
        Assert.Equal(2, calls.Count);
        Assert.Equal(2, harness.Peripheral.SymbolMapCalls);
    }

    private static async Task Until(Func<bool> reached)
    {
        for (int i = 0; i < 600 && !reached(); i++) await Task.Delay(50);
        Assert.True(reached(), "The awaited state was not reached in 30 seconds.");
    }

    [Fact]
    public async Task A_call_check_reads_the_editors_files_again_once_when_a_steps_file_was_written_since_the_map_was_read()
    {
        var (repo, coreId) = await SeedRepoWithEngineStepAsync();
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        var written = await ReadFromEditorAsync(vm, harness.Peripheral);
        harness.Peripheral.CallEdgesHandler = _ => new ArchCallEdgesPayload(
            new[] { new ArchCallEdge("src/Orchestration/Runner.cs", "Runner.Execute", "src/Core/Engine.cs", "Engine.Run", 5) },
            Array.Empty<string>());
        written["C:/FakeRepo/src/Core/Engine.cs"] = ReadAt.AddMinutes(1);

        // The check's result is evaluated against the map: the step's file is newer than it, so the files are read first.
        vm.ZoomInSubsystem(coreId);
        await Until(() => harness.Peripheral.SymbolMapCalls == 2 && harness.Peripheral.CallEdgeRequests >= 2 && !vm.IsRunningExactCheck);

        // The clock stands still, so the file still looks newer than the new map: that write was answered already.
        await Task.Delay(300);
        Assert.Equal(2, harness.Peripheral.SymbolMapCalls);
    }

    [Fact]
    public async Task A_complete_call_check_that_finds_no_calls_is_not_asked_again_on_coming_back()
    {
        var (repo, coreId) = await SeedRepoWithEngineStepAsync();
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());
        harness.Peripheral.IsConnected = true;
        harness.Peripheral.CallEdgesHandler = _ => new ArchCallEdgesPayload(Array.Empty<ArchCallEdge>(), Array.Empty<string>());

        vm.ZoomInSubsystem(coreId);
        await Until(() => harness.Peripheral.CallEdgeRequests == 1 && !vm.IsRunningExactCheck);
        vm.NavigateToLevel0();
        vm.ZoomInSubsystem(coreId);
        await Task.Delay(300);

        Assert.Equal(1, harness.Peripheral.CallEdgeRequests);
    }

    [Fact]
    public async Task Leaving_a_flow_while_its_call_check_runs_ends_the_checking_flag()
    {
        var (repo, coreId) = await SeedRepoWithEngineStepAsync();
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Peripheral.IsConnected = true;
        harness.Peripheral.CallEdgesAsyncHandler = async (_, ct) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return new ArchCallEdgesPayload(Array.Empty<ArchCallEdge>(), Array.Empty<string>());
        };

        vm.ZoomInSubsystem(coreId);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(vm.IsRunningExactCheck);
        vm.NavigateToLevel0();

        for (int i = 0; i < 100 && vm.IsRunningExactCheck; i++) await Task.Delay(50);
        Assert.False(vm.IsRunningExactCheck);
    }

    [Fact]
    public async Task A_stored_map_with_bare_step_ids_is_loaded_with_the_project_in_them_and_its_pin_follows()
    {
        // As saved before ids carried their project: "step:engine", pinned by that id.
        var (repo, coreId) = await SeedAsync(CreateSampleSymbolMap(), (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[] { new ArchStepNode("step:engine", core, "Run engine", "Runs") },
            Array.Empty<ArchStepEdge>())) with { SelectedNodeIds = new[] { "step:engine" } });
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;

        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());
        await vm.FlushPendingSavesAsync();

        string stepId = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreId).Level1Graph!.Steps.Single().Id;
        Assert.Equal($"step:{coreId}:engine", stepId);
        Assert.Equal(new[] { stepId }, vm.CurrentArchitecture.SelectedNodeIds);
        Assert.Equal(new[] { stepId }, harness.Bridge.PinnedArchNodeIds);
        // Saved in the new form, so the next load has nothing to rewrite.
        Assert.Equal(stepId, harness.Repo.LastSaved!.Subsystems.Single(s => s.Id == coreId).Level1Graph!.Steps.Single().Id);
    }
}
