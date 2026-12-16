using WonderBuild.Core.Models;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Tests;

public class MutationVertexTests
{
    // The formatting rules are covered by MutationBadgeFormatterTests; these only check the vertex wiring.
    [Fact]
    public void SearchAnchorDisplay_TruncatesCrLfAnchors()
    {
        var vertex = new MutationVertex { SearchAnchor = "using System;\r\nusing System.Collections.Generic;\r\nusing System.IO;\r\nusing System.Linq;" };
        var display = vertex.SearchAnchorDisplay.Replace("\r\n", "\n");
        Assert.Equal("using System;\nusing System.Collections.Generic;... (+2 lines)", display);
    }

    [Theory]
    [InlineData(MutationAction.DeleteSymbol, true)]   // every delete gets the delete colour, not only Delete file
    [InlineData(MutationAction.DeleteBlock, true)]
    [InlineData(MutationAction.DeleteFile, true)]
    [InlineData(MutationAction.ReplaceSymbol, false)]
    public void IsDeleteAction_CoversEveryDelete(MutationAction action, bool expected)
    {
        Assert.Equal(expected, new MutationVertex { Action = action }.IsDeleteAction);
    }

    [Fact]
    public void IsReadyStatus_OnlyWhileTheChipSaysReady()
    {
        var vertex = new MutationVertex { Action = MutationAction.ReplaceSymbol };
        Assert.False(vertex.IsReadyStatus);   // pending, no code yet

        vertex.ReplacementCode = "void M() { }";
        Assert.True(vertex.IsReadyStatus);
        Assert.Contains("READY", vertex.StatusBadgeText);

        vertex.State = MutationState.Active;
        Assert.False(vertex.IsReadyStatus);   // armed: the chip says ACTIVE
    }

    [Fact]
    public void SymbolScopeBadge_PassesFileLevelScopeToTheFormatter()
    {
        var vertex = new MutationVertex
        {
            Action = MutationAction.ReplaceBlock,
            FilePath = "src/App.cs",
            TargetSymbol = "App.cs"
        };

        Assert.Equal("▤ Replace at file root", vertex.SymbolScopeBadge);
    }

    [Theory]
    [InlineData(MutationAction.ReplaceSymbol, "Execute", true, false)]
    [InlineData(MutationAction.ReplaceBlock, "Execute", false, false)]
    [InlineData(MutationAction.InsertBefore, "app.CS", false, true)]
    [InlineData(MutationAction.ReplaceFile, "Other", false, true)]
    public void ScopeFlags_AreDerivedFromActionAndSymbol(
        MutationAction action,
        string targetSymbol,
        bool expectedWholeSymbol,
        bool expectedFileLevel)
    {
        var vertex = new MutationVertex { Action = action, FilePath = "src/App.cs", TargetSymbol = targetSymbol };

        Assert.Equal(expectedWholeSymbol, vertex.ReplacesEntireSymbol);
        Assert.Equal(expectedFileLevel, vertex.IsFileLevel);
    }

    [Fact]
    public void DisplayCodeAndLoading_EvaluatesCodeAndFileDeletionState()
    {
        var deleteVertex = new MutationVertex
        {
            Action = MutationAction.DeleteFile,
            FilePath = "src/Legacy/DeadCode.cs",
            ReplacementCode = null,
            State = MutationState.Pending
        };
        Assert.Contains("[FILE MARKED FOR DELETION]", deleteVertex.DisplayCode);
        Assert.Contains("src/Legacy/DeadCode.cs", deleteVertex.DisplayCode);
        Assert.False(deleteVertex.CanLoad);
        Assert.True(deleteVertex.IsLoaded);
        Assert.True(deleteVertex.CanArm);

        var emptyModify = new MutationVertex { Action = MutationAction.ReplaceBlock, ReplacementCode = null };
        Assert.Empty(emptyModify.DisplayCode);
    }

    [Fact]
    public void ReplacementCodeAssignment_NotifiesCanArmAndEnablesDirectApply()
    {
        var vertex = new MutationVertex
        {
            Action = MutationAction.ReplaceBlock,
            FilePath = "src/Test.cs",
            State = MutationState.Pending,
            IsSynthesizing = true,
            ReplacementCode = null
        };

        Assert.False(vertex.IsLoaded);
        Assert.False(vertex.CanArm);

        vertex.ReplacementCode = "   "; // whitespace is not code
        Assert.False(vertex.IsLoaded);
        Assert.False(vertex.CanArm);

        var notifiedProps = new System.Collections.Generic.List<string>();
        vertex.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != null) notifiedProps.Add(e.PropertyName);
        };

        vertex.ReplacementCode = "public void Hello() {}";

        Assert.True(vertex.IsLoaded);
        Assert.False(vertex.IsSynthesizing);
        Assert.True(vertex.CanArm);
        Assert.Contains(nameof(MutationVertex.CanArm), notifiedProps);
        Assert.Contains(nameof(MutationVertex.IsLoaded), notifiedProps);
        Assert.Contains(nameof(MutationVertex.DirectApplyButtonText), notifiedProps);
        Assert.Contains(nameof(MutationVertex.DirectApplyToolTip), notifiedProps);
    }

    [Fact]
    public void InspectionFocusViewModel_PropagatesCanArmWhenCodeLoads()
    {
        var vertex = new MutationVertex
        {
            Action = MutationAction.ReplaceBlock,
            FilePath = "src/Test.cs",
            State = MutationState.Pending,
            IsSynthesizing = true,
            ReplacementCode = null
        };

        using var focusVm = new WonderBuild.Presentation.Staging.ViewModels.Components.InspectionFocusViewModel(vertex, "Arch", "Alt");

        Assert.False(focusVm.CanArm);

        var notifiedProps = new System.Collections.Generic.List<string>();
        focusVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != null) notifiedProps.Add(e.PropertyName);
        };

        vertex.ReplacementCode = "public void Hello() {}";

        Assert.True(focusVm.CanArm);
        Assert.Contains(nameof(focusVm.CanArm), notifiedProps);
        Assert.Contains(nameof(focusVm.DirectApplyButtonText), notifiedProps);
        Assert.Contains(nameof(focusVm.DirectApplyToolTip), notifiedProps);
    }

    [Theory]
    [InlineData("trivial", true, false)]
    [InlineData("low", true, false)]
    [InlineData("moderate", true, true)]
    [InlineData("high", true, true)]
    [InlineData("moderate", false, false)] // Limit Direct Apply off: no hold at any level
    [InlineData("high", false, false)]
    [InlineData("complex", false, false)]
    public void RequiresHoldToApply_OnlyAboveLowComplexity_WhileTheLimitIsOn(string challengeLevel, bool limited, bool expected)
    {
        var vertex = new MutationVertex { Id = "m1", ChallengeLevel = challengeLevel, DirectApplyLimited = limited };

        Assert.Equal(expected, vertex.RequiresHoldToApply);
    }

    [Fact]
    public void BeginDirectApply_ExecutesImmediatelyOnAHarderChange_WhenTheLimitIsOff()
    {
        bool executed = false;
        var vertex = new MutationVertex
        {
            Id = "m1",
            ChallengeLevel = "high",
            ReplacementCode = "int x = 1;",
            DirectApplyLimited = false,
            DirectApplyCommand = new WonderBuild.Presentation.Common.RelayCommand(() => executed = true)
        };

        vertex.BeginDirectApply();

        Assert.True(executed);
        Assert.False(vertex.IsHoldingApply);
        Assert.Equal("Apply", vertex.DirectApplyButtonText);
    }

    [Fact]
    public void TurningTheLimitOff_UpdatesTheHoldTextAndTip()
    {
        var vertex = new MutationVertex { Id = "m1", ChallengeLevel = "moderate", ReplacementCode = "int x = 1;" };
        var notified = new List<string?>();
        vertex.PropertyChanged += (_, e) => notified.Add(e.PropertyName);
        Assert.Equal("Apply [Hold]", vertex.DirectApplyButtonText);

        vertex.DirectApplyLimited = false;

        Assert.Equal("Apply", vertex.DirectApplyButtonText);
        Assert.DoesNotContain("Hold button", vertex.DirectApplyToolTip);
        Assert.Contains(nameof(MutationVertex.RequiresHoldToApply), notified);
        Assert.Contains(nameof(MutationVertex.DirectApplyButtonText), notified);
        Assert.Contains(nameof(MutationVertex.DirectApplyToolTip), notified);
    }

    [Fact]
    public void BeginDirectApply_ExecutesImmediatelyWhenLowComplexity()
    {
        bool executed = false;
        var lowVertex = new MutationVertex
        {
            Id = "m1",
            ChallengeLevel = "low",
            ReplacementCode = "int x = 1;",
            DirectApplyCommand = new WonderBuild.Presentation.Common.RelayCommand(() => executed = true)
        };

        lowVertex.BeginDirectApply();

        Assert.True(executed);
        Assert.False(lowVertex.IsHoldingApply);
    }

    [Fact]
    public void BeginAndCancelDirectApply_CancelsHoldBeforeCompletionWhenModerateComplexity()
    {
        bool executed = false;
        var modVertex = new MutationVertex
        {
            Id = "m1",
            ChallengeLevel = "moderate",
            ReplacementCode = "int x = 1;",
            DirectApplyCommand = new WonderBuild.Presentation.Common.RelayCommand(() => executed = true)
        };

        modVertex.BeginDirectApply();
        Assert.True(modVertex.IsHoldingApply);

        modVertex.CancelDirectApply();
        Assert.False(modVertex.IsHoldingApply);
        Assert.Equal(0.0, modVertex.HoldApplyProgress);
        Assert.False(executed);
    }

    [Fact]
    public void AppliedMutation_DisablesPrimaryArmAndApply_WhileEnablingOverflowReArmAndReDirectApply()
    {
        var vertex = new MutationVertex
        {
            Id = "m1",
            Action = MutationAction.ReplaceBlock,
            FilePath = "src/Test.cs",
            ReplacementCode = "int x = 1;",
            State = MutationState.Applied,
            RejectCommand = new WonderBuild.Presentation.Common.RelayCommand(() => { })
        };

        Assert.False(vertex.CanArm);
        Assert.False(vertex.CanDirectApply);
        Assert.False(vertex.CanMarkDone);
        Assert.False(vertex.CanReject);
        Assert.True(vertex.CanReArm);
        Assert.True(vertex.CanReDirectApply);
        Assert.Equal("Apply [Hold]", vertex.DirectApplyButtonText);

        vertex.DirectApplyBlockedReason = "Limit reached";
        Assert.True(vertex.CanReArm);
        Assert.False(vertex.CanReDirectApply);
    }

    [Theory]
    [InlineData(MutationState.Pending)]
    [InlineData(MutationState.Applied)]
    [InlineData(MutationState.Error)]
    public void ReadOnlyMutation_DisablesAllMutatingCapabilities(MutationState state)
    {
        var vertex = new MutationVertex
        {
            Id = "m1",
            Action = MutationAction.ReplaceBlock,
            FilePath = "src/Test.cs",
            ReplacementCode = state == MutationState.Error ? null : "int x = 1;",
            State = state,
            IsReadOnly = true,
            RejectCommand = new WonderBuild.Presentation.Common.RelayCommand(() => { })
        };

        Assert.False(vertex.CanArm);
        Assert.False(vertex.CanDirectApply);
        Assert.False(vertex.CanReArm);
        Assert.False(vertex.CanReDirectApply);
        Assert.False(vertex.CanMarkDone);
        Assert.False(vertex.CanReject);
        Assert.False(vertex.CanRetry);
    }
}
