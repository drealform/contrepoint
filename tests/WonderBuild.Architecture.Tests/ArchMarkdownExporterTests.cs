using WonderBuild.Architecture;

using WonderBuild.Architecture.Level0;
namespace WonderBuild.Architecture.Tests;

public sealed class ArchMarkdownExporterTests
{
    private static ArchSubsystemNode Sub(string id, string title, ArchSubsystemTier tier = ArchSubsystemTier.Primary, string? note = null) =>
        new(id, title, "s", new[] { $"src/{title}/**" }, $"src/{title}", tier, InvariantNote: note);

    private static WorkspaceArchitectureRecord Record() =>
        WorkspaceArchitectureRecord.Empty("ws") with
        {
            Subsystems = new[]
            {
                Sub("sub:core", "Core", note: "No UI types"),
                Sub("sub:ui", "Ui \"main\""),
                Sub("sub:contracts", "Contracts", ArchSubsystemTier.SharedFoundation),
                Sub("sub:tests", "Tests", ArchSubsystemTier.TestSuite)
            },
            SubsystemEdges = new[]
            {
                new ArchSubsystemEdge("e1", "sub:ui", "sub:core"),
                new ArchSubsystemEdge("e2", "sub:core", "sub:contracts"),
                new ArchSubsystemEdge("e3", "sub:tests", "sub:core")
            },
            ForbiddenLevel0Edges = new[] { ArchForbiddenEdges.Key("sub:core", "sub:ui") }
        };

    [Fact]
    public void Level0_export_draws_subsystems_edges_and_rules_without_tests()
    {
        string md = ArchMarkdownExporter.ExportLevel0(Record());

        Assert.StartsWith("# Architecture", md);
        Assert.Contains("```mermaid\nflowchart LR".Replace("\n", Environment.NewLine), md);
        // Sorted by title: Contracts s1, Core s2, Ui s3.
        Assert.Contains("s1[(\"Contracts\")]", md);
        Assert.Contains("s3[\"Ui #quot;main#quot;\"]", md);
        Assert.Contains("s3 --> s2", md);
        Assert.Contains("s2 --x|avoid| s3", md);
        Assert.DoesNotContain("planned", md);
        Assert.DoesNotContain("classDef intent", md);
        Assert.DoesNotContain("Tests", md);
        Assert.Contains("## Dependencies to avoid", md);
        Assert.Contains("## Invariants", md);
        Assert.Contains("- **Core**: No UI types", md);
    }

    [Fact]
    public void Group_export_keeps_only_members_and_level0_wraps_groups_in_subgraphs()
    {
        var record = Record() with
        {
            SubsystemGroups = new[] { new ArchSubsystemGroup("grp:app", "App", null, new[] { "sub:core", "sub:ui" }) }
        };

        string all = ArchMarkdownExporter.ExportLevel0(record);
        Assert.Contains("subgraph g1[\"App\"]", all);

        string group = ArchMarkdownExporter.ExportLevel0(record, "grp:app");
        Assert.StartsWith("# Architecture: App", group);
        Assert.DoesNotContain("Contracts", group);
        Assert.DoesNotContain("subgraph", group);
        Assert.Contains("--x|avoid|", group);
    }

    [Fact]
    public void Level1_export_lists_steps_with_anchors_decisions_and_error_paths()
    {
        var l1 = new ArchLevel1Graph(
            "sub:core",
            new[]
            {
                new ArchStepNode("a", "sub:core", "Validate", "Checks input.", ArchStepKind.Step,
                    new[] { new ArchAnchor("src/Core/Validator.cs", "Validator.Check", "method", "sig") }, InvariantNote: "Never throws"),
                new ArchStepNode("b", "sub:core", "Valid?", "Branches.", ArchStepKind.Decision),
                new ArchStepNode("c", "sub:core", "Charge", "Charges.", ArchStepKind.Step)
            },
            new[]
            {
                new ArchStepEdge("e1", "a", "b"),
                new ArchStepEdge("e2", "b", "c", "yes"),
                new ArchStepEdge("e3", "b", "a", "retry", IsErrorBranch: true)
            },
            // The portal arrives at this flow's "a"; its target step is the other project's (here it shares the name "c").
            Portals: new[]
            {
                new ArchExternalPortal("p", "sub:ui", "c", "from UI", IsIncoming: true, FromStepId: "a"),
                new ArchExternalPortal("q", "sub:ui", "c", "to UI")
            });
        var record = Record();
        record = record with { Subsystems = record.Subsystems.Select(s => s.Id == "sub:core" ? s with { Level1Graph = l1 } : s).ToList() };

        string md = ArchMarkdownExporter.ExportLevel1(record, "sub:core")!;

        Assert.StartsWith("# Core: flow", md);
        Assert.Contains("n2{\"Valid?\"}", md);
        Assert.Contains("n1 --> n2", md);
        Assert.Contains("n2 -->|\"yes\"| n3", md);
        Assert.Contains("n2 -.->|\"retry\"| n1", md);
        Assert.Contains("p1([\"Ui #quot;main#quot;\"])", md);
        Assert.Contains("p1 -.-> n1", md);
        // Never linked by the other project's step, and a portal that names no step of this flow stands alone.
        Assert.DoesNotContain("p1 -.-> n3", md);
        Assert.Contains("p2([", md);
        Assert.DoesNotContain("-.-> p2", md);
        Assert.Contains("- **Validate** (`src/Core/Validator.cs` : `Validator.Check`): Checks input.", md);
        Assert.Contains("  - Invariant: Never throws", md);
        Assert.Contains("- **Charge**: Charges.", md);
        Assert.DoesNotContain("planned", md);
        Assert.Null(ArchMarkdownExporter.ExportLevel1(record, "sub:ui"));
    }

    // "New (non-duplicate) event" as unquoted edge text broke the Mermaid parse at the bracket.
    [Fact]
    public void Level1_edge_text_is_quoted_so_brackets_quotes_and_pipes_never_end_it()
    {
        var l1 = new ArchLevel1Graph(
            "sub:core",
            new[]
            {
                new ArchStepNode("a", "sub:core", "Consume", "Reads events."),
                new ArchStepNode("b", "sub:core", "Transition", "Moves state.", ArchStepKind.Decision)
            },
            new[] { new ArchStepEdge("e1", "a", "b", "New (non-duplicate) [x] {y} \"z\" | w") });
        var record = Record();
        record = record with { Subsystems = record.Subsystems.Select(s => s.Id == "sub:core" ? s with { Level1Graph = l1 } : s).ToList() };

        string md = ArchMarkdownExporter.ExportLevel1(record, "sub:core")!;

        Assert.Contains("n1 -->|\"New (non-duplicate) [x] {y} #quot;z#quot; #124; w\"| n2", md);
    }

    [Fact]
    public void A_flow_mapped_as_several_flows_exports_one_subgraph_and_one_heading_per_flow()
    {
        var graph = new ArchLevel1Graph("sub:core",
            new[]
            {
                new ArchStepNode("step:a", "sub:core", "Start run", "Starts.", FlowId: "flow:run"),
                new ArchStepNode("step:b", "sub:core", "Draft plan", "Drafts.", FlowId: "flow:plan"),
                new ArchStepNode("step:c", "sub:core", "Execute", "Runs.", FlowId: "flow:run"),
                new ArchStepNode("step:d", "sub:core", "Loose", "In no flow.")
            },
            new[] { new ArchStepEdge("e", "step:b", "step:a") },
            Flows: new[] { new ArchLevel1Flow("flow:run", "Run pipeline"), new ArchLevel1Flow("flow:plan", "Plan drafting") });
        var arch = new WorkspaceArchitectureRecord("ws", "C:/Fake",
            new[] { new ArchSubsystemNode("sub:core", "Core", "Core", new[] { "src/Core/**" }, "src/Core", Level1Graph: graph) },
            Array.Empty<ArchSubsystemEdge>());

        string md = ArchMarkdownExporter.ExportLevel1(arch, "sub:core")!;

        Assert.Contains("  subgraph f1[\"Run pipeline\"]\n    n1[\"Start run\"]\n    n3[\"Execute\"]\n  end", md.Replace("\r\n", "\n"));
        Assert.Contains("  subgraph f2[\"Plan drafting\"]\n    n2[\"Draft plan\"]\n  end\n  n4[\"Loose\"]", md.Replace("\r\n", "\n"));
        Assert.Contains("n2 --> n1", md);
        int run = md.IndexOf("### Run pipeline", StringComparison.Ordinal);
        int plan = md.IndexOf("### Plan drafting", StringComparison.Ordinal);
        int other = md.IndexOf("### Other steps", StringComparison.Ordinal);
        Assert.True(run > 0 && run < md.IndexOf("**Execute**", StringComparison.Ordinal));
        Assert.True(plan > run && other > plan && md.IndexOf("**Loose**", StringComparison.Ordinal) > other);
    }
}
