using WonderBuild.Architecture;

using WonderBuild.Architecture.Level1;
namespace WonderBuild.Architecture.Tests;

/// <summary>A process followed from one step across projects: transitions, calls into other projects' steps, hops.</summary>
public sealed class ArchProcessTraceTests
{
    private static ArchStepNode Step(string id, string sub, string file, string symbol) =>
        new(id, sub, id.Replace("step:", string.Empty), "s", Anchors: new[] { new ArchAnchor(file, symbol, "method", string.Empty) });

    private static WorkspaceArchitectureRecord Record() => new(
        "ws", "C:/Repo",
        new[]
        {
            new ArchSubsystemNode("sub:ui", "Ui", "s", new[] { "src/Ui/**" }, "src/Ui", Level1Graph: new ArchLevel1Graph("sub:ui",
                new[] { Step("step:click", "sub:ui", "src/Ui/View.cs", "View.Click"), Step("step:show", "sub:ui", "src/Ui/View.cs", "View.Show") },
                new[] { new ArchStepEdge("e1", "step:click", "step:show", "ok") })),
            new ArchSubsystemNode("sub:core", "Core", "s", new[] { "src/Core/**" }, "src/Core", Level1Graph: new ArchLevel1Graph("sub:core",
                new[] { Step("step:run", "sub:core", "src/Core/Engine.cs", "Engine.Run"), Step("step:save", "sub:core", "src/Core/Engine.cs", "Engine.Save") },
                new[] { new ArchStepEdge("e2", "step:run", "step:save") },
                Portals: new[] { new ArchExternalPortal("p1", "sub:data", null, "Persist") })),
            new ArchSubsystemNode("sub:data", "Data", "s", new[] { "src/Data/**" }, "src/Data", Level1Graph: new ArchLevel1Graph("sub:data",
                new[] { Step("step:write", "sub:data", "src/Data/Store.cs", "Store.Write"), Step("step:flush", "sub:data", "src/Data/Store.cs", "Store.Flush") },
                new[] { new ArchStepEdge("e3", "step:flush", "step:write") })),
            new ArchSubsystemNode("sub:none", "Unmapped", "s", new[] { "src/None/**" }, "src/None")
        },
        Array.Empty<ArchSubsystemEdge>());

    // The click's code calls into Core's run (and into unmapped code, which leads nowhere).
    private static ArchStepConnectionList? Calls(ArchSubsystemNode sub, ArchStepNode step) => step.Id == "step:click"
        ? new ArchStepConnectionList(true,
            new[] { new ArchStepConnection("src/Core/Engine.cs", "Engine.Run()", null, null, 12), new ArchStepConnection("src/None/X.cs", "X.Y", null, null, 3) },
            Array.Empty<ArchStepConnection>())
        : null;

    [Fact]
    public void Follows_transitions_then_calls_into_other_projects_then_the_hop_where_a_path_ends()
    {
        var trace = ArchProcessTrace.Build(Record(), "sub:ui", "step:click", Calls);

        Assert.Equal(new[] { "step:click", "step:show", "step:run", "step:save", "step:flush", "step:write" }, trace.Entries.Select(e => e.StepId));
        Assert.Equal(new[] { ArchTraceVia.Start, ArchTraceVia.Transition, ArchTraceVia.Code, ArchTraceVia.Transition, ArchTraceVia.Hop, ArchTraceVia.Transition },
            trace.Entries.Select(e => e.Via));
        Assert.Equal("ok", trace.Entries[1].ViaText);
        Assert.Equal("Engine.Run", trace.Entries[2].ViaText);
        Assert.True(trace.Entries[2].FromCalls);
        // A hop with no step named enters the flow where nothing leads (Flush, not the first-listed Write)...
        Assert.Equal("Persist", trace.Entries[4].ViaText);
        Assert.Equal(new[] { 0, 1, 1, 2, 3, 4 }, trace.Entries.Select(e => e.Depth));
        Assert.Equal(new[] { "sub:ui", "sub:core", "sub:data" }, trace.SubsystemIds);
        Assert.True(trace.CrossesProjects);
        Assert.False(trace.IsTruncated);
    }

    [Fact]
    public void A_type_use_into_a_file_several_steps_share_lands_on_the_first_step_anchoring_a_member_of_the_type()
    {
        // Core's Run and Save both anchor members of Engine in Engine.cs; the type use names only "Engine".
        ArchStepConnectionList? Uses(ArchSubsystemNode sub, ArchStepNode step) => step.Id == "step:click"
            ? new ArchStepConnectionList(true,
                new[] { new ArchStepConnection("src/Core/Engine.cs", "Engine", null, null, IsTypeUse: true) },
                Array.Empty<ArchStepConnection>())
            : null;

        var trace = ArchProcessTrace.Build(Record(), "sub:ui", "step:click", Uses);

        var code = Assert.Single(trace.Entries, e => e.Via == ArchTraceVia.Code);
        Assert.Equal("step:run", code.StepId);
        Assert.Equal("Engine", code.ViaText);
        Assert.False(code.FromCalls);
    }

    [Fact]
    public void A_hop_is_not_taken_from_an_error_handler_end()
    {
        var record = Record();
        var core = record.Subsystems[1];
        var l1 = core.Level1Graph!;
        // Run branches to a failure handler first, then to Save: the hop belongs to Save's end, not the handler's.
        var failed = Step("step:failed", "sub:core", "src/Core/Engine.cs", "Engine.Fail") with { Kind = ArchStepKind.ErrorHandler };
        var withHandler = core with
        {
            Level1Graph = l1 with
            {
                Steps = l1.Steps.Append(failed).ToList(),
                Edges = new[] { new ArchStepEdge("e0", "step:run", "step:failed", "error", IsErrorBranch: true) }.Concat(l1.Edges).ToList()
            }
        };
        record = record with { Subsystems = record.Subsystems.Select(s => s.Id == core.Id ? withHandler : s).ToList() };

        var trace = ArchProcessTrace.Build(record, "sub:core", "step:run", (_, _) => null);

        Assert.Equal(new[] { "step:run", "step:failed", "step:save", "step:flush", "step:write" }, trace.Entries.Select(e => e.StepId));
        var hop = Assert.Single(trace.Entries, e => e.Via == ArchTraceVia.Hop);
        Assert.Equal(2, hop.Depth);   // from Save (depth 1), not from the handler
    }

    [Fact]
    public void Stays_in_one_project_without_links_and_stops_at_the_limit()
    {
        var alone = ArchProcessTrace.Build(Record(), "sub:core", "step:save", (_, _) => null);
        // Save ends the path, so Core's hop carries it into Data.
        Assert.True(alone.CrossesProjects);

        var inUi = ArchProcessTrace.Build(Record(), "sub:ui", "step:show", (_, _) => null);
        Assert.False(inUi.CrossesProjects);

        var cut = ArchProcessTrace.Build(Record(), "sub:ui", "step:click", Calls, max: 2);
        Assert.Equal(2, cut.Entries.Count);
        Assert.True(cut.IsTruncated);

        Assert.Empty(ArchProcessTrace.Build(Record(), "sub:none", "step:x", Calls).Entries);
    }
}
