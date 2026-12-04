using System.Text;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Services;

namespace WonderBuild.Presentation.Tests.Services;

/// <summary>The prompt bar's open-file chip: what attaching the editor's open file gives the run.</summary>
public sealed class EditorFileAttachmentTests
{
    private static ActiveFileData Editor(string path, string content, string selection = "") =>
        new(path, Version: 1, CursorLine: 1, CursorCharacter: 0, SelectedText: selection, TotalLines: 3, Content: content);

    [Fact]
    public void Without_a_selection_the_whole_buffer_is_attached_under_its_workspace_relative_path()
    {
        var att = EditorFileAttachment.Create(Editor(@"C:\Repo\src\Ui\Open.tsx", "export const A = 1;"), @"C:\Repo")!;

        Assert.Equal("src/Ui/Open.tsx", att.FileName);
        Assert.Equal(AttachmentKind.TextFile, att.Kind); // any language, even one the extension map does not know
        Assert.Equal("export const A = 1;", Encoding.UTF8.GetString(att.Data.Span));
    }

    [Fact]
    public void With_a_selection_only_the_selection_is_attached()
    {
        var att = EditorFileAttachment.Create(Editor("C:/Repo/src/A.cs", "class A { int X; }", selection: "int X;"), "C:/Repo")!;

        Assert.Equal("src/A.cs" + EditorFileAttachment.SelectionSuffix, att.FileName);
        Assert.Equal("int X;", Encoding.UTF8.GetString(att.Data.Span));
    }

    [Fact]
    public void No_file_or_no_text_gives_nothing()
    {
        Assert.Null(EditorFileAttachment.Create(null, "C:/Repo"));
        Assert.Null(EditorFileAttachment.Create(Editor("", "text"), "C:/Repo"));
        Assert.Null(EditorFileAttachment.Create(Editor("C:/Repo/Empty.cs", "  "), "C:/Repo"));
    }
}
