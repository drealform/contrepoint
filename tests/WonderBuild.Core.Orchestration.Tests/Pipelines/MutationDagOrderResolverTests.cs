using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.Orchestration.Pipelines;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Models;
using Xunit;

namespace WonderBuild.Core.Tests.Pipelines;

public sealed class MutationDagOrderResolverTests
{
    [Fact]
    public void ResolveExecutionOrder_EmptyOrSingleItem_ReturnsSameItems()
    {
        var empty = MutationDagOrderResolver.ResolveExecutionOrder(Array.Empty<TargetChangeItem>());
        Assert.Empty(empty);

        var single = new[]
        {
            new TargetChangeItem("t1", "FileA.cs", "Desc", "SymbolA", MutationAction.ReplaceBlock, "anchor", ChallengeLevel.Moderate, 1)
        };

        var result = MutationDagOrderResolver.ResolveExecutionOrder(single);
        Assert.Single(result);
        Assert.Equal("t1", result[0].Id);
    }

    [Fact]
    public void ResolveExecutionOrder_NullEntryInDependsOn_IsIgnored()
    {
        var items = new[]
        {
            new TargetChangeItem("t2", "FileB.cs", "Desc2", "SymB", MutationAction.ReplaceBlock, "a2", ChallengeLevel.Moderate, 1, new string[] { null!, "t1" }),
            new TargetChangeItem("t1", "FileA.cs", "Desc1", "SymA", MutationAction.ReplaceBlock, "a1", ChallengeLevel.Moderate, 2)
        };

        var ordered = MutationDagOrderResolver.ResolveExecutionOrder(items);

        Assert.Equal(new[] { "t1", "t2" }, ordered.Select(t => t.Id));
    }

    [Fact]
    public void ResolveExecutionOrder_FinishesTheManualLane_WhateverFilesItsChangesConcern()
    {
        TargetChangeItem Item(string id, string file, MutationAction action, int order) =>
            new(id, file, "d", id, action, "a", ChallengeLevel.Moderate, order);

        var ordered = MutationDagOrderResolver.ResolveExecutionOrder(new[]
        {
            Item("h1", "", MutationAction.Manual, 1),
            Item("a1", "A.cs", MutationAction.ReplaceBlock, 2),
            Item("h2", "A.cs", MutationAction.Manual, 3), // concerns A.cs, yet it is no edit of it
            Item("a2", "A.cs", MutationAction.ReplaceBlock, 4)
        });

        Assert.Equal(new[] { "h1", "h2", "a1", "a2" }, ordered.Select(t => t.Id));
    }

    [Fact]
    public void ResolveExecutionOrder_LinearDependencies_OrdersTopologically()
    {
        // t3 depends on t2; t2 depends on t1
        var items = new[]
        {
            new TargetChangeItem("t3", "FileC.cs", "Desc3", "SymC", MutationAction.ReplaceBlock, "a3", ChallengeLevel.Moderate, 1, new[] { "t2" }),
            new TargetChangeItem("t1", "FileA.cs", "Desc1", "SymA", MutationAction.ReplaceBlock, "a1", ChallengeLevel.Moderate, 1),
            new TargetChangeItem("t2", "FileB.cs", "Desc2", "SymB", MutationAction.ReplaceBlock, "a2", ChallengeLevel.Moderate, 1, new[] { "t1" })
        };

        var ordered = MutationDagOrderResolver.ResolveExecutionOrder(items);

        Assert.Equal(3, ordered.Count);
        Assert.Equal("t1", ordered[0].Id);
        Assert.Equal("t2", ordered[1].Id);
        Assert.Equal("t3", ordered[2].Id);

        // ExecutionOrder sequence is 1, 2, 3
        Assert.Equal(1, ordered[0].ExecutionOrder);
        Assert.Equal(2, ordered[1].ExecutionOrder);
        Assert.Equal(3, ordered[2].ExecutionOrder);
    }

    [Fact]
    public void ResolveExecutionOrder_ClustersSameFile_WhenIndependent()
    {
        // Two files, multiple independent changes: FileA (t1, t2), FileB (t3, t4)
        var items = new[]
        {
            new TargetChangeItem("t3", "FileB.cs", "B1", "SymB1", MutationAction.ReplaceBlock, "a", ChallengeLevel.Moderate, 1),
            new TargetChangeItem("t1", "FileA.cs", "A1", "SymA1", MutationAction.ReplaceBlock, "a", ChallengeLevel.Moderate, 1),
            new TargetChangeItem("t4", "FileB.cs", "B2", "SymB2", MutationAction.ReplaceBlock, "a", ChallengeLevel.Moderate, 2),
            new TargetChangeItem("t2", "FileA.cs", "A2", "SymA2", MutationAction.ReplaceBlock, "a", ChallengeLevel.Moderate, 2)
        };

        var ordered = MutationDagOrderResolver.ResolveExecutionOrder(items);

        Assert.Equal(4, ordered.Count);

        // Should cluster FileA together or FileB together rather than alternating A -> B -> A -> B
        string firstFile = ordered[0].FilePath;
        Assert.Equal(firstFile, ordered[1].FilePath);

        string secondFile = ordered[2].FilePath;
        Assert.NotEqual(firstFile, secondFile);
        Assert.Equal(secondFile, ordered[3].FilePath);
    }

    [Fact]
    public void ResolveExecutionOrder_CyclicDependency_RecoversDeterministicallyWithoutDroppingItems()
    {
        // t1 depends on t2, and t2 depends on t1 (Cycle)
        // t3 is independent
        var items = new[]
        {
            new TargetChangeItem("t1", "FileA.cs", "A", "SymA", MutationAction.ReplaceBlock, "a", ChallengeLevel.Moderate, 1, new[] { "t2" }),
            new TargetChangeItem("t2", "FileB.cs", "B", "SymB", MutationAction.ReplaceBlock, "b", ChallengeLevel.Moderate, 1, new[] { "t1" }),
            new TargetChangeItem("t3", "FileC.cs", "C", "SymC", MutationAction.ReplaceBlock, "c", ChallengeLevel.Moderate, 1)
        };

        var ordered = MutationDagOrderResolver.ResolveExecutionOrder(items);

        // Must still include all 3 items without looping infinitely
        Assert.Equal(3, ordered.Count);
        Assert.Contains(ordered, x => x.Id == "t1");
        Assert.Contains(ordered, x => x.Id == "t2");
        Assert.Contains(ordered, x => x.Id == "t3");

        // Independent item t3 must be first since it has 0 dependencies
        Assert.Equal("t3", ordered[0].Id);
    }

    [Fact]
    public void ResolveExecutionOrder_DomainMutationTargetOverload_WorksEqually()
    {
        var targets = new[]
        {
            new MutationTarget("m2", "FileB.cs", "Desc2", "SymB", MutationAction.ReplaceBlock, "anchor2", "Moderate", 2, new[] { "m1" }),
            new MutationTarget("m1", "FileA.cs", "Desc1", "SymA", MutationAction.ReplaceBlock, "anchor1", "Moderate", 1, Array.Empty<string>())
        };

        var ordered = MutationDagOrderResolver.ResolveExecutionOrder(targets);

        Assert.Equal(2, ordered.Count);
        Assert.Equal("m1", ordered[0].Id);
        Assert.Equal("m2", ordered[1].Id);
        Assert.Equal(1, ordered[0].ExecutionOrder);
        Assert.Equal(2, ordered[1].ExecutionOrder);
    }
}
