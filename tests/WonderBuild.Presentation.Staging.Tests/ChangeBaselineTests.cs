using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Staging.Services;
using WonderBuild.Presentation.Tests;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Presentation.Staging.Tests;

/// <summary>
/// Change baselines on the staging side: which copy goes with a change, how an apply refreshes it, when copies are
/// dropped, and that a locate refused for a conflict shows its reason.
/// </summary>
public sealed class ChangeBaselineTests
{
    private const string Widget = "C:/Workspace/Src/Widget.cs";

    // ================= SELECTION =================

    [Fact]
    public void Select_PrefersTheChangesOwnCopyOverTheFilesCopy()
    {
        var store = Store(new FileBaseline(Widget, "file"), new FileBaseline(Widget, "own", "direct:m1"));

        Assert.Equal("own", store.SelectForSend(ScopedMutationId.Direct("m1"), "Src/Widget.cs", Widget)?.Text);
        Assert.Equal("file", store.SelectForSend(ScopedMutationId.Direct("m2"), "Src/Widget.cs", Widget)?.Text);
    }

    [Theory]
    [InlineData("Src/Widget.cs", "C:/Elsewhere/Other.cs")] // relative item path, unrelated resolved path
    [InlineData("Widget.cs", Widget)]                       // guessed bare name, matched by the resolved path
    public void Select_MatchesTheFileByTheItemsPathOrTheResolvedPath(string itemPath, string resolvedPath)
    {
        var store = Store(new FileBaseline(Widget, "file"));

        Assert.Equal("file", store.SelectForSend(ScopedMutationId.Direct("m1"), itemPath, resolvedPath)?.Text);
    }

    [Fact]
    public void Select_DoesNotTakeAnotherAlternativesCopyOfTheSamePlainId()
    {
        var store = Store(new FileBaseline(Widget, "alt copy", "alt1:m1"));

        Assert.Null(store.SelectForSend(ScopedMutationId.Direct("m1"), "Src/Widget.cs", Widget));
    }

    [Fact]
    public async Task Dispatcher_SendsTheSelectedCopy_ForARelativePathResolvedUnderTheWorkspace()
    {
        string root = Path.Combine(Path.GetTempPath(), $"wb-baseline-{Guid.NewGuid():N}");
        string file = Path.Combine(root, "Src", "Widget.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, "on disk");
        try
        {
            LocateMutationPayload? sent = null;
            var peripheral = new FakeEditorPeripheral
            {
                WorkspaceInfo = new WorkspaceInfoPayload(true, root, "ws"),
                LocateMutationHandler = (payload, _) => { sent = payload; return Task.FromResult(true); },
            };
            var dispatcher = new MutationStagingDispatcher(peripheral, new DummyClipboardService());
            var store = Store(new FileBaseline(file, "file copy"), new FileBaseline(file, "own copy", "direct:m2"));

            await dispatcher.StageAndLocateAsync(Item("m1", "Src/Widget.cs"), Guid.NewGuid(), store);
            Assert.Equal("file copy", sent?.BaselineText);

            await dispatcher.StageAndLocateAsync(Item("m2", "Src/Widget.cs"), Guid.NewGuid(), store);
            Assert.Equal("own copy", sent?.BaselineText);
            Assert.False(sent?.RefuseIfEdited); // the developer decides, unless the setting says otherwise

            dispatcher = new MutationStagingDispatcher(peripheral, new DummyClipboardService(), settings: new RefuseEditedCode());
            await dispatcher.StageAndLocateAsync(Item("m2", "Src/Widget.cs"), Guid.NewGuid(), store);
            Assert.True(sent?.RefuseIfEdited);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class RefuseEditedCode : IUserSettingsSource
    {
        public UserSettings Current { get; } = new() { RefuseToArmEditedCode = true };
        public event Action<UserSettings>? SettingsChanged { add { } remove { } }
    }

    [Fact]
    public async Task Dispatcher_SendsOneEditorOperationAtATime()
    {
        string root = Path.Combine(Path.GetTempPath(), $"wb-gate-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "Src"));
        await File.WriteAllTextAsync(Path.Combine(root, "Src", "Widget.cs"), "on disk");
        try
        {
            var sent = new List<string>();
            var firstInEditor = new TaskCompletionSource();
            var letFirstFinish = new TaskCompletionSource();
            var peripheral = new FakeEditorPeripheral
            {
                WorkspaceInfo = new WorkspaceInfoPayload(true, root, "ws"),
                ApplyMutationHandler = async (payload, _) =>
                {
                    lock (sent) sent.Add($"apply {payload.MutationId}");
                    if (payload.MutationId == "m1")
                    {
                        firstInEditor.SetResult();
                        await letFirstFinish.Task; // the editor waits on the language server here
                    }
                    lock (sent) sent.Add($"applied {payload.MutationId}");
                    return new ApplyMutationResultPayload(true);
                },
                DisarmMutationHandler = (payload, _) =>
                {
                    lock (sent) sent.Add($"disarm {payload.MutationId}");
                    return Task.FromResult(true);
                },
            };
            var dispatcher = new MutationStagingDispatcher(peripheral, new DummyClipboardService());

            var first = dispatcher.DirectApplyAsync(Item("m1", "Src/Widget.cs"), Guid.NewGuid());
            await firstInEditor.Task;
            var second = dispatcher.DirectApplyAsync(Item("m2", "Src/Widget.cs"), Guid.NewGuid());
            var disarm = dispatcher.DisarmPeripheralAsync("m1", Guid.NewGuid());
            await Task.Delay(100);
            lock (sent) Assert.Equal(new[] { "apply m1" }, sent); // the others wait for the editor

            letFirstFinish.SetResult();
            await Task.WhenAll(first, second, disarm);

            Assert.Equal("applied m1", sent[1]);
            Assert.Equal(sent.IndexOf("apply m2") + 1, sent.IndexOf("applied m2")); // nothing ran inside the second apply either
            Assert.Equal(5, sent.Count);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // ================= REFRESH AND CLEAN-UP =================

    [Fact]
    public async Task DirectApply_SendsTheCopy_ReplacesItWithTheNextOne_AndDropsItOnceTheFileIsDone()
    {
        var dispatcher = new FakeMutationStagingDispatcher { NextBaselineText = "after m1" };
        var (engine, store) = Engine(dispatcher, new FileBaseline(Widget, "v1"));

        Assert.True(await engine.DirectApplyAsync(ScopedMutationId.Direct("m1")));
        Assert.Equal("v1", dispatcher.LastBaselineText);
        Assert.Equal(new[] { new FileBaseline(Widget, "after m1") }, store.Current);

        dispatcher.NextBaselineText = "after m2";
        Assert.True(await engine.DirectApplyAsync(ScopedMutationId.Direct("m2")));
        Assert.Equal("after m1", dispatcher.LastBaselineText);
        Assert.Null(store.Current);
    }

    [Theory]
    [InlineData(true)]   // the editor's status event arrives before the apply's response, as it does in the app
    [InlineData(false)]  // no status event: the response alone records the next copy
    public async Task DirectApply_RecordsTheNextCopyOnce_WhetherOrNotTheEditorsStatusEventCameFirst(bool statusEventFirst)
    {
        var dispatcher = new FakeMutationStagingDispatcher { NextBaselineText = "after m1" };
        var (engine, store) = Engine(dispatcher, new FileBaseline(Widget, "v1"));
        if (statusEventFirst)
        {
            dispatcher.DuringDirectApply = (item, token) => engine.HandleStatusEvent(new MutationStatusEventPayload(
                item.Id.MutationId, MutationState.Applied, Widget, ArmSessionToken: token, NextBaselineText: "after m1"));
        }

        var warnings = new WarningCollector();
        var previousLogger = Serilog.Log.Logger;
        Serilog.Log.Logger = new Serilog.LoggerConfiguration().WriteTo.Sink(warnings).CreateLogger();
        try
        {
            Assert.True(await engine.DirectApplyAsync(ScopedMutationId.Direct("m1")));
        }
        finally
        {
            Serilog.Log.Logger = previousLogger;
        }

        Assert.Equal(new[] { new FileBaseline(Widget, "after m1") }, store.Current);
        Assert.Equal(MutationLifecycleState.Applied, engine.Items[0].State);
        Assert.DoesNotContain(warnings.Messages, m => m.Contains("[Baselines]", StringComparison.Ordinal));
    }

    /// <summary>Collects warning messages; other tests may log meanwhile, so callers filter by their own prefix.</summary>
    private sealed class WarningCollector : Serilog.Core.ILogEventSink
    {
        private readonly List<string> _messages = new();

        public IReadOnlyList<string> Messages
        {
            get { lock (_messages) return _messages.ToList(); }
        }

        public void Emit(Serilog.Events.LogEvent logEvent)
        {
            if (logEvent.Level < Serilog.Events.LogEventLevel.Warning) return;
            lock (_messages) _messages.Add(logEvent.RenderMessage());
        }
    }

    [Fact]
    public async Task AppliedStatusEvent_ReplacesTheCopySentWhenItWasArmed()
    {
        var dispatcher = new FakeMutationStagingDispatcher();
        var (engine, store) = Engine(dispatcher, new FileBaseline(Widget, "v1"));
        await engine.ArmAsync(ScopedMutationId.Direct("m1"));
        Assert.Equal("v1", dispatcher.LastBaselineText);

        engine.HandleStatusEvent(Applied("m1", engine, next: "after m1"));

        Assert.Equal(new[] { new FileBaseline(Widget, "after m1") }, store.Current);
    }

    [Fact]
    public async Task AppliedWithoutACopySent_KeepsTheReturnedTextAsTheFilesCopy()
    {
        var dispatcher = new FakeMutationStagingDispatcher();
        var (engine, store) = Engine(dispatcher);
        await engine.ArmAsync(ScopedMutationId.Direct("m1"));
        Assert.Null(dispatcher.LastBaselineText);

        engine.HandleStatusEvent(Applied("m1", engine, next: "live after m1"));

        Assert.Equal(new[] { new FileBaseline("Src/Widget.cs", "live after m1") }, store.Current);
    }

    [Fact]
    public async Task AppliedWithoutNextText_LeavesTheCopiesUnchanged()
    {
        var dispatcher = new FakeMutationStagingDispatcher();
        var (engine, store) = Engine(dispatcher, new FileBaseline(Widget, "v1"));
        await engine.ArmAsync(ScopedMutationId.Direct("m1"));

        engine.HandleStatusEvent(Applied("m1", engine, next: null));

        Assert.Equal(new[] { new FileBaseline(Widget, "v1") }, store.Current);
    }

    [Fact]
    public async Task Applying_DropsTheChangesOwnCopy_AndKeepsTheFilesCopyWhileAnotherChangeIsOpen()
    {
        var dispatcher = new FakeMutationStagingDispatcher { NextBaselineText = "after m1" };
        var (engine, store) = Engine(dispatcher, new FileBaseline(Widget, "file"), new FileBaseline(Widget, "own", "direct:m1"));

        await engine.DirectApplyAsync(ScopedMutationId.Direct("m1"));

        Assert.Equal("own", dispatcher.LastBaselineText);
        Assert.Equal(new[] { new FileBaseline(Widget, "file") }, store.Current);
    }

    [Fact]
    public async Task DiscardAndMarkDone_KeepTheCopies()
    {
        var (engine, store) = Engine(new FakeMutationStagingDispatcher(), new FileBaseline(Widget, "file"), new FileBaseline(Widget, "own", "direct:m1"));

        await engine.DiscardAsync(ScopedMutationId.Direct("m1"));
        await engine.MarkDoneAsync(ScopedMutationId.Direct("m2"));

        Assert.Equal(new[] { new FileBaseline(Widget, "file"), new FileBaseline(Widget, "own", "direct:m1") }, store.Current);
    }

    [Fact]
    public void Merge_KeepsACopyAnApplyAlreadyRefreshed()
    {
        var store = Store(new FileBaseline(Widget, "refreshed"));

        store.Merge(new[] { new FileBaseline(Widget, "prompt time"), new FileBaseline("C:/Workspace/Src/Other.cs", "other") });

        Assert.Equal(new[] { new FileBaseline(Widget, "refreshed"), new FileBaseline("C:/Workspace/Src/Other.cs", "other") }, store.Current);
    }

    // ================= CONFLICT ON LOCATE =================

    [Fact]
    public async Task LocateRefusedForAConflict_MarksTheChangeAConflictWithTheEditorsReason()
    {
        var dispatcher = new FakeMutationStagingDispatcher { LocateConflictReason = "Conflict: 'Widget' was edited after this change was generated." };
        var (engine, _) = Engine(dispatcher);

        Assert.False(await engine.ArmAsync(ScopedMutationId.Direct("m1")));

        var item = engine.Items.Single(i => i.Id.Equals(ScopedMutationId.Direct("m1")));
        Assert.Equal(MutationLifecycleState.Conflict, item.State);
        Assert.Equal(dispatcher.LocateConflictReason, item.StateReason);
        Assert.Null(engine.CurrentlyArmedItem);
    }

    // A locate that failed for another reason (not found, time limit) once reported only "Failed to arm X."; the
    // editor's reason was in the log alone. The change is left as it was, and the reason is kept for the status line.
    [Fact]
    public async Task LocateFailedForAnotherReason_LeavesTheChangeAsItWas_AndKeepsTheEditorsReason()
    {
        var dispatcher = new FakeMutationStagingDispatcher { StageAndLocateResult = false, LocateFailureReason = "Target 'Widget' not found." };
        var (engine, _) = Engine(dispatcher);

        Assert.False(await engine.ArmAsync(ScopedMutationId.Direct("m1")));

        var item = engine.Items.Single(i => i.Id.Equals(ScopedMutationId.Direct("m1")));
        Assert.Equal(MutationLifecycleState.Pending, item.State);
        Assert.Null(item.CurrentArmSessionToken);
        Assert.Equal("Target 'Widget' not found.", engine.LocateFailureReason(ScopedMutationId.Direct("m1")));
        Assert.False(engine.IsArming);

        dispatcher.StageAndLocateResult = true;
        Assert.True(await engine.ArmAsync(ScopedMutationId.Direct("m1")));
        Assert.Null(engine.LocateFailureReason(ScopedMutationId.Direct("m1")));
    }

    // ================= HELPERS =================

    private static FileBaselineStore Store(params FileBaseline[] baselines)
    {
        var store = new FileBaselineStore();
        store.Reset(baselines);
        return store;
    }

    private static (MutationWorkflowEngine Engine, FileBaselineStore Store) Engine(FakeMutationStagingDispatcher dispatcher, params FileBaseline[] baselines)
    {
        var store = Store(baselines);
        var engine = new MutationWorkflowEngine(dispatcher, baselines: store);
        engine.InitializeChangeSet(new[] { Item("m1", "Src/Widget.cs"), Item("m2", "Src/Widget.cs") });
        return (engine, store);
    }

    private static MutationItemState Item(string id, string filePath) => new()
    {
        Id = ScopedMutationId.Direct(id),
        FilePath = filePath,
        Action = MutationAction.ReplaceBlock,
        TargetSymbol = $"Symbol_{id}",
        Anchor = "int x = 0;",
        ReplacementCode = "int x = 1;",
    };

    private static MutationStatusEventPayload Applied(string id, MutationWorkflowEngine engine, string? next) =>
        new(id, MutationState.Applied, "Src/Widget.cs",
            ArmSessionToken: engine.Items.Single(i => i.Id.MutationId == id).CurrentArmSessionToken,
            NextBaselineText: next);
}
