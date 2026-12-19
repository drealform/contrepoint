using WonderBuild.Core.Ipc;

namespace WonderBuild.Core.Tests.PromptCache;

public sealed class WorkspaceSymbolFormatterTests
{
    private const string Header = "=== OUTLINE ===";

    [Fact]
    public void FormatOutlines_OmitsLineNumbersAndVerboseKeywords()
    {
        var outlines = new List<FileSymbolOutline>
        {
            new("C:/Ws/A.cs", new List<OutlineSymbol>
            {
                new("Foo", "class", 10, 90, new List<OutlineSymbol>
                {
                    new("Bar(string, int) : void", "method", 20, 30),
                    new("Count", "property", 31, 35)
                })
            })
        };

        string textLean = WorkspaceSymbolFormatter.FormatOutlines(outlines, Header, level: AstDetailLevel.LeanPlus);
        Assert.DoesNotContain("(L", textLean);
        Assert.DoesNotContain("method", textLean);
        Assert.DoesNotContain("property", textLean);
        Assert.Contains("  class Foo", textLean);
        Assert.Contains("    Bar()", textLean);
        Assert.Contains("    Count", textLean);

        string textExtended = WorkspaceSymbolFormatter.FormatOutlines(outlines, Header, level: AstDetailLevel.Extended);
        Assert.Contains("    Bar(string, int) : void", textExtended);
        Assert.DoesNotContain("method Bar", textExtended);
    }

    [Fact]
    public void FormatOutlines_WithAnEmptyHeader_RendersOnlyTheFileEntries()
    {
        var outlines = new List<FileSymbolOutline> { new("C:/Ws/A.cs", new List<OutlineSymbol> { new("Foo", "class", 1, 9) }) };

        string framed = WorkspaceSymbolFormatter.FormatOutlines(outlines, Header, "C:/Ws");
        string entries = WorkspaceSymbolFormatter.FormatOutlines(outlines, string.Empty, "C:/Ws");

        Assert.StartsWith("[A.cs]", entries);
        Assert.DoesNotContain("=", entries);
        Assert.Contains(entries.TrimEnd(), framed);
        Assert.True(framed.Length > entries.Length);
    }

    [Theory]
    [InlineData(@"c:\Dev\WonderBuild\src\Core\A.cs", "[src/Core/A.cs]")]  // under the root: relative POSIX path
    [InlineData(@"d:\Other\B.cs", "[d:/Other/B.cs]")]             // outside the root: full path kept
    public void FormatOutlines_WithWorkspaceRoot_EmitsExpectedPath(string filePath, string expectedTag)
    {
        var outlines = new List<FileSymbolOutline>
        {
            new(filePath, new List<OutlineSymbol> { new("Foo", "class", 1, 2) })
        };

        string text = WorkspaceSymbolFormatter.FormatOutlines(outlines, Header, @"c:\Dev\WonderBuild");

        Assert.Contains(expectedTag, text);
        Assert.DoesNotContain("Dev", text);
    }

    [Fact]
    public void FormatOutlines_EnumWithOnlyMembers_IsInlined()
    {
        var outlines = new List<FileSymbolOutline>
        {
            new("C:/Ws/E.cs", new List<OutlineSymbol>
            {
                new("State", "enum", 1, 6, new List<OutlineSymbol>
                {
                    new("Pending", "enummember", 2, 2),
                    new("Running", "enummember", 3, 3),
                    new("Failed", "enummember", 4, 4)
                })
            })
        };

        string text = WorkspaceSymbolFormatter.FormatOutlines(outlines, Header);

        Assert.Contains("  enum State: Pending, Running, Failed", text);
        Assert.DoesNotContain("enummember", text);
    }

    [Fact]
    public void FormatOutlines_ListsPathOnlyFilesByFolderAndCollapsedFoldersOnOneLine()
    {
        var outlines = new List<FileSymbolOutline>
        {
            new(@"C:\Ws\src\App.cs", new List<OutlineSymbol> { new("App", "class", 1, 5) })
        };
        string[] listed = { @"C:\Ws\src\appsettings.json", @"C:\Ws\README.md", @"C:\Ws\src\App.csproj" };
        var collapsed = new List<CollapsedFolderSummary>
        {
            new(@"C:\Ws\Assets\Images", 1240, new List<FileExtensionCount>
            {
                new(".png", 1180), new(".svg", 50), new(".jpg", 5), new(".gif", 3), new("", 1), new(".txt", 1)
            })
        };

        string text = WorkspaceSymbolFormatter.FormatOutlines(outlines, Header, "C:/Ws", null, AstDetailLevel.Discovery, listed, collapsed);

        Assert.Equal(string.Join(Environment.NewLine,
            Header,
            WorkspaceSymbolFormatter.OutlineLegend,
            "[src/App.cs]",
            "  class App",
            WorkspaceSymbolFormatter.ListedFilesHeading,
            ".: README.md",
            "Assets/Images/ · 1,240 files (.png 1,180, .svg 50, .jpg 5, .gif 3, other 2), not listed",
            "src: App.csproj, appsettings.json",
            new string('=', Header.Length)), text);
    }

    [Fact]
    public void FormatOutlines_WithOnlyListedFiles_RendersThemAndACollapsedWorkspaceFolderAsDot()
    {
        var collapsed = new[] { new CollapsedFolderSummary("C:/Ws", 612, new[] { new FileExtensionCount(".md", 612) }) };

        string text = WorkspaceSymbolFormatter.FormatOutlines(new List<FileSymbolOutline>(), string.Empty, "C:/Ws", null, AstDetailLevel.Discovery, null, collapsed);

        Assert.Equal(WorkspaceSymbolFormatter.ListedFilesHeading + Environment.NewLine + "./ · 612 files (.md 612), not listed" + Environment.NewLine, text);
    }

    [Fact]
    public void FormatOutlines_InTwoWorkspaceFolders_AddsTheCountsOfSameNamedCollapsedFolders()
    {
        var collapsed = new[]
        {
            new CollapsedFolderSummary("C:/A/Assets", 600, new[] { new FileExtensionCount(".png", 550), new FileExtensionCount(".svg", 50) }),
            new CollapsedFolderSummary("C:/B/Assets", 700, new[] { new FileExtensionCount(".svg", 600), new FileExtensionCount(".png", 100) }),
        };

        string text = WorkspaceSymbolFormatter.FormatOutlines(
            new List<FileSymbolOutline>(), string.Empty, null, new[] { "C:/A", "C:/B" }, AstDetailLevel.Discovery, null, collapsed);

        Assert.Equal(WorkspaceSymbolFormatter.ListedFilesHeading + Environment.NewLine
            + "Assets/ · 1,300 files (.png 650, .svg 650), not listed" + Environment.NewLine, text);
    }

    [Fact]
    public void FormatOutlines_EmptyInput_ReturnsEmptyString()
    {
        Assert.Equal(string.Empty, WorkspaceSymbolFormatter.FormatOutlines(new List<FileSymbolOutline>(), Header));
    }

    [Theory]
    [InlineData("Foo(IClipboardService clipboard, IPrefixHashTracker? hashTracker = null)", "ctor(IClipboardService, IPrefixHashTracker?)")]
    [InlineData("Foo(Expression<Func<int, string>> selector, CancellationToken ct)", "ctor(Expression<Func<int, string>>, CancellationToken)")]
    [InlineData("Foo(out int value)", "ctor(out int)")]
    [InlineData("Foo()", "ctor()")]
    [InlineData("Foo(IServiceA, IServiceB)", "ctor(IServiceA, IServiceB)")]
    public void FormatConstructor_StripsParameterNamesAndDefaults_KeepsTypes(string signature, string expected)
    {
        Assert.Equal(expected, WorkspaceSymbolFormatter.FormatConstructor(signature));
    }

    [Fact]
    public void FormatOutlines_DiscoveryLevel_PacksMembersWithoutKindPrefixes()
    {
        var outlines = new List<FileSymbolOutline>
        {
            new("C:/Ws/A.cs", new List<OutlineSymbol>
            {
                new("Foo : ViewModelBase", "class", 1, 100, new List<OutlineSymbol>
                {
                    new("Foo(IClipboardService clipboard, IPrefixHashTracker? tracker = null)", "constructor", 2, 4),
                    new("SelectedSegment", "property", 5, 5),
                    new("VialSegments", "property", 6, 6),
                    new("UpdateComposition(PromptCompositionRecord record)", "method", 10, 30),
                    new("ResetForNewRun()", "method", 31, 35),
                    new("Nested : Base", "class", 40, 90, new List<OutlineSymbol>
                    {
                        new("InnerMethod()", "method", 45, 50)
                    })
                })
            })
        };

        string text = WorkspaceSymbolFormatter.FormatOutlines(outlines, Header, level: AstDetailLevel.Discovery);

        Assert.Contains("  class Foo : ViewModelBase", text);
        // Members packed on wrapped lines, no kind prefixes, ctor types only
        Assert.Contains("ctor(IClipboardService, IPrefixHashTracker?), SelectedSegment, VialSegments, UpdateComposition(),", text);
        Assert.Contains("ResetForNewRun()", text);
        // Nested types still render individually with their own packed members
        Assert.Contains("    class Nested : Base", text);
        Assert.Contains("InnerMethod()", text);
        Assert.DoesNotContain("property", text);
        Assert.DoesNotContain("constructor", text);
        Assert.DoesNotContain("clipboard", text);
    }

    [Fact]
    public void FormatOutlines_DiscoveryLevel_PacksTopLevelLooseMembers()
    {
        var outlines = new List<FileSymbolOutline>
        {
            new("C:/Ws/util.ts", new List<OutlineSymbol>
            {
                new("exportA(x: number)", "function", 1, 5),
                new("exportB()", "function", 6, 9),
                new("export const MAX", "variable", 10, 10),
                new("Helper : Base", "class", 11, 20)
            })
        };

        string text = WorkspaceSymbolFormatter.FormatOutlines(outlines, Header, level: AstDetailLevel.Discovery);

        Assert.Contains("  exportA(), exportB(), export const MAX", text);
        Assert.Contains("  class Helper : Base", text);
    }

    [Fact]
    public void FormatOutlines_DiscoveryLevel_XamlViewAndStyles()
    {
        var outlines = new List<FileSymbolOutline>
        {
            new("C:/Ws/V.xaml", new List<OutlineSymbol>
            {
                new("UserControl : Wb.Views.V", "view", 1, 50, new List<OutlineSymbol>
                {
                    new("RootGrid : Grid", "control", 2, 2),
                    new("OkButton : Button", "control", 3, 3),
                    new("VItemStyle : ListBoxItem", "style", 10, 20),
                    new("ListBoxItem", "control-template", 21, 30)
                })
            })
        };

        string text = WorkspaceSymbolFormatter.FormatOutlines(outlines, Header, level: AstDetailLevel.Discovery);

        // The formatter packs all children; control pruning is Phase 0 policy in WorkspaceSymbolContextSource
        Assert.Contains("  view UserControl : Wb.Views.V", text);
        Assert.Contains("RootGrid : Grid, OkButton : Button, VItemStyle : ListBoxItem, ListBoxItem", text);
    }

    [Fact]
    public void FormatOutlines_IsStableWhenOnlyLineNumbersShift()
    {
        FileSymbolOutline Make(int shift) => new("C:/Ws/A.cs", new List<OutlineSymbol>
        {
            new("Foo", "class", 1 + shift, 50 + shift, new List<OutlineSymbol> { new("Bar(int)", "method", 5 + shift, 9 + shift) })
        });

        string before = WorkspaceSymbolFormatter.FormatOutlines(new[] { Make(0) }, Header);
        string after = WorkspaceSymbolFormatter.FormatOutlines(new[] { Make(7) }, Header);

        Assert.Equal(before, after);
    }

    [Fact]
    public void FormatOutlines_TagsGeneratedFiles()
    {
        var outlines = new List<FileSymbolOutline>
        {
            new("C:/Ws/types.generated.ts", new List<OutlineSymbol>
            {
                new("WorkspaceInfoPayload", "interface", 1, 5, new List<OutlineSymbol> { new("folderCount", "property", 2, 2) }),
                new("Contracts", "namespace", 6, 20, new List<OutlineSymbol> { new("MutationAction", "enum", 7, 9) })
            }, IsGenerated: true),
            new("C:/Ws/types.ts", new List<OutlineSymbol> { new("JsonRpcRequest", "interface", 1, 5) })
        };

        string text = WorkspaceSymbolFormatter.FormatOutlines(outlines, Header, "C:/Ws");

        Assert.Contains("[types.generated.ts]" + WorkspaceSymbolFormatter.GeneratedFileTag + ": WorkspaceInfoPayload, MutationAction" + System.Environment.NewLine, text);
        Assert.DoesNotContain("folderCount", text);
        Assert.Contains("JsonRpcRequest", text);
        Assert.DoesNotContain("[types.ts]" + WorkspaceSymbolFormatter.GeneratedFileTag, text);
    }
}
