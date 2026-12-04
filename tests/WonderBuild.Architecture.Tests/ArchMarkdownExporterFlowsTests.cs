using WonderBuild.Architecture;

namespace WonderBuild.Architecture.Tests;

public sealed class ArchMarkdownExporterFlowsTests
{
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
