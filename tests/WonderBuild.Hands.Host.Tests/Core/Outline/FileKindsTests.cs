using System.Text;
using WonderBuild.Hands.Host.Core.Outline;

namespace WonderBuild.Hands.Host.Tests.Core.Outline;

/// <summary>The outline's one file-kind table (fileKinds.test.ts in WonderBuild.Hands).</summary>
public sealed class FileKindsTests
{
    private static IReadOnlyList<string> Repeat(int count, Func<int, string> path) => Enumerable.Range(0, count).Select(path).ToList();

    [Fact]
    public void NamesCodeMarkupAndListedFilesByExtensionWhateverTheCase()
    {
        foreach (string file in new[] { "A.cs", "b.TSX", "c.kt", "d.swift", "e.gd", "f.razor", "g.vue", "h.hpp", "i.lua", "j.dart", "k.mm" })
        {
            Assert.Equal(FileKind.Code, FileKinds.KindByExtension($"src/{file}"));
        }
        foreach (string file in new[] { "Main.axaml", "Main.xaml", "View.xib", "Main.storyboard", "Login.fxml", "Dialog.ui", "Level.tscn" })
        {
            Assert.Equal(FileKind.Markup, FileKinds.KindByExtension(file));
        }
        foreach (string file in new[] { "appsettings.json", "README.md", "App.csproj", ".gitignore", "Makefile", "notes.txt" })
        {
            Assert.Equal(FileKind.Listed, FileKinds.KindByExtension(file));
        }
    }

    [Fact]
    public void ReadsTheExtensionOfTheFileNameNeverOfAFolder()
    {
        Assert.Equal("", FileKinds.ExtensionOf("C:\\repo\\my.folder\\Makefile"));
        Assert.Equal("", FileKinds.ExtensionOf("src/.editorconfig"));
        Assert.Equal(".axaml", FileKinds.ExtensionOf("src/App.AXAML"));
    }

    [Fact]
    public void OutlinesAnAxamlFileWithTheXamlSkeleton()
    {
        Assert.Equal(MarkupFormat.Xaml, FileKinds.MarkupFormatOf("Views/MainWindow.axaml"));
        Assert.Equal(MarkupFormat.Tscn, FileKinds.MarkupFormatOf("Scenes/Level.tscn"));
        Assert.Null(FileKinds.MarkupFormatOf("src/App.cs", "<Window x:Class=\"A\"/>")); // code is never sniffed
    }

    [Fact]
    public void TakesXmlWhoseRootElementIsUiMarkupAsMarkupWhateverItsExtension()
    {
        const string wpf = "\uFEFF<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<!-- a view -->\n<UserControl xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">\n</UserControl>";
        const string avalonia = "<Window xmlns=\"https://github.com/avaloniaui\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">";
        const string maui = "<ContentPage xmlns=\"http://schemas.microsoft.com/dotnet/2021/maui\">";
        const string codeBehind = "<Page\n    x:Class=\"App.MainPage\"\n    xmlns:x=\"http://example.org/x\">";
        const string javafx = "<?xml version=\"1.0\"?>\n<?import javafx.scene.layout.*?>\n<VBox xmlns=\"http://javafx.com/javafx/21\" xmlns:fx=\"http://javafx.com/fxml/1\">";
        const string qt = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<ui version=\"4.0\">\n <class>Dialog</class>";
        foreach (string text in new[] { wpf, avalonia, maui, codeBehind, javafx, qt })
        {
            Assert.True(FileKinds.IsUiMarkup(text), text);
            Assert.Equal(MarkupFormat.Xaml, FileKinds.MarkupFormatOf("Views/Page.xml", text));
        }
    }

    [Fact]
    public void LeavesPlainXmlDataListed()
    {
        const string project = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup/>\n</Project>";
        const string svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"16\"></svg>";
        const string resx = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<root>\n  <data name=\"Title\"><value>Hi</value></data>\n</root>";
        const string config = "<configuration><appSettings/></configuration>";
        const string mention = "<root><!-- xmlns=\"https://github.com/avaloniaui\" --></root>";
        foreach (string text in new[] { project, svg, resx, config, mention, "{ \"a\": 1 }", "" })
        {
            Assert.False(FileKinds.IsUiMarkup(text), text);
            Assert.Null(FileKinds.MarkupFormatOf("data/file.xml", text));
        }
    }

    [Fact]
    public void CollapsesAFolderWithMoreListedFilesThanTheLimitAndCountsThemPerExtension()
    {
        var files = Repeat(6, i => $"Resources/Images/img{i}.png").Concat(new[] { "Resources/Images/logo.svg", "Resources/Strings.resx", "README.md" }).ToList();

        var folders = FileKinds.CollapseLargeFolders(files, 5);

        var folder = Assert.Single(folders);
        Assert.Equal("Resources/Images", folder.Folder);
        Assert.Equal(7, folder.FileCount);
        Assert.Equal(new[] { new ExtensionCount(".png", 6), new ExtensionCount(".svg", 1) }, folder.Extensions);
        Assert.True(FileKinds.IsInCollapsedFolder("Resources/Images/img1.png", new HashSet<string> { "Resources/Images" }));
        Assert.False(FileKinds.IsInCollapsedFolder("Resources/Strings.resx", new HashSet<string> { "Resources/Images" }));
        Assert.False(FileKinds.IsInCollapsedFolder("Resources/ImagesOld/a.png", new HashSet<string> { "Resources/Images" }));
    }

    [Fact]
    public void CollapsesTheLargestSubfoldersFirstSoTheFilesNextToThemStayListed()
    {
        var files = Repeat(3, i => $"data/a/{i}.json").Concat(Repeat(2, i => $"data/b/{i}.json")).Concat(new[] { "data/index.json", "data/c/0.json" }).ToList();

        // data holds 7 > 4: its largest subfolder (a, 3 files) goes first, which leaves 4.
        Assert.Equal(new[] { "data/a" }, FileKinds.CollapseLargeFolders(files, 4).Select(f => f.Folder));
    }

    [Fact]
    public void CollapsesAFolderWhoseOwnFilesAreOverTheLimitItsCollapsedSubfoldersIncludedInItsOneLine()
    {
        var files = Repeat(4, i => $"assets/{i}.png").Concat(Repeat(4, i => $"assets/icons/{i}.png")).Append("notes.txt").ToList();

        var folders = FileKinds.CollapseLargeFolders(files, 3);

        Assert.Equal(new[] { ("assets", 8) }, folders.Select(f => (f.Folder, f.FileCount)));
    }

    [Fact]
    public void CollapsesTheWorkspaceFolderItselfWhenItsOwnFilesAreOverTheLimit()
    {
        var folders = FileKinds.CollapseLargeFolders(new[] { "a.md", "b.md", "c.txt", "LICENSE" }, 3);

        var folder = Assert.Single(folders);
        Assert.Equal("", folder.Folder);
        Assert.Equal(4, folder.FileCount);
        Assert.Equal(new[] { new ExtensionCount(".md", 2), new ExtensionCount("", 1), new ExtensionCount(".txt", 1) }, folder.Extensions);
        Assert.True(FileKinds.IsInCollapsedFolder("a.md", new HashSet<string> { "" }));
    }

    [Fact]
    public void CountsBinaryFilesInACollapsedLineButNeverTowardTheLimit()
    {
        var docs = Repeat(3, i => $"docs/{i}.md");
        var images = Repeat(3, i => $"img/{i}.png");

        // 3 listed + 3 binary under a limit of 4: nothing to collapse (the images are never listed anyway).
        Assert.Empty(FileKinds.CollapseLargeFolders(docs, 4, images));

        // A folder over the limit counts its binary files in its line.
        var folders = FileKinds.CollapseLargeFolders(docs.Concat(new[] { "docs/sub/a.md", "docs/sub/b.md" }).ToList(), 2, new[] { "docs/logo.png" });
        var folder = Assert.Single(folders);
        Assert.Equal("docs", folder.Folder);
        Assert.Equal(6, folder.FileCount);
        Assert.Equal(new[] { new ExtensionCount(".md", 5), new ExtensionCount(".png", 1) }, folder.Extensions);
    }

    [Fact]
    public void CollapsesFilesCountedPerFolderAsItCollapsesTheirPaths()
    {
        var listed = new[] { "a/1.json", "a/2.json", "a/b/3.json", "c.md" };
        var binary = new[] { "a/b/x.png" };

        var counts = FileKinds.CountFilesByFolder(listed, binary);

        Assert.Equal(Show(FileKinds.CollapseLargeFolders(listed, 2, binary)), Show(FileKinds.CollapseFolderCounts(counts, 2)));
        var ab = counts.Single(c => c.Folder == "a/b");
        Assert.Equal(KeyValuePair.Create(".json", 1), Assert.Single(ab.Listed!));
        Assert.Equal(KeyValuePair.Create(".png", 1), Assert.Single(ab.Binary!));
    }

    [Fact]
    public void LooksAPathUpByItsFoldersNeverInsideAFolderName()
    {
        var folders = new HashSet<string> { "Assets/Images", "data" };
        Assert.True(FileKinds.IsInCollapsedFolder("Assets/Images/a/b.png", folders));
        Assert.True(FileKinds.IsInCollapsedFolder("data/x.json", folders));
        Assert.False(FileKinds.IsInCollapsedFolder("database/x.json", folders));
        Assert.False(FileKinds.IsInCollapsedFolder("Assets/x.json", folders));
        Assert.False(FileKinds.IsInCollapsedFolder("anything", new HashSet<string>()));
    }

    [Fact]
    public void NamesBinaryFilesByExtensionAndReadsUtf16TextAsText()
    {
        Assert.Equal(FileKind.Binary, FileKinds.KindByExtension("img/logo.PNG"));
        Assert.Equal(FileKind.Binary, FileKinds.KindByExtension("lib/native.dll"));
        Assert.Null(FileKinds.MarkupFormatOf("img/logo.png", "<Window x:Class=\"A\"/>")); // a binary file is never sniffed

        byte[] utf16 = { 0xFF, 0xFE, 0x3C, 0x00, 0x61, 0x00 };
        Assert.True(FileKinds.IsUtf16(utf16));
        Assert.False(FileKinds.LooksBinary(utf16));
        Assert.True(FileKinds.LooksBinary(new byte[] { 0x89, 0x50, 0x00, 0x47 }));
        Assert.False(FileKinds.LooksBinary(Encoding.UTF8.GetBytes("plain text")));
    }

    [Fact]
    public void CollapsesNothingUnderTheLimit()
    {
        Assert.Empty(FileKinds.CollapseLargeFolders(new[] { "a/b.json", "a/c.json", "d.md" }));
    }

    [Fact]
    public void ReadsTheTableFromTheEmbeddedJson()
    {
        var table = FileKinds.Table;
        Assert.Contains(".cs", table.Code);
        Assert.Equal(MarkupFormat.Tscn, table.Markup[".tscn"]);
        Assert.Contains(".png", table.Binary);
        Assert.Equal(204800, table.MaxFileBytes);
        Assert.Equal(8192, table.SniffBytes);
        Assert.Equal(500, table.MaxListedFilesPerFolder);
    }

    private static string Show(IReadOnlyList<CollapsedFolder> folders) =>
        string.Join("; ", folders.Select(f => $"{f.Folder}={f.FileCount}[{string.Join(",", f.Extensions.Select(e => $"{e.Extension}:{e.Count}"))}]"));
}
