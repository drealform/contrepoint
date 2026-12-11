using WonderBuild.Core.Ipc;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Staging.Services;
using WonderBuild.Presentation.Tests;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Presentation.Staging.Tests;

/// <summary>
/// A direct apply leaves the editor in the background; "Show last applied" brings it forward on the applied code
/// (docs/manual.md, Direct Apply).
/// </summary>
public sealed class ShowAppliedInEditorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"wb-show-{Guid.NewGuid():N}");
    private readonly List<(string Anchor, string? Symbol, string? Action)> _navigations = new();
    private readonly DummyHostDockingService _docking = new();
    private readonly FakeEditorPeripheral _peripheral;
    private readonly MutationStagingDispatcher _dispatcher;
    private readonly DummyClipboardService _clipboard = new();

    public ShowAppliedInEditorTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Src"));
        File.WriteAllText(Path.Combine(_root, "Src", "Widget.cs"), "on disk");
        _peripheral = new FakeEditorPeripheral
        {
            WorkspaceInfo = new WorkspaceInfoPayload(true, _root, "ws"),
            NavigateAndSelectHandler = (_, anchor, symbol, _, action, _) =>
            {
                _navigations.Add((anchor, symbol, action));
                return Task.FromResult(NavigateFinds(anchor));
            },
        };
        _dispatcher = new MutationStagingDispatcher(_peripheral, _clipboard, _docking);
    }

    /// <summary>Which anchors the editor finds; all of them unless a test says otherwise.</summary>
    private Func<string, bool> NavigateFinds { get; set; } = _ => true;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task DirectApply_Succeeded_LeavesTheEditorInTheBackground()
    {
        var result = await _dispatcher.DirectApplyAsync(Item(MutationAction.ReplaceBlock), Guid.NewGuid());

        Assert.True(result.Success);
        Assert.False(_docking.HostFocused);
    }

    /// <summary>
    /// Only a failure that touched the file brings the editor forward: an edit undone (the editor warns why) or one it
    /// could not undo (the file may hold it). Any other failure wrote nothing; its reason shows in the app.
    /// </summary>
    [Theory]
    [InlineData(true, "AstIntegrity", true)]
    [InlineData(false, "Revert", true)]
    [InlineData(false, "Locator", false)]
    [InlineData(false, "Drift", false)]
    [InlineData(false, "UnsavedChanges", false)]
    [InlineData(false, "Unconfirmed", false)]
    public async Task DirectApply_Failed_BringsTheEditorForward_OnlyWhenTheEditTouchedTheFile(bool wasReverted, string stage, bool focusesEditor)
    {
        _peripheral.ApplyMutationHandler = (_, _) => Task.FromResult(new ApplyMutationResultPayload(false, wasReverted, stage, "why"));

        var result = await _dispatcher.DirectApplyAsync(Item(MutationAction.ReplaceBlock), Guid.NewGuid());

        Assert.False(result.Success);
        Assert.Equal(focusesEditor, _docking.HostFocused);
    }

    [Fact]
    public async Task ShowApplied_SelectsTheAppliedCode_AndBringsTheEditorForward()
    {
        bool shown = await _dispatcher.ShowAppliedInEditorAsync("Src/Widget.cs", "  int y = 1;\r\n", "int x = 0;", "Widget.Run", MutationAction.ReplaceBlock);

        Assert.True(shown);
        Assert.Equal(("int y = 1;", "Widget.Run", (string?)null), Assert.Single(_navigations));
        Assert.True(_docking.HostFocused);
        Assert.False(_docking.HostFocusedForPaste);
    }

    [Fact]
    public async Task ArmAndLocate_BringsTheEditorForwardForAPaste()
    {
        _peripheral.LocateMutationHandler = (_, _) => Task.FromResult(true);

        var located = await _dispatcher.StageAndLocateAsync(Item(MutationAction.ReplaceBlock), Guid.NewGuid());

        Assert.True(located.Success);
        Assert.True(_docking.HostFocusedForPaste);
    }

    [Fact]
    public async Task ArmChain_LeavesTheEditorBehind_SoTheAppNeverStepsAside()
    {
        _peripheral.LocateMutationHandler = (_, _) => Task.FromResult(true);

        await _dispatcher.StageAndLocateAsync(Item(MutationAction.ReplaceBlock), Guid.NewGuid(), bringEditorForward: false);

        Assert.False(_docking.HostFocusedForPaste);
        Assert.False(_docking.HostFocused);
    }

    [Fact]
    public async Task ShowApplied_FallsBackToWhereTheChangeWent_WhenTheAppliedCodeIsNotFound()
    {
        NavigateFinds = anchor => anchor == "int x = 0;";

        bool shown = await _dispatcher.ShowAppliedInEditorAsync("Src/Widget.cs", "int y = 1;", "int x = 0;", "Widget.Run", MutationAction.InsertBefore);

        Assert.True(shown);
        Assert.Equal(2, _navigations.Count);
        Assert.Equal(("int x = 0;", "Widget.Run", "InsertBefore"), _navigations[1]);
    }

    [Fact]
    public async Task ShowApplied_ADeletion_GoesToWhereTheCodeWas()
    {
        bool shown = await _dispatcher.ShowAppliedInEditorAsync("Src/Widget.cs", null, "int x = 0;", "Widget.Run", MutationAction.DeleteBlock);

        Assert.True(shown);
        Assert.Equal(("int x = 0;", "Widget.Run", "DeleteBlock"), Assert.Single(_navigations));
    }

    [Theory]
    [InlineData(MutationAction.CreateFile)]
    [InlineData(MutationAction.ReplaceFile)]
    public async Task ShowApplied_AWholeFile_OpensItAtTheTop(MutationAction action)
    {
        bool shown = await _dispatcher.ShowAppliedInEditorAsync("Src/Widget.cs", "class Widget {}", "", "Widget", action);

        Assert.True(shown);
        Assert.Equal("ReplaceFile", Assert.Single(_navigations).Action);
    }

    [Fact]
    public async Task ShowApplied_ADeletedFile_HasNothingToShow()
    {
        bool shown = await _dispatcher.ShowAppliedInEditorAsync("Src/Widget.cs", null, "", "Widget", MutationAction.DeleteFile);

        Assert.False(shown);
        Assert.Empty(_navigations);
        Assert.False(_docking.HostFocused);
    }

    private static MutationItemState Item(MutationAction action) => new()
    {
        Id = ScopedMutationId.Direct("m1"),
        FilePath = "Src/Widget.cs",
        Action = action,
        TargetSymbol = "Widget.Run",
        Anchor = "int x = 0;",
        ReplacementCode = "int y = 1;",
    };
}
