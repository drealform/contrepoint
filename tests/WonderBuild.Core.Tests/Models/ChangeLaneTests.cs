namespace WonderBuild.Core.Tests.Models;

public sealed class ChangeLaneTests
{
    [Fact]
    public void ManualChanges_ShareOneLane_WhateverFileTheyConcern()
    {
        var scene = ChangeLane.Of(MutationAction.Manual, "scenes/combat.tscn");
        var tool = ChangeLane.Of(MutationAction.Manual, string.Empty);

        Assert.Equal(ChangeLane.Manual, scene);
        Assert.Equal(scene, tool);
        Assert.Equal(scene.GetHashCode(), tool.GetHashCode());
        Assert.Empty(scene.FilePath);
    }

    [Fact]
    public void EditsOfOneFile_ShareItsLane_IgnoringCase()
    {
        var upper = ChangeLane.Of(MutationAction.ReplaceBlock, "src/App.cs");
        var lower = ChangeLane.Of(MutationAction.InsertBefore, "SRC/app.cs");

        Assert.Equal(upper, lower);
        Assert.Equal(upper.GetHashCode(), lower.GetHashCode());
        Assert.False(upper.IsManual);
        Assert.Equal("src/App.cs", upper.FilePath);
    }

    [Theory]
    [InlineData("Manual")]
    [InlineData("")]
    [InlineData(null)]
    public void AFileLane_IsNeverTheManualLane(string? filePath)
    {
        Assert.NotEqual(ChangeLane.Manual, ChangeLane.Of(MutationAction.CreateFile, filePath));
    }

    [Fact]
    public void TheDefaultValue_IsAFileLaneWithoutAPath()
    {
        Assert.Equal(ChangeLane.Of(MutationAction.ReplaceBlock, string.Empty), default);
        Assert.Empty(default(ChangeLane).FilePath);
    }
}
