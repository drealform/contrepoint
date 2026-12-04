using System;
using System.Collections.Generic;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Staging.Services;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using Xunit;

namespace WonderBuild.Presentation.Staging.Tests.Services;

public sealed class StagingGraphEvaluatorTests
{
    [Fact]
    public void RefreshPrerequisiteLocks_WhenNoDependencies_ClearsLocks()
    {
        var m1 = new MutationVertex { Id = "m1", Action = MutationAction.ReplaceBlock, FilePath = "src/A.cs" };
        var m2 = new MutationVertex { Id = "m2", Action = MutationAction.ReplaceBlock, FilePath = "src/B.cs" };

        StagingGraphEvaluator.RefreshPrerequisiteLocks(new[] { m1, m2 });

        Assert.False(m1.IsLockedByPrerequisite);
        Assert.Null(m1.PrerequisiteLockMessage);
        Assert.False(m2.IsLockedByPrerequisite);
        Assert.Null(m2.PrerequisiteLockMessage);
    }

    [Fact]
    public void RefreshPrerequisiteLocks_WhenDependentOnUnappliedCreateFile_LocksDependent()
    {
        var create = new MutationVertex
        {
            Id = "c1",
            Action = MutationAction.CreateFile,
            FilePath = "src/NewService.cs",
            State = MutationState.Pending
        };

        var dependent = new MutationVertex
        {
            Id = "d1",
            Action = MutationAction.ReplaceBlock,
            FilePath = "src/Consumer.cs",
            DependsOn = new[] { "c1" },
            State = MutationState.Pending
        };

        var queue = new[] { create, dependent };
        StagingGraphEvaluator.RefreshPrerequisiteLocks(queue);

        Assert.False(create.IsLockedByPrerequisite);
        Assert.True(dependent.IsLockedByPrerequisite);
        Assert.Equal("♄ Locked: Awaiting 'NewService.cs'", dependent.PrerequisiteLockMessage);

        // When the prerequisite file creation is applied, lock must be released
        create.State = MutationState.Applied;
        StagingGraphEvaluator.RefreshPrerequisiteLocks(queue);

        Assert.False(dependent.IsLockedByPrerequisite);
        Assert.Null(dependent.PrerequisiteLockMessage);
    }

    [Fact]
    public void RefreshPrerequisiteLocks_LocksThroughTheNeedsChain_AndLeavesIndependentChangesOpen()
    {
        var create = new MutationVertex { Id = "c1", Action = MutationAction.CreateFile, FilePath = "src/Filter.cs" };
        var middle = new MutationVertex { Id = "m2", Action = MutationAction.ReplaceSymbol, FilePath = "src/Program.cs", DependsOn = new[] { "c1" } };
        var last = new MutationVertex { Id = "m3", Action = MutationAction.ReplaceSymbol, FilePath = "src/Program.cs", DependsOn = new[] { "m2" } };
        // Later in the same file, but needs nothing: stays open.
        var independent = new MutationVertex { Id = "m4", Action = MutationAction.ReplaceSymbol, FilePath = "src/Program.cs" };
        // Needs only an edit that needs nothing: stays open.
        var other = new MutationVertex { Id = "m5", Action = MutationAction.ReplaceSymbol, FilePath = "src/Program.cs", DependsOn = new[] { "m4" } };
        // A needs cycle must not hang.
        var cycleA = new MutationVertex { Id = "x1", Action = MutationAction.ReplaceSymbol, FilePath = "src/X.cs", DependsOn = new[] { "x2" } };
        var cycleB = new MutationVertex { Id = "x2", Action = MutationAction.ReplaceSymbol, FilePath = "src/X.cs", DependsOn = new[] { "x1" } };

        var queue = new[] { create, middle, last, independent, other, cycleA, cycleB };
        StagingGraphEvaluator.RefreshPrerequisiteLocks(queue);

        Assert.True(middle.IsLockedByPrerequisite);
        Assert.True(last.IsLockedByPrerequisite);
        Assert.Equal("♄ Locked: Awaiting 'Filter.cs'", last.PrerequisiteLockMessage);
        Assert.False(independent.IsLockedByPrerequisite);
        Assert.False(other.IsLockedByPrerequisite);
        Assert.False(cycleA.IsLockedByPrerequisite);
        Assert.False(cycleB.IsLockedByPrerequisite);

        create.State = MutationState.Applied;
        StagingGraphEvaluator.RefreshPrerequisiteLocks(queue);

        Assert.False(last.IsLockedByPrerequisite);
    }
}
