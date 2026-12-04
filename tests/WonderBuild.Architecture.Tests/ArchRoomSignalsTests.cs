using WonderBuild.Architecture;
using WonderBuild.Architecture.Level1;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Architecture;

namespace WonderBuild.Architecture.Tests;

/// <summary>Room signals: the code behind each step, which steps are worth a room, the unmapped areas and the plumbing.</summary>
public sealed class ArchRoomSignalsTests
{
    private static OutlineSymbol Method(string signature, int start, int end) => new(signature, "method", start, end);

    private static (string, FileSymbolOutline) File(string path, string type, params OutlineSymbol[] methods) =>
        (path, new FileSymbolOutline(path, new[] { new OutlineSymbol(type, "class", 1, Math.Max(2, methods.Select(m => m.EndLine).DefaultIfEmpty(2).Max() + 1), methods) }));

    private static IReadOnlyList<(string, FileSymbolOutline)> Project()
    {
        var files = new List<(string, FileSymbolOutline)>
        {
            File("src/Core/Run.cs", "Runner", Method("Run(RetryMachine machine)", 2, 20)),
            // Dense: two 300-line methods, and it reaches a 200-line drift check.
            File("src/Core/RetryMachine.cs", "RetryMachine", Method("Retry(Dto dto)", 2, 301), Method("Check(DriftCheck check)", 302, 601)),
            File("src/Core/DriftCheck.cs", "DriftCheck", Method("Drift(Dto dto)", 2, 201)),
            // Many small: ten 5-line helpers.
            File("src/Core/Log.cs", "Logger", Method("Write(" + string.Join(", ", Enumerable.Range(0, 10).Select(i => $"Small{i} s{i}")) + ")", 2, 10)),
            // Plumbing: a record with no method.
            ("src/Core/Dto.cs", new FileSymbolOutline("src/Core/Dto.cs", new[] { new OutlineSymbol("Dto", "record", 1, 5) })),
            // Code no step reaches: an audio area, and a tiny helper below the area minimum.
            File("src/Audio/Player.cs", "Player", Method("Play(Mixer mixer)", 2, 81)),
            File("src/Audio/Mixer.cs", "Mixer", Method("Mix()", 2, 61)),
            File("src/Misc/Tiny.cs", "Tiny", Method("T()", 2, 6))
        };
        for (int i = 0; i < 10; i++) files.Add(File($"src/Core/Small{i}.cs", $"Small{i}", Method("Go()", 2, 6)));
        return files;
    }

    private static ArchStepNode Step(string id, string? file = null, string? hint = null) =>
        new($"step:{id}", "sub:core", id, id, Anchors: file == null ? null : new[] { new ArchAnchor(file, "", "class", string.Empty) }, RoomHint: hint);

    private static ArchLevel1Graph Graph(params ArchStepNode[] steps) => new("sub:core", steps, Array.Empty<ArchStepEdge>());

    [Fact]
    public void A_steps_weight_counts_its_anchored_files_and_the_method_lines_of_its_anchored_symbols_once()
    {
        var step = new ArchStepNode("step:w", "sub:core", "w", "w", Anchors: new[]
        {
            // A method, then its type: the type counts its methods (Retry 300 + Check 300), Retry only once.
            new ArchAnchor("src/Core/RetryMachine.cs", "RetryMachine.Retry", "method", string.Empty),
            new ArchAnchor("src/Core/RetryMachine.cs", "RetryMachine", "class", string.Empty),
            // A file anchor and a symbol the outline does not have: the whole file's method lines (200, 19).
            new ArchAnchor("src/Core/DriftCheck.cs", "", "class", string.Empty),
            new ArchAnchor("src/Core/Run.cs", "Runner.Gone", "method", string.Empty),
            // A record with no method: its own lines (5).
            new ArchAnchor("src/Core/Dto.cs", "Dto", "record", string.Empty)
        });

        var signals = ArchRoomSignals.Compute(Graph(step, Step("a"), Step("b")), Project(), bigMapMinSteps: 12);

        var weight = signals.For("step:w")!.Weight;
        Assert.Equal(5, weight.Anchors);
        Assert.Equal(new[] { "src/Core/RetryMachine.cs", "src/Core/DriftCheck.cs", "src/Core/Run.cs", "src/Core/Dto.cs" }, weight.Files);
        Assert.Equal(600 + 200 + 19 + 5, weight.Lines);
        Assert.Same(ArchStepWeight.None, signals.For("step:a")!.Weight);
    }

    [Fact]
    public void A_step_whose_anchored_files_are_gone_says_code_gone_instead_of_zero_lines()
    {
        // Both anchors in a file that moved; another step has one file moved and one still there.
        var gone = new ArchStepNode("step:gone", "sub:core", "gone", "gone", Anchors: new[]
        {
            new ArchAnchor("src/Llm/ArchPatchReconciler.cs", "ArchPatchReconciler.AppendLevel1", "method", string.Empty),
            new ArchAnchor("src/Llm/ArchPatchReconciler.cs", "ArchPatchReconciler.Merge", "method", string.Empty)
        });
        var half = new ArchStepNode("step:half", "sub:core", "half", "half", Anchors: new[]
        {
            new ArchAnchor("src/Llm/Moved.cs", "Moved", "class", string.Empty),
            new ArchAnchor("src/Core/DriftCheck.cs", "", "class", string.Empty)
        });

        var signals = ArchRoomSignals.Compute(Graph(gone, half, Step("a")), Project(), bigMapMinSteps: 12);

        var goneWeight = signals.For("step:gone")!.Weight;
        Assert.True(goneWeight.IsCodeGone);
        Assert.Equal(new[] { "src/Llm/ArchPatchReconciler.cs" }, goneWeight.SafeMissingFiles);
        Assert.Equal("code gone", ArchViewProjector.WeightLine(goneWeight));
        Assert.Equal("2 anchors · 1 file gone", ArchViewProjector.WeightSizeText(goneWeight));

        // Some code still there: its lines, with the gone file said.
        var halfWeight = signals.For("step:half")!.Weight;
        Assert.False(halfWeight.IsCodeGone);
        Assert.Equal("200 lines", ArchViewProjector.WeightLine(halfWeight));
        Assert.Equal("2 anchors · 2 files (1 gone) · 200 lines", ArchViewProjector.WeightSizeText(halfWeight));
        Assert.Equal("1 anchor · 1 file · 5 lines", ArchViewProjector.WeightSizeText(new ArchStepWeight(1, new[] { "src/Core/Dto.cs" }, 5)));
    }

    [Fact]
    public void A_script_with_no_method_counts_as_far_as_its_outline_reaches_and_an_empty_outline_is_size_unknown()
    {
        // A 24-line Python script: top-level code, its outline only one-line variables (the last on line 23).
        var files = Project().ToList();
        files.Add(("scripts/seed-profile.py", new FileSymbolOutline("scripts/seed-profile.py", new[]
        {
            new OutlineSymbol("SETTINGS", "variable", 3, 3),
            new OutlineSymbol("profile", "variable", 23, 23)
        })));
        files.Add(("scripts/empty.js", new FileSymbolOutline("scripts/empty.js", Array.Empty<OutlineSymbol>())));
        var script = new ArchStepNode("step:seed", "sub:core", "seed", "seed", Anchors: new[] { new ArchAnchor("scripts/seed-profile.py", "", "file", string.Empty) });
        var empty = new ArchStepNode("step:empty", "sub:core", "empty", "empty", Anchors: new[] { new ArchAnchor("scripts/empty.js", "main", "function", string.Empty) });

        var signals = ArchRoomSignals.Compute(Graph(script, empty, Step("a")), files, bigMapMinSteps: 12);

        var seed = signals.For("step:seed")!.Weight;
        Assert.Equal(23, seed.Lines);
        Assert.Equal("23 lines", ArchViewProjector.WeightLine(seed));
        var unknown = signals.For("step:empty")!.Weight;
        Assert.True(unknown.IsSizeUnknown);
        Assert.False(unknown.IsCodeGone);
        Assert.Equal("size unknown", ArchViewProjector.WeightLine(unknown));
        Assert.Equal("1 anchor · 1 file · size unknown", ArchViewProjector.WeightSizeText(unknown));
    }

    [Fact]
    public void A_step_with_a_few_dense_files_behind_it_is_suggested_and_one_with_many_small_files_is_not()
    {
        var graph = Graph(Step("run", "src/Core/Run.cs"), Step("log", "src/Core/Log.cs"), Step("a"), Step("b"), Step("c"));

        var signals = ArchRoomSignals.Compute(graph, Project(), bigMapMinSteps: 2);

        var run = signals.For("step:run")!;
        Assert.Contains("src/Core/RetryMachine.cs", run.Files);
        Assert.Contains("src/Core/DriftCheck.cs", run.Files);
        Assert.Equal(800, run.Lines);
        Assert.True(run.IsSuggested);
        var log = signals.For("step:log")!;
        Assert.Equal(10, log.Files.Count);
        Assert.Equal(50, log.Lines);
        Assert.False(log.IsSuggested);
    }

    [Fact]
    public void A_model_flag_suggests_a_step_and_a_small_map_suggests_nothing_else()
    {
        var graph = Graph(Step("run", "src/Core/Run.cs"), Step("flagged", "src/Core/Log.cs", hint: "state machine"),
            Step("unanchored", hint: "a guess"), Step("a"), Step("b"));

        var signals = ArchRoomSignals.Compute(graph, Project(), bigMapMinSteps: 12);

        Assert.True(signals.For("step:flagged")!.IsSuggested);
        Assert.Equal("state machine", signals.For("step:flagged")!.Hint);
        // A flagged step with no anchors has no code to expand: never suggested (Expand into a room needs an anchor).
        Assert.False(signals.For("step:unanchored")!.IsSuggested);
        // Under the Big Map Threshold only the model's flags count.
        Assert.False(signals.For("step:run")!.IsSuggested);
        Assert.False(ArchRoomSignals.Compute(graph, Project(), bigMapMinSteps: 0).For("step:run")!.IsSuggested);
    }

    [Fact]
    public void Code_no_step_reaches_forms_areas_and_records_are_plumbing()
    {
        var graph = Graph(Step("run", "src/Core/Run.cs"));

        var signals = ArchRoomSignals.Compute(graph, Project(), bigMapMinSteps: 2);

        var area = Assert.Single(signals.Areas.Where(a => a.Files.Any(f => f.StartsWith("src/Audio/", StringComparison.Ordinal))));
        Assert.Equal(new[] { "src/Audio/Mixer.cs", "src/Audio/Player.cs" }, area.Files);
        Assert.Equal(140, area.Lines);
        Assert.Equal("Audio · Player", area.Title);
        Assert.DoesNotContain(signals.Areas, a => a.Files.Contains("src/Misc/Tiny.cs"));
        Assert.Contains("src/Core/Dto.cs", signals.Plumbing);
    }

    [Fact]
    public void A_migration_and_an_interface_only_file_are_never_an_area()
    {
        var files = Project().ToList();
        files.Add(File("src/Data/Migrations/AddApplicationStatusVersion.cs", "AddApplicationStatusVersion", Method("Up()", 2, 61), Method("Down()", 62, 121)));
        files.Add(("src/Api/IStatusService.cs", new FileSymbolOutline("src/Api/IStatusService.cs", new[]
        {
            new OutlineSymbol("IStatusService", "interface", 1, 80, new[] { Method("Get()", 2, 79) })
        })));

        var signals = ArchRoomSignals.Compute(Graph(Step("run", "src/Core/Run.cs")), files, bigMapMinSteps: 2);

        Assert.DoesNotContain(signals.Areas, a => a.Files.Any(f => f.Contains("Migrations", StringComparison.Ordinal)));
        Assert.DoesNotContain(signals.Areas, a => a.Files.Contains("src/Api/IStatusService.cs"));
        Assert.Contains(signals.Areas, a => a.Files.Contains("src/Audio/Player.cs"));
    }

    [Fact]
    public void An_empty_area_answer_removes_the_area_until_its_outline_changes()
    {
        var project = Project();
        var graph = Graph(Step("run", "src/Core/Run.cs"));
        var area = Assert.Single(ArchRoomSignals.Compute(graph, project, 2).Areas, a => a.Files.Contains("src/Audio/Player.cs"));
        var outlines = project.ToDictionary(f => f.Item1, f => f.Item2);
        var sent = area.Files.Select(f => new ArchCheckedFile(f, ArchRestFiles.OutlineHash(outlines[f]))).ToList();

        // The model found no step: the files sent are remembered, and the area (and its Map button) is gone.
        var answered = ArchPatchReconciler.AppendLevel1(graph, new ArchLevel1Graph("sub:core", Array.Empty<ArchStepNode>(), Array.Empty<ArchStepEdge>()), sent);
        Assert.DoesNotContain(ArchRoomSignals.Compute(answered, project, 2).Areas, a => a.Files.Contains("src/Audio/Player.cs"));

        // A new method in Player.cs changes its outline: that file is unmapped behavior again.
        var edited = project.Select(f => f.Item1 == "src/Audio/Player.cs"
            ? File("src/Audio/Player.cs", "Player", Method("Play(Mixer mixer)", 2, 81), Method("Stop()", 82, 121))
            : f).ToList();
        Assert.Contains(ArchRoomSignals.Compute(answered, edited, 2).Areas, a => a.Files.Contains("src/Audio/Player.cs"));
    }

    [Fact]
    public void A_no_step_file_a_later_answer_anchors_leaves_the_list()
    {
        var graph = Graph(Step("run", "src/Core/Run.cs")) with
        {
            NoStepFiles = new[] { new ArchCheckedFile("src/Audio/Mixer.cs", "m"), new ArchCheckedFile("src/Audio/Player.cs", "p") }
        };
        var answer = new ArchLevel1Graph("sub:core", new[] { Step("play", "src/Audio/Player.cs") }, Array.Empty<ArchStepEdge>());

        var after = ArchPatchReconciler.AppendLevel1(graph, answer);

        // Player.cs holds a step now: if that step goes, the file is offered again instead of staying hidden.
        Assert.Equal(new[] { "src/Audio/Mixer.cs" }, after.NoStepFiles!.Select(f => f.RelativeFilePath));
    }

    [Fact]
    public void A_step_whose_room_exists_and_a_step_in_a_room_two_deep_are_not_suggested()
    {
        var graph = new ArchLevel1Graph("sub:core",
            new[]
            {
                Step("run", "src/Core/Run.cs") with { FlowId = "f:main" },
                Step("deep", "src/Core/Log.cs", hint: "x") with { FlowId = "f:two" },
                Step("mid") with { FlowId = "f:one" }
            },
            Array.Empty<ArchStepEdge>(),
            Flows: new[]
            {
                new ArchLevel1Flow("f:main", "Main", IsMain: true),
                new ArchLevel1Flow("f:one", "One", ParentStepId: "step:run"),
                new ArchLevel1Flow("f:two", "Two", ParentStepId: "step:mid")
            });

        var signals = ArchRoomSignals.Compute(graph, Project(), bigMapMinSteps: 1);

        Assert.False(signals.For("step:run")!.IsSuggested);
        Assert.False(signals.For("step:deep")!.IsSuggested);
    }
}
