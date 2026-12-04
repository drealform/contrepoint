namespace WonderBuild.Core.Tests.Schemas;

public sealed class FlexibleMutationActionConverterTests
{
    [Theory]
    [InlineData("New", MutationAction.InsertBefore)]
    [InlineData("insert_before", MutationAction.InsertBefore)]
    [InlineData("delete_file", MutationAction.DeleteFile)]
    [InlineData("Replace", MutationAction.ReplaceBlock)]
    [InlineData("Delete", MutationAction.DeleteBlock)]
    [InlineData("ReplaceSymbol", MutationAction.ReplaceSymbol)]
    [InlineData("delete_symbol", MutationAction.DeleteSymbol)]
    [InlineData("ReplaceBlock", MutationAction.ReplaceBlock)]
    [InlineData("replace_file", MutationAction.ReplaceFile)]
    [InlineData("rewrite-file", MutationAction.ReplaceFile)]
    public void TryParseAction_KnownOrLegacyValue_Maps(string raw, MutationAction expected)
    {
        Assert.True(FlexibleMutationActionConverter.TryParseAction(raw, out var action));
        Assert.Equal(expected, action);
    }

    [Theory]
    [InlineData("")]
    [InlineData("frobnicate")]
    [InlineData("1")]
    public void TryParseAction_UnknownOrNumeric_ReturnsFalse(string raw)
    {
        Assert.False(FlexibleMutationActionConverter.TryParseAction(raw, out _));
    }
}
