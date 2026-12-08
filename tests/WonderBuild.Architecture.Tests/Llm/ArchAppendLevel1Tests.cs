using WonderBuild.Architecture;
using WonderBuild.Architecture.Level1;
using WonderBuild.Architecture.Llm;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Architecture.Tests.Llm;

/// <summary>The additive merge of Map the rest: nothing mapped changes, new steps join as new flows.</summary>
public sealed class ArchAppendLevel1Tests
{
    private static ArchAnchor At(string file, string symbol) => new(file, symbol, "method", string.Empty);

    private static ArchLevel1Graph Existing() => new(
        "sub:core",
        new[]
        {
            new ArchStepNode("step:a", "sub:core", "A", "a", Anchors: new[] { At("src/A.cs", "A.Run") }, SavedX: 1, SavedY: 2, FlowId: "flow:sub:core:one"),
            new ArchStepNode("step:b", "sub:core", "B", "b", Anchors: new[] { At("src/B.cs", "B.Run") }, FlowId: "flow:sub:core:two")
        },
        new[] { new ArchStepEdge("edge:step:a->step:b", "step:a", "step:b") },
        Portals: new[] { new ArchExternalPortal("portal:sub:core:1", "sub:ui", null, "To UI") },
        MappedFiles: new[] { "src/A.cs", "src/B.cs" },
        RemovedEdgeKeys: new[] { "step:a->step:c" },
        Flows: new[] { new ArchLevel1Flow("flow:sub:core:one", "One"), new ArchLevel1Flow("flow:sub:core:two", "Two") });

    [Fact]
    public void New_steps_are_added_with_free_ids_and_their_flows_while_everything_mapped_stays()
    {
        var incoming = new ArchLevel1Graph(
            "sub:core",
            new[]
            {
                // Same id as a mapped step, other code: counts up.
                new ArchStepNode("step:a", "sub:core", "C", "c", Anchors: new[] { At("src/C.cs", "C.Run") }, FlowId: "flow:sub:core:three"),
                // Same primary anchor as a mapped step: folds into it.
                new ArchStepNode("step:dup", "sub:core", "B again", "b", Anchors: new[] { At("src/B.cs", "B.Run") }, FlowId: "flow:sub:core:three"),
                // Joins the existing flow of the same title.
                new ArchStepNode("step:d", "sub:core", "D", "d", Anchors: new[] { At("src/D.cs", "D.Run") }, FlowId: "flow:new:two")
            },
            new[]
            {
                new ArchStepEdge("x", "step:a", "step:dup"),   // new C → the folded B
                new ArchStepEdge("y", "step:b", "step:d")
            },
            Portals: new[] { new ArchExternalPortal("portal:sub:core:1", "sub:ui", null, "To UI again"), new ArchExternalPortal("portal:sub:core:2", "sub:data", null, "To data") },
            MappedFiles: new[] { "src/C.cs", "src/D.cs" },
            Flows: new[] { new ArchLevel1Flow("flow:sub:core:three", "Three"), new ArchLevel1Flow("flow:new:two", "two") });

        var merged = ArchPatchReconciler.AppendLevel1(Existing(), incoming);

        Assert.Equal(new[] { "step:a", "step:b", "step:a-2", "step:d" }, merged.Steps.Select(s => s.Id));
        Assert.Equal((1.0, 2.0), (merged.Steps[0].SavedX!.Value, merged.Steps[0].SavedY!.Value));
        // "Three" is left with one step (the other folded into B): no one-step room, C joins B's flow, which it links to.
        Assert.Equal(new[] { "One", "Two" }, merged.SafeFlows.Select(f => f.Title));
        Assert.Equal("flow:sub:core:two", merged.Steps.Single(s => s.Id == "step:a-2").FlowId);
        Assert.Equal("flow:sub:core:two", merged.Steps.Single(s => s.Id == "step:d").FlowId);
        Assert.Equal(new[] { "step:a->step:b", "step:a-2->step:b", "step:b->step:d" }, merged.Edges.Select(e => e.PairKey));
        // The same hop is not added twice; a new one gets a free id.
        Assert.Equal(new[] { "portal:sub:core:1", "portal:sub:core:2" }, merged.Portals!.Select(p => p.Id));
        Assert.Equal("To UI", merged.Portals![0].Label);
        Assert.Equal(new[] { "src/A.cs", "src/B.cs", "src/C.cs", "src/D.cs" }, merged.MappedFiles);
    }

    [Fact]
    public void A_one_flow_graph_gets_a_main_flow_and_an_answer_that_adds_nothing_leaves_it_as_it_was()
    {
        var single = new ArchLevel1Graph("sub:core",
            new[] { new ArchStepNode("step:a", "sub:core", "A", "a", Anchors: new[] { At("src/A.cs", "A.Run") }) },
            Array.Empty<ArchStepEdge>());

        var added = ArchPatchReconciler.AppendLevel1(single, new ArchLevel1Graph("sub:core",
            new[]
            {
                new ArchStepNode("step:n", "sub:core", "N", "n", Anchors: new[] { At("src/N.cs", "N.Run") }),
                new ArchStepNode("step:m", "sub:core", "M", "m", Anchors: new[] { At("src/M.cs", "M.Run") }),
                new ArchStepNode("step:o", "sub:core", "O", "o", Anchors: new[] { At("src/O.cs", "O.Run") })
            },
            Array.Empty<ArchStepEdge>()));
        Assert.Equal(new[] { "Main flow", "More behavior" }, added.SafeFlows.Select(f => f.Title));
        Assert.All(added.Steps, s => Assert.NotNull(s.FlowId));

        // Two new steps are too few for a room: they join the one flow, which stays one flow.
        var two = ArchPatchReconciler.AppendLevel1(single, new ArchLevel1Graph("sub:core",
            new[]
            {
                new ArchStepNode("step:n", "sub:core", "N", "n", Anchors: new[] { At("src/N.cs", "N.Run") }),
                new ArchStepNode("step:m", "sub:core", "M", "m", Anchors: new[] { At("src/M.cs", "M.Run") })
            },
            Array.Empty<ArchStepEdge>()));
        Assert.Null(two.Flows);
        Assert.Equal(new[] { "step:a", "step:n", "step:m" }, two.Steps.Select(s => s.Id));
        Assert.All(two.Steps, s => Assert.Null(s.FlowId));

        // Everything folds into the mapped step: no flows appear.
        var same = ArchPatchReconciler.AppendLevel1(single, new ArchLevel1Graph("sub:core",
            new[] { new ArchStepNode("step:x", "sub:core", "X", "x", Anchors: new[] { At("src/A.cs", "A.Run") }) },
            Array.Empty<ArchStepEdge>()));
        Assert.Null(same.Flows);
        Assert.Null(Assert.Single(same.Steps).FlowId);
    }

    [Fact]
    public void A_lone_new_step_with_no_link_joins_the_lobby()
    {
        var graph = Existing() with
        {
            Flows = new[] { new ArchLevel1Flow("flow:sub:core:one", "One"), new ArchLevel1Flow("flow:sub:core:two", "Two", IsMain: true) }
        };
        var merged = ArchPatchReconciler.AppendLevel1(graph, new ArchLevel1Graph("sub:core",
            new[] { new ArchStepNode("step:q", "sub:core", "Q", "q", Anchors: new[] { At("src/Q.cs", "Q.Run") }, FlowId: "flow:q") },
            Array.Empty<ArchStepEdge>(),
            Flows: new[] { new ArchLevel1Flow("flow:q", "Query status") }));

        Assert.Equal(new[] { "One", "Two" }, merged.SafeFlows.Select(f => f.Title));
        Assert.Equal("flow:sub:core:two", merged.Steps.Single(s => s.Id == "step:q").FlowId);
    }

    [Fact]
    public void Sent_files_no_step_anchors_are_remembered_with_their_hash_and_a_file_sent_again_takes_its_new_hash()
    {
        var sent = new[] { new ArchCheckedFile("src/Q.cs", "h1"), new ArchCheckedFile("src/IQ.cs", "h2") };
        var merged = ArchPatchReconciler.AppendLevel1(Existing(), new ArchLevel1Graph("sub:core",
            new[]
            {
                new ArchStepNode("step:q", "sub:core", "Q", "q", Anchors: new[] { At("src/Q.cs", "Q.Run") }, FlowId: "flow:sub:core:one")
            },
            Array.Empty<ArchStepEdge>()), sent);
        // Q.cs got a step; IQ.cs did not.
        Assert.Equal(new[] { "src/IQ.cs" }, merged.NoStepFiles!.Select(f => f.RelativeFilePath));

        // An answer with no step: every file sent is remembered, and IQ.cs takes its new hash.
        var again = ArchPatchReconciler.AppendLevel1(merged, new ArchLevel1Graph("sub:core", Array.Empty<ArchStepNode>(), Array.Empty<ArchStepEdge>()),
            new[] { new ArchCheckedFile("src/IQ.cs", "h3"), new ArchCheckedFile("src/R.cs", "h4") });
        Assert.Equal(new[] { ("src/IQ.cs", "h3"), ("src/R.cs", "h4") }, again.NoStepFiles!.Select(f => (f.RelativeFilePath, f.OutlineHash)));
    }

    [Fact]
    public void RestFiles_ExcludesNonBehaviorFiles_AndSkipsUnchangedNoStepFiles()
    {
        static FileSymbolOutline Outline(string path, params OutlineSymbol[] symbols) => new(path, symbols);
        static OutlineSymbol Type(string name, string kind, params OutlineSymbol[] members) => new(name, kind, 1, 20, members);
        static OutlineSymbol Method(string name) => new(name, "method", 2, 5);

        Assert.True(ArchRestFiles.NeverBehavior("src/Db/Schema.Designer.cs", new FileSymbolOutline("x", new[] { Type("Schema", "class", Method("Build()")) }, IsGenerated: true)));
        Assert.True(ArchRestFiles.NeverBehavior("src/Migrations/20260901_Initial.cs", Outline("x", Type("Initial", "class", Method("Up()"), Method("Down()")))));
        Assert.True(ArchRestFiles.NeverBehavior("src/Services/IMapper.cs", Outline("x", Type("App", "namespace", Type("IMapper", "interface", Method("Map()"))))));
        Assert.True(ArchRestFiles.NeverBehavior("src/Models/Status.cs", Outline("x", Type("Status", "enum"), Type("IStatusSource", "interface"))));
        Assert.False(ArchRestFiles.NeverBehavior("src/Services/Mapper.cs", Outline("x", Type("IMapper", "interface"), Type("Mapper", "class", Method("Map()")))));
        Assert.False(ArchRestFiles.NeverBehavior("src/Migrations.cs", Outline("x", Type("Migrations", "class", Method("Run()")))));
        Assert.False(ArchRestFiles.NeverBehavior("src/Unknown.cs", null));

        var service = Outline("src/Status.cs", Type("StatusService", "class", Method("Get()")));
        var noStep = new[] { new ArchCheckedFile("src/Status.cs", ArchRestFiles.OutlineHash(service)) };
        var outlines = new Dictionary<string, FileSymbolOutline> { ["src/Status.cs"] = service, ["src/Other.cs"] = Outline("src/Other.cs", Type("Other", "class", Method("Run()"))) };

        Assert.Equal(new[] { "src/Other.cs" }, ArchRestFiles.Filter(new[] { "src/Status.cs", "src/Other.cs" }, noStep, f => outlines.GetValueOrDefault(f)));

        outlines["src/Status.cs"] = Outline("src/Status.cs", Type("StatusService", "class", Method("Get()"), Method("List()")));
        Assert.Equal(new[] { "src/Status.cs", "src/Other.cs" }, ArchRestFiles.Filter(new[] { "src/Status.cs", "src/Other.cs" }, noStep, f => outlines.GetValueOrDefault(f)));
    }
}
