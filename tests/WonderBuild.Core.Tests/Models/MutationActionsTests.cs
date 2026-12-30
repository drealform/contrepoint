namespace WonderBuild.Core.Tests.Models;

public sealed class MutationActionsTests
{
    [Theory]
    [InlineData("Replace", false, MutationAction.ReplaceBlock)]
    [InlineData("Replace", true, MutationAction.ReplaceSymbol)]
    [InlineData("Delete", false, MutationAction.DeleteBlock)]
    [InlineData("delete", true, MutationAction.DeleteSymbol)]
    [InlineData("remove", true, MutationAction.DeleteSymbol)]
    [InlineData("add", false, MutationAction.InsertBefore)]
    [InlineData("ReplaceBlock", true, MutationAction.ReplaceBlock)]
    [InlineData("replace-symbol", false, MutationAction.ReplaceSymbol)]
    [InlineData("Create File", false, MutationAction.CreateFile)]
    [InlineData("ReplaceFile", true, MutationAction.ReplaceFile)]
    [InlineData("delete_file", true, MutationAction.DeleteFile)]
    [InlineData("manual", false, MutationAction.Manual)]
    public void TryParse_CurrentAndLegacyNames_Map(string raw, bool legacyWholeSymbol, MutationAction expected)
    {
        Assert.True(MutationActions.TryParse(raw, legacyWholeSymbol, out var action));
        Assert.Equal(expected, action);
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("frobnicate")]
    public void TryParse_UnknownOrEmpty_ReturnsFalse(string? raw)
    {
        Assert.False(MutationActions.TryParse(raw, legacyWholeSymbol: false, out _));
    }

    [Theory]
    [InlineData(MutationAction.ReplaceBlock, "x = 1;")]
    [InlineData(MutationAction.DeleteSymbol, null)]
    [InlineData(MutationAction.CreateFile, "")]
    public void EnsureDispatchable_KeepsTheAction(MutationAction action, string? code)
    {
        Assert.Equal(action, action.EnsureDispatchable(code));
    }

    [Theory]
    [InlineData(MutationAction.ReplaceBlock, "")]
    [InlineData(MutationAction.ReplaceSymbol, "  \n")]
    [InlineData(MutationAction.InsertBefore, "")]
    [InlineData(MutationAction.ReplaceFile, "")]
    public void EnsureDispatchable_NeverTurnsMissingCodeIntoADeletion(MutationAction action, string? code)
    {
        Assert.Throws<InvalidOperationException>(() => action.EnsureDispatchable(code));
    }

    [Fact]
    public void EnsureDispatchable_NeverSendsAManualChangeToTheEditor()
    {
        Assert.Throws<InvalidOperationException>(() => MutationAction.Manual.EnsureDispatchable("1. Open combat.tscn."));
    }

    [Fact]
    public void AManualChange_IsWrittenByTheModelLikeCode_AndEditsNothing()
    {
        var manual = MutationAction.Manual;

        Assert.True(manual.IsManual());
        Assert.False(manual.NeedsNoCode());
        Assert.False(manual.IsDeletion());
        Assert.False(manual.IsFileOperation());
        Assert.False(manual.IsWholeSymbol());
        Assert.Equal(manual, Assert.Single(Enum.GetValues<MutationAction>(), a => a.IsManual()));
    }

    [Theory]
    [InlineData("App.cs", "src/App.cs", true)]
    [InlineData("app.CS", "src/App.cs", true)]
    [InlineData(" App.cs ", "src/App.cs", true)]
    [InlineData("App", "src/App.cs", false)]
    [InlineData("", "src/App.cs", false)]
    [InlineData("App.cs", null, false)]
    public void IsFileScope_MatchesFileNameWithExtension(string? symbol, string? filePath, bool expected)
    {
        Assert.Equal(expected, MutationActions.IsFileScope(symbol, filePath));
    }
}
