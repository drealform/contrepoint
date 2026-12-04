using System;
using System.Linq;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Llm;
using WonderBuild.Architecture.Level1;
using Xunit;

namespace WonderBuild.Architecture.Tests.Llm;

/// <summary>An Update keeps the user's hand corrections of a flow's transitions: edited edges win, deleted ones stay out.</summary>
public class ArchEdgeCorrectionReconcileTests
{
    private static ArchStepNode Step(string id) => new(id, "sub:core", id, "b");

    [Fact]
    public void An_update_keeps_edited_edges_and_does_not_bring_back_deleted_ones()
    {
        var existing = new ArchLevel1Graph(
            "sub:core",
            new[] { Step("step:a"), Step("step:b"), Step("step:c") },
            new[]
            {
                new ArchStepEdge("edge:step:a->step:b", "step:a", "step:b", "Encounter won", IsUserEdited: true),
                new ArchStepEdge("edge:step:b->step:c", "step:b", "step:c", "model label")
            },
            RemovedEdgeKeys: new[] { "step:a->step:c" });
        var incoming = new ArchLevel1Graph(
            "sub:core",
            new[] { Step("step:a"), Step("step:b"), Step("step:c") },
            new[]
            {
                new ArchStepEdge("edge:step:a->step:b", "step:a", "step:b", "AutoWinTiers hit"),   // the model's label
                new ArchStepEdge("edge:step:b->step:c", "step:b", "step:c", "new model label"),
                new ArchStepEdge("edge:step:a->step:c", "step:a", "step:c")                        // deleted by the user
            });

        var merged = ArchPatchReconciler.MergeLevel1(existing, incoming);

        Assert.Equal("Encounter won", Assert.Single(merged.Edges, e => e.PairKey == "step:a->step:b").ConditionLabel);
        Assert.Equal("new model label", Assert.Single(merged.Edges, e => e.PairKey == "step:b->step:c").ConditionLabel);
        Assert.DoesNotContain(merged.Edges, e => e.PairKey == "step:a->step:c");
        Assert.Equal(new[] { "step:a->step:c" }, merged.RemovedEdgeKeys);
    }

    [Fact]
    public void An_edited_edge_the_model_no_longer_returns_stays_while_both_steps_do()
    {
        var existing = new ArchLevel1Graph(
            "sub:core",
            new[] { Step("step:a"), Step("step:b") },
            new[] { new ArchStepEdge("edge:step:a->step:b", "step:a", "step:b", "mine", IsErrorBranch: true, IsUserEdited: true) });
        var incoming = new ArchLevel1Graph("sub:core", new[] { Step("step:a"), Step("step:b") }, Array.Empty<ArchStepEdge>());

        var edge = Assert.Single(ArchPatchReconciler.MergeLevel1(existing, incoming).Edges);

        Assert.Equal("mine", edge.ConditionLabel);
        Assert.True(edge.IsErrorBranch);
    }

    [Fact]
    public void An_edited_normal_edge_does_not_replace_the_error_edge_between_the_same_steps()
    {
        var existing = new ArchLevel1Graph(
            "sub:core",
            new[] { Step("step:a"), Step("step:b") },
            new[]
            {
                new ArchStepEdge("edge:step:a->step:b", "step:a", "step:b", "mine", IsUserEdited: true),
                new ArchStepEdge("edge:step:a->step:b", "step:a", "step:b", "fails", IsErrorBranch: true)
            });
        var incoming = new ArchLevel1Graph(
            "sub:core",
            new[] { Step("step:a"), Step("step:b") },
            new[]
            {
                new ArchStepEdge("edge:step:a->step:b", "step:a", "step:b", "model label"),
                new ArchStepEdge("edge:step:a->step:b", "step:a", "step:b", "model error", IsErrorBranch: true)
            });

        var edges = ArchPatchReconciler.MergeLevel1(existing, incoming).Edges;

        Assert.Equal(2, edges.Count);
        Assert.Equal("mine", Assert.Single(edges, e => !e.IsErrorBranch).ConditionLabel);
        Assert.Equal("model error", Assert.Single(edges, e => e.IsErrorBranch).ConditionLabel);
    }

    [Fact]
    public void An_edge_the_user_turned_into_an_error_branch_is_not_brought_back_as_a_normal_edge()
    {
        var existing = new ArchLevel1Graph(
            "sub:core",
            new[] { Step("step:a"), Step("step:b") },
            new[] { new ArchStepEdge("edge:step:a->step:b", "step:a", "step:b", "mine", IsErrorBranch: true, IsUserEdited: true) });
        var incoming = new ArchLevel1Graph(
            "sub:core",
            new[] { Step("step:a"), Step("step:b") },
            new[] { new ArchStepEdge("edge:step:a->step:b", "step:a", "step:b", "model label") });

        var edge = Assert.Single(ArchPatchReconciler.MergeLevel1(existing, incoming).Edges);

        Assert.Equal("mine", edge.ConditionLabel);
        Assert.True(edge.IsErrorBranch);
    }
}
