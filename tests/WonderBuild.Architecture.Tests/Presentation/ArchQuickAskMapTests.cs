using System;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Level1;
using WonderBuild.Presentation.Architecture;
using Xunit;

namespace WonderBuild.Architecture.Tests.Presentation;

public sealed class ArchQuickAskMapTests
{
    private static readonly ArchAnchor Anchor = new("src/Arch/Coverage.cs", "Coverage.Evaluate", "Method", "h");

    private static (WorkspaceArchitectureRecord Arch, ArchSubsystemNode Project) Sample()
    {
        var flow = new ArchLevel1Graph(
            "sub:arch",
            new[]
            {
                new ArchStepNode("s1", "sub:arch", "Build Topology", "", ArchStepKind.Step, new[] { Anchor }),
                new ArchStepNode("s2", "sub:arch", "Evaluate Coverage", "", ArchStepKind.Decision, new[] { Anchor }),
                new ArchStepNode("s3", "sub:arch", "Group Subsystems", "", ArchStepKind.Step)
            },
            new[]
            {
                new ArchStepEdge("e1", "s1", "s2", ConditionLabel: "on refresh"),
                new ArchStepEdge("e2", "s1", "s3", IsUserEdited: true)
            },
            RemovedEdgeKeys: new[] { "s2->s3", "s1->s2|error" });
        var project = new ArchSubsystemNode("sub:arch", "WonderBuild.Architecture", "", Array.Empty<string>(), "src/WonderBuild.Architecture", Level1Graph: flow);
        var core = new ArchSubsystemNode("sub:core", "WonderBuild.Core", "", Array.Empty<string>(), "src/WonderBuild.Core");
        var arch = new WorkspaceArchitectureRecord(
            "ws", null, new[] { project, core },
            new[] { new ArchSubsystemEdge("edge:arch->core", "sub:arch", "sub:core", ReferenceCount: 4) });
        return (arch, project);
    }

    [Fact]
    public void A_step_without_outgoing_edges_says_so_with_the_whole_flow_and_how_the_map_is_made()
    {
        var (arch, project) = Sample();

        string map = ArchQuickAskMap.Build(arch, project, "s2", ArchStepConnectionList.Empty with { FromCalls = true })!;

        Assert.Contains("- Evaluate Coverage (Decision)  ← this step", map);
        Assert.Contains("This step's flow in: Build Topology.", map);
        Assert.Contains("This step's flow out: none.", map);
        // Two steps away is answerable: every edge of the flow is listed, with its label and hand edits.
        Assert.Contains("- Build Topology → Evaluate Coverage [\"on refresh\"]", map);
        Assert.Contains("- Build Topology → Group Subsystems [by hand]", map);
        // A deleted branch reads as one, not as a step id with "|error" in it.
        Assert.Contains("Edges removed by hand: Evaluate Coverage → Group Subsystems; Build Topology → Evaluate Coverage (error branch)", map);
        Assert.Contains("What this step's code calls, from the editor's call data: nothing outside the step.", map);
        Assert.Contains("depends on (Level 0): WonderBuild.Core.", map);
        Assert.Contains(ArchQuickAskMap.HowMapped, map);
    }

    [Fact]
    public void An_edge_that_runs_in_parallel_says_so()
    {
        var (arch, project) = Sample();
        var flow = project.Level1Graph!;
        project = project with
        {
            Level1Graph = flow with { Edges = flow.Edges.Append(new ArchStepEdge("e3", "s2", "s3", ConditionLabel: "on change", IsParallel: true)).ToList() }
        };

        string map = ArchQuickAskMap.Build(arch, project, focusStepId: null)!;

        Assert.Contains("- Evaluate Coverage → Group Subsystems [\"on change\", in parallel]", map);
        // A waited-for edge is not marked.
        Assert.Contains("- Build Topology → Evaluate Coverage [\"on refresh\"]", map);
    }

    [Fact]
    public void The_steps_calls_name_the_step_that_owns_the_other_end()
    {
        var (arch, project) = Sample();
        var calls = new ArchStepConnectionList(
            FromCalls: true,
            Outgoing: new[] { new ArchStepConnection("src/Arch/Grouping.cs", "Grouping.For", "s3", "Group Subsystems", 12) },
            Incoming: Array.Empty<ArchStepConnection>());

        string map = ArchQuickAskMap.Build(arch, project, "s2", calls)!;

        Assert.Contains("Grouping.For (src/Arch/Grouping.cs:12) in step Group Subsystems.", map);
    }

    [Fact]
    public void Partial_call_data_is_labelled_and_says_when_this_steps_anchor_was_skipped()
    {
        var (arch, project) = Sample();
        var calls = ArchStepConnectionList.Empty with { FromCalls = true };
        // The editor reports skipped anchors as "file:symbol", here with an absolute Windows path.
        var partial = new ArchCallCheckStatus(false, new[] { "C:\\repo\\src\\Arch\\Coverage.cs:Coverage.Evaluate", "src/Other.cs:Other.Run" });

        string map = ArchQuickAskMap.Build(arch, project, "s2", calls, partial)!;

        Assert.Contains("from the editor's call data (partial: 2 anchors not checked in time, including this step's): nothing outside the step.", map);
        Assert.Contains("The call data is partial: where the code shows a call it does not list, trust the code.", map);
    }

    [Fact]
    public void Partial_call_data_for_other_anchors_and_complete_data_are_told_apart()
    {
        var (arch, project) = Sample();
        var calls = ArchStepConnectionList.Empty with { FromCalls = true };

        string otherSkipped = ArchQuickAskMap.Build(arch, project, "s2", calls, new ArchCallCheckStatus(false, new[] { "src/Other.cs:Other.Run" }))!;
        Assert.Contains("(partial: 1 anchor not checked in time)", otherSkipped);
        Assert.DoesNotContain("including this step's", otherSkipped);

        string complete = ArchQuickAskMap.Build(arch, project, "s2", calls, new ArchCallCheckStatus(true, System.Array.Empty<string>()))!;
        Assert.DoesNotContain("partial", complete);
    }

    [Fact]
    public void A_project_gets_its_flow_and_links_without_a_focus_step()
    {
        var (arch, project) = Sample();

        string map = ArchQuickAskMap.Build(arch, project, focusStepId: null)!;

        Assert.Contains("Flow map of WonderBuild.Architecture (3 steps, 2 edges):", map);
        Assert.DoesNotContain("This step's flow", map);
        Assert.Contains("Depended on by: none.", map);
    }

    [Fact]
    public void An_unmapped_project_says_it_has_no_flow_and_still_gives_its_links()
    {
        var (arch, _) = Sample();
        var core = arch.Subsystems[1];

        string map = ArchQuickAskMap.Build(arch, core, focusStepId: null)!;

        Assert.Contains("WonderBuild.Core has no mapped flow yet", map);
        Assert.Contains("Depended on by: WonderBuild.Architecture.", map);
        Assert.DoesNotContain("How this map is made", map);
    }

    [Fact]
    public void QuickAskContext_OutlinesFoldersForUnmapped_SplitsFullAndOutlineForMapped_AndOutlinesNeighborsForSteps()
    {
        static ArchAnchor Anchor(string file) => new(file, "T.M", "Method", "h");
        static ArchStepNode Step(string id, params string[] files) =>
            new(id, "sub:a", id, "does " + id, Anchors: files.Select(Anchor).ToList());
        static WorkspaceArchitectureRecord Record(params ArchSubsystemNode[] subs) =>
            new("ws", "C:/ws", subs, Array.Empty<ArchSubsystemEdge>());

        var unmappedSub = new ArchSubsystemNode("sub:a", "A", "The A project.", new[] { "src/A/**" }, "src/A");
        var unmappedCtx = ArchRecordQueries.BuildQuickAskContext(Record(unmappedSub), "sub:a")!;
        Assert.Empty(unmappedCtx.AnchoredFiles);
        Assert.Equal(new[] { "src/A/**" }, unmappedCtx.OutlinePatterns);
        Assert.Equal("Outline of its folders", unmappedCtx.OutlineHeading);

        var eightSteps = Enumerable.Range(1, 8).Select(i => Step($"s{i}", $"src/A/F{i}.cs")).ToList();
        var mappedSub = unmappedSub with { Level1Graph = new ArchLevel1Graph("sub:a", eightSteps, Array.Empty<ArchStepEdge>()) };
        var mappedCtx = ArchRecordQueries.BuildQuickAskContext(Record(mappedSub), "sub:a")!;
        Assert.Equal(ArchRecordQueries.QuickAskFullFiles, mappedCtx.AnchoredFiles.Count);
        Assert.Equal(new[] { "src/A/F7.cs", "src/A/F8.cs" }, mappedCtx.OutlinePatterns);

        var chainSteps = new[] { Step("s1", "src/A/In.cs"), Step("s2", "src/A/Me.cs"), Step("s3", "src/A/Out.cs", "src/A/Me.cs"), Step("s4", "src/A/Far.cs") };
        var chainEdges = new[] { new ArchStepEdge("e1", "s1", "s2"), new ArchStepEdge("e2", "s2", "s3"), new ArchStepEdge("e3", "s3", "s4") };
        var chainSub = unmappedSub with { Level1Graph = new ArchLevel1Graph("sub:a", chainSteps, chainEdges) };
        var stepCtx = ArchRecordQueries.BuildQuickAskContext(Record(chainSub), "s2")!;
        Assert.Equal(new[] { "src/A/Me.cs" }, stepCtx.AnchoredFiles);
        Assert.Equal(new[] { "src/A/In.cs", "src/A/Out.cs" }, stepCtx.OutlinePatterns);
        Assert.Equal("Outline of the neighboring steps' files", stepCtx.OutlineHeading);
    }
}
