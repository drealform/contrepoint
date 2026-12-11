using WonderBuild.Architecture;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Architecture;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>Editor on an anchor whose file was moved outside the app (the map still names the old path).</summary>
public sealed partial class ArchTabShellTests : ArchTabTestBase
{
    private static FileSymbolOutline EngineOutline(string path) =>
        new(path, new[] { new OutlineSymbol("Engine", "class", 1, 20, new[] { new OutlineSymbol("Run()", "method", 3, 10) }) });

    [Fact]
    public void A_moved_file_is_found_by_its_name_and_symbol_else_under_its_old_folder()
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            EngineOutline("src/Core/Anchors/Engine.cs"),
            // Same name, but without the symbol.
            new FileSymbolOutline("src/Other/Engine.cs", new[] { new OutlineSymbol("Other", "class", 1, 5) })
        }, WorkspaceRoot: "C:/Repo");
        Assert.Equal("src/Core/Anchors/Engine.cs", ArchNavigation.MovedFileOf(map, "src/Core/Engine.cs", "Engine.Run"));
        // No symbol named: two files of that name; the one under the old folder.
        Assert.Equal("src/Core/Anchors/Engine.cs", ArchNavigation.MovedFileOf(map, "src/Core/Engine.cs", null));
        // Nowhere, or no single one.
        Assert.Null(ArchNavigation.MovedFileOf(map, "src/Core/Gone.cs", "Gone.Run"));
        var twice = new WorkspaceSymbolMapPayload(new[] { EngineOutline("src/Core/A/Engine.cs"), EngineOutline("src/Core/B/Engine.cs") }, WorkspaceRoot: "C:/Repo");
        Assert.Null(ArchNavigation.MovedFileOf(twice, "src/Core/Engine.cs", "Engine.Run"));
        // No symbol, and the only other file of that name was there before: another file, not this one moved. The one new
        // since the map held before is.
        var models = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Other/Models.cs", new[] { new OutlineSymbol("Models", "class", 1, 5) }),
            new FileSymbolOutline("src/Data/Models.cs", new[] { new OutlineSymbol("Models", "class", 1, 5) })
        }, WorkspaceRoot: "C:/Repo");
        var before = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "src/Core/Models.cs", "src/Other/Models.cs" };
        Assert.Equal("src/Data/Models.cs", ArchNavigation.MovedFileOf(models, "src/Core/Models.cs", null, before));
        before.Add("src/Data/Models.cs");
        Assert.Null(ArchNavigation.MovedFileOf(models, "src/Core/Models.cs", null, before));
        // Deleted, not moved: a file of that name already under the old folder (or anywhere, from the root) is not it.
        var under = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Sub/Models.cs", new[] { new OutlineSymbol("Models", "class", 1, 5) }),
            new FileSymbolOutline("tests/Program.cs", new[] { new OutlineSymbol("Program", "class", 1, 5) })
        }, WorkspaceRoot: "C:/Repo");
        var held = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "src/Core/Models.cs", "src/Core/Sub/Models.cs", "Program.cs", "tests/Program.cs" };
        Assert.Null(ArchNavigation.MovedFileOf(under, "src/Core/Models.cs", null, held));
        Assert.Null(ArchNavigation.MovedFileOf(under, "Program.cs", null, held));
        // The map still names the file where it was: not moved.
        Assert.Null(ArchNavigation.MovedFileOf(new WorkspaceSymbolMapPayload(new[] { EngineOutline("src/Core/Engine.cs") }, WorkspaceRoot: "C:/Repo"), "src/Core/Engine.cs", "Engine.Run"));
    }

    [Fact]
    public async Task Editor_on_a_file_moved_outside_the_app_reads_the_map_again_and_opens_the_file_where_it_is_now()
    {
        const string root = "C:/FakeRepo";
        var others = new[]
        {
            new FileSymbolOutline("src/Core/Models.cs", new[] { new OutlineSymbol("Models", "class", 1, 5) }),
            new FileSymbolOutline("src/Contracts/IDto.cs", new[] { new OutlineSymbol("IDto", "interface", 1, 5) })
        };
        // On disk the file is in Anchors/ now; the map the tab holds still names it where it was.
        var before = new WorkspaceSymbolMapPayload(others.Prepend(EngineOutline("src/Core/Engine.cs")).ToList(), WorkspaceRoot: root);
        var after = new WorkspaceSymbolMapPayload(others.Prepend(EngineOutline("src/Core/Anchors/Engine.cs")).ToList(), WorkspaceRoot: root);
        var (repo, coreId) = await SeedAsync(before, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[] { new ArchStepNode("step:sub:src/core:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }) },
            Array.Empty<ArchStepEdge>())));
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(before);
        var onDisk = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.Combine(root, "src/Core/Anchors/Engine.cs") };
        vm.IsMissingOnDisk = (_, path) => !onDisk.Contains(path);
        harness.Peripheral.IsConnected = true;
        harness.Peripheral.SymbolMapSource = _ => Task.FromResult<WorkspaceSymbolMapPayload?>(after);

        await ((IArchNodeActions)vm).LocateAnchorAsync("src/Core/Engine.cs", "Engine.Run");

        // The map was read once more, the file opened where it is, and the status says the anchor names the old path.
        Assert.Equal(1, harness.Peripheral.SymbolMapCalls);
        Assert.Equal(Path.Combine(root, "src/Core/Anchors/Engine.cs"), Assert.Single(harness.Peripheral.NavigatedPaths));
        Assert.StartsWith("Opened src/Core/Anchors/Engine.cs: the map still names src/Core/Engine.cs", vm.StatusMessage);
        // Read again, the map shows the step's anchor as gone (Stale) until the flow is updated.
        Assert.Equal(ArchNodeStaleness.Broken, vm.LastReport.SubsystemResults[coreId].StepResults["step:sub:src/core:run"].Staleness);

        // A file that is gone everywhere: nothing opens, and the status says so.
        await ((IArchNodeActions)vm).LocateAnchorAsync("src/Core/Gone.cs", "Gone.Run");
        Assert.Single(harness.Peripheral.NavigatedPaths);
        Assert.StartsWith("src/Core/Gone.cs is no longer on disk", vm.StatusMessage);
    }

    [Fact]
    public async Task Editor_opens_a_file_from_the_workspace_root_that_has_it_and_never_trusts_the_old_map_for_a_missing_one()
    {
        const string root = "C:/FakeRepo";
        const string second = "C:/OtherRoot";
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            EngineOutline("src/Core/Engine.cs"),
            new FileSymbolOutline("src/Core/Models.cs", new[] { new OutlineSymbol("Models", "class", 1, 5) }),
            // Another file of the same name, elsewhere: not where src/Core/Models.cs went.
            new FileSymbolOutline("src/Other/Models.cs", new[] { new OutlineSymbol("Models", "class", 1, 5) }),
            new FileSymbolOutline("src/Contracts/IDto.cs", new[] { new OutlineSymbol("IDto", "interface", 1, 5) })
        }, WorkspaceRoot: root, WorkspaceRoots: new[] { root, second });
        var (repo, _) = await SeedAsync(map, (record, _) => record);
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        // Engine.cs is in the second root only; src/Core/Models.cs is gone (deleted).
        var onDisk = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.Combine(second, "src/Core/Engine.cs"), Path.Combine(root, "src/Other/Models.cs") };
        vm.IsMissingOnDisk = (_, path) => !onDisk.Contains(path);
        harness.Peripheral.IsConnected = true;
        var fresh = map with { Outlines = map.Outlines.Where(o => o.FilePath != "src/Core/Models.cs").ToList() };
        harness.Peripheral.SymbolMapSource = _ => Task.FromResult<WorkspaceSymbolMapPayload?>(fresh);

        await ((IArchNodeActions)vm).LocateAnchorAsync("src/Core/Engine.cs", "Engine.Run");
        Assert.Equal(Path.Combine(second, "src/Core/Engine.cs"), Assert.Single(harness.Peripheral.NavigatedPaths));
        Assert.Equal(0, harness.Peripheral.SymbolMapCalls);

        // The held map still lists src/Core/Models.cs and has another Models.cs: the map is read again all the same, and
        // the other file (not under the old folder, no symbol to tell) is not opened.
        await ((IArchNodeActions)vm).LocateAnchorAsync("src/Core/Models.cs", string.Empty);
        Assert.Equal(1, harness.Peripheral.SymbolMapCalls);
        Assert.Single(harness.Peripheral.NavigatedPaths);
        Assert.StartsWith("src/Core/Models.cs is no longer on disk", vm.StatusMessage);
    }

    /// <summary>Records how the editor was brought forward.</summary>
    private sealed class SpyDocking : IHostDockingService
    {
        public List<bool> StepAsideRequests { get; } = new();
        public void RequestFocus() { }
        public void RequestClose() { }
        public void FocusHost() { }
        public Task FocusHostOrStepAsideAsync(string? activationToken, bool forPaste, CancellationToken ct = default)
        {
            StepAsideRequests.Add(forPaste);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Open_in_editor_brings_the_editor_forward_the_way_Arm_does_stepping_aside_where_the_desktop_needs_it()
    {
        var docking = new SpyDocking();
        var harness = CreateHarness(enableArchDag: true, hostDocking: docking);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());
        harness.Peripheral.IsConnected = true;

        await ((IArchNodeActions)vm).LocateAnchorAsync("src/Core/Engine.cs", "Engine.Run");

        // Not for a paste: the notice, if the app steps aside, says the code is open rather than asking for Ctrl+V.
        Assert.Equal(new[] { false }, docking.StepAsideRequests);
    }
}
