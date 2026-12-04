using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Architecture;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Common;
using Xunit;

namespace WonderBuild.Architecture.Tests.Presentation;

public sealed class ArchReadAloudTextTests
{
    private static WorkspaceArchitectureRecord Sample()
    {
        var flow = new ArchLevel1Graph(
            "sub:arch",
            new[]
            {
                new ArchStepNode("s1", "sub:arch", "Build Prompt", "Formats the outline into a prompt", InvariantNote: "Stays in budget"),
                new ArchStepNode("s2", "sub:arch", "Execute Request", "")
            },
            new[]
            {
                new ArchStepEdge("e1", "s1", "s2", ConditionLabel: "on refresh"),
                new ArchStepEdge("e2", "s2", "s1", IsParallel: true)
            });
        var arch = new ArchSubsystemNode("sub:arch", "Architecture.Llm", "Maps flows with an LLM.", Array.Empty<string>(), "src/A", Level1Graph: flow);
        var core = new ArchSubsystemNode("sub:core", "Core", "", Array.Empty<string>(), "src/C");
        return new WorkspaceArchitectureRecord(
            "ws", null, new[] { arch, core },
            new[] { new ArchSubsystemEdge("edge", "sub:arch", "sub:core", ReferenceCount: 2) },
            SubsystemGroups: new[] { new ArchSubsystemGroup("grp:1", "Brains", "The UI shells", new[] { "sub:core", "sub:arch" }) });
    }

    [Fact]
    public void Nodes_read_their_name_description_and_note_as_sentences()
    {
        var arch = Sample();

        Assert.Equal("Build Prompt. Formats the outline into a prompt. Note: Stays in budget.", ArchReadAloudText.ForNode(arch, "s1"));
        Assert.Equal("Execute Request.", ArchReadAloudText.ForNode(arch, "s2"));
        Assert.Equal("Architecture.Llm. Maps flows with an LLM.", ArchReadAloudText.ForNode(arch, "sub:arch"));
        Assert.Equal("Brains. The UI shells.", ArchReadAloudText.ForNode(arch, "grp:1"));
        Assert.Null(ArchReadAloudText.ForNode(arch, "missing"));
    }

    [Fact]
    public void Edges_read_their_ends_and_a_transition_its_condition()
    {
        var arch = Sample();

        Assert.Equal("Build Prompt to Execute Request. When: on refresh.", ArchReadAloudText.ForEdge(arch, ArchEdgeIds.Flow("e1"), "sub:arch"));
        Assert.Null(ArchReadAloudText.ForEdge(arch, ArchEdgeIds.Flow("e1"), "sub:core"));
        Assert.Equal("Execute Request to Build Prompt. Runs in parallel.", ArchReadAloudText.ForEdge(arch, ArchEdgeIds.Flow("e2"), "sub:arch"));
        Assert.Equal("Architecture.Llm depends on Core.", ArchReadAloudText.ForEdge(arch, ArchEdgeIds.Dependency("sub:arch", "sub:core"), null));
    }

    [Fact]
    public void Read_goes_before_the_destructive_actions_and_speaks_the_text()
    {
        var actions = new List<ArchActionItem>
        {
            new("Open group", new RelayCommand(() => { })),
            new("Ungroup", new RelayCommand(() => { }), IsDestructive: true)
        };
        string? spoken = null;

        var withRead = ArchReadAloudText.WithReadItem(actions, "Brains.", isReading: false, t => spoken = t, () => { });

        Assert.Equal(new[] { "Open group", ArchReadAloudText.ReadLabel, "Ungroup" }, withRead.Select(a => a.Label));
        withRead[1].Command.Execute(null);
        Assert.Equal("Brains.", spoken);
    }

    [Fact]
    public void While_reading_the_item_stops_and_without_text_there_is_none()
    {
        var actions = new List<ArchActionItem> { new("Open", new RelayCommand(() => { })) };
        bool stopped = false;

        var reading = ArchReadAloudText.WithReadItem(actions, null, isReading: true, _ => { }, () => stopped = true);
        reading[^1].Command.Execute(null);

        Assert.Equal(ArchReadAloudText.StopLabel, reading[^1].Label);
        Assert.True(stopped);
        Assert.Same(actions, ArchReadAloudText.WithReadItem(actions, " ", isReading: false, _ => { }, () => { }));
    }
}
