using WonderBuild.Hands.Host.Core;
using WonderBuild.Hands.Host.Core.Outline;
using WonderBuild.Hands.Host.Editor;
using static WonderBuild.Hands.Host.Tests.Core.Outline.SymbolOutlineTests;

namespace WonderBuild.Hands.Host.Tests.Core.Outline;

/// <summary>
/// Outline, file-kind and glob entry points the oracle fixtures cannot reach (no locator method took them), written
/// for mutants that survived the Stryker pass. Every expected value is the TypeScript core's answer, obtained by running
/// the compiled core (WonderBuild.Hands/out/core/outline/*.js, before the core was removed) under Node on
/// these inputs; the rest of the survivors' inputs are in the oracle fixture survivors-outline.json.gz.
/// </summary>
public sealed class OutlineSurvivorTests
{
    [Theory]
    // looksBinary(head), isUtf16(head) from fileKinds.ts.
    [InlineData(new byte[] { 0x00, 0x41 }, true, false)]
    [InlineData(new byte[] { 0x41, 0x00 }, true, false)]
    [InlineData(new byte[] { 0x41 }, false, false)]
    [InlineData(new byte[] { }, false, false)]
    [InlineData(new byte[] { 0xFF, 0xFE }, false, true)]
    [InlineData(new byte[] { 0xFE, 0xFF }, false, true)]
    [InlineData(new byte[] { 0xFF, 0x00 }, true, false)]
    [InlineData(new byte[] { 0x00, 0xFE }, true, false)]
    [InlineData(new byte[] { 0xFE, 0x00 }, true, false)]
    [InlineData(new byte[] { 0x41, 0xFF }, false, false)]
    [InlineData(new byte[] { 0xFF, 0xFE, 0x00, 0x00 }, false, true)]
    [InlineData(new byte[] { 0xFE, 0xFF, 0x00, 0x41 }, false, true)]
    [InlineData(new byte[] { 0xFF }, false, false)]
    public void SniffsBinaryAndUtf16HeadsAsTheCoreDid(byte[] head, bool binary, bool utf16)
    {
        Assert.Equal(binary, FileKinds.LooksBinary(head));
        Assert.Equal(utf16, FileKinds.IsUtf16(head));
    }

    [Theory]
    // isInCollapsedFolder(path, new Set(folders)) from fileKinds.ts: a leading '/' is no folder of its own.
    [InlineData("/a/b", new[] { "/a" }, false)]
    [InlineData("a/b/c", new[] { "a/b" }, true)]
    [InlineData("a\\b\\c", new[] { "a" }, true)]
    [InlineData("/a/b", new[] { "" }, true)]
    [InlineData("a/b", new string[0], false)]
    [InlineData("ab/c", new[] { "a" }, false)]
    public void FindsAPathInACollapsedFolderAsTheCoreDid(string path, string[] folders, bool inside)
    {
        Assert.Equal(inside, FileKinds.IsInCollapsedFolder(path, new HashSet<string>(folders, StringComparer.Ordinal)));
    }

    [Fact]
    public void ReadsNoInheritanceFromABaseListOfCommasOnly()
    {
        // extractInheritance({ name: 'A', kind: 4, ... }, ['class A : ,']) is undefined.
        Assert.Null(SymbolOutline.ExtractInheritance(Sym("A", "Class", 0), new[] { "class A : ," }));
    }

    [Fact]
    public void FindsNoPrivateFieldWhereThereIsNone()
    {
        // containsPrivateField: false for a public field, and for a class holding only a method.
        Assert.False(SymbolOutline.ContainsPrivateField(new[] { Sym("Count", "Field", 0) }));
        Assert.False(SymbolOutline.ContainsPrivateField(new[] { Sym("C", "Class", 0, new[] { Sym("M", "Method", 0) }) }));
    }

    [Theory]
    [InlineData("_", "_")]
    [InlineData("__", "__")]
    [InlineData("__x", "X")]
    [InlineData("x", "X")]
    public void NamesTheGeneratedPropertyAsTheCoreDid(string field, string property)
    {
        Assert.Equal(property, SymbolOutline.ToGeneratedPropertyName(field));
    }

    [Fact]
    public void ReadsAMissingTextAndAMissingDetailAsEmpty()
    {
        // outlineFile with no text takes ''; a symbol without a detail has none: buildOutline([M], ['']) gives M with no
        // signature (the empty line has none either).
        var method = new DocumentSymbol("M", null!, 5, new TextRange(new TextPosition(0, 0), new TextPosition(0, 0)),
            new TextRange(new TextPosition(0, 0), new TextPosition(0, 0)), Array.Empty<DocumentSymbol>());
        var result = SymbolOutline.OutlineFile("M.cs", null, new[] { method });
        var symbol = Assert.Single(result.Symbols);
        Assert.Equal(("M", "method", 1, 1), (symbol.Name, symbol.Kind, symbol.StartLine, symbol.EndLine));
        Assert.Null(symbol.Signature);
        Assert.Null(symbol.Children);
        Assert.Null(result.Markup);

        // With a text, the missing detail still leaves the signature to the line: buildOutline([M], ['void M() {}']).
        Assert.Equal("void M()", Assert.Single(SymbolOutline.OutlineFile("M.cs", "void M() {}", new[] { method }).Symbols).Signature);
    }

    [Fact]
    public void IgnoresCaseByDefaultOnlyOnWindowsAndMacOS()
    {
        // compileGlob's default: process.platform === 'win32' || process.platform === 'darwin'.
        bool ignoresCase = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();
        Assert.Equal(ignoresCase, Glob.CompileGlob("Src/*.CS").Matches("src/a.cs"));
        Assert.True(Glob.CompileGlob("src/*.cs").Matches("src/a.cs"));
    }
}
