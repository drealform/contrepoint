using System;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Common.Interop;
using Xunit;

namespace WonderBuild.Presentation.Tests;

/// <summary>The keys the paste and save hints name: the editor's own, each missing one from the OS.</summary>
public class EditorKeyHintsTests
{
    [Fact]
    public void An_editor_that_names_no_keys_gets_the_OS_keys()
    {
        Assert.Equal(EditorKeyHints.WindowsAndLinux, EditorKeyHints.For(null, EditorKeyHints.WindowsAndLinux));
        Assert.Equal(EditorKeyHints.MacOS, EditorKeyHints.For(null, EditorKeyHints.MacOS));
    }

    [Fact]
    public void Each_key_the_editor_leaves_out_or_sends_blank_falls_back_on_its_own()
    {
        var hints = EditorKeyHints.For(new EditorKeys("p", "  ", null), EditorKeyHints.MacOS);

        Assert.Equal(new EditorKeyHints("p", "Cmd+S", "Delete"), hints);
    }

    [Fact]
    public void Keys_built_in_code_are_cleaned_as_the_JSON_reader_cleans_them()
    {
        var hints = EditorKeyHints.For(new EditorKeys(" p ", new string('w', EditorKeys.MaxLength + 1), "d\tx"), EditorKeyHints.WindowsAndLinux);

        Assert.Equal(new EditorKeyHints("p", "Ctrl+S", "Delete"), hints);
    }

    [Fact]
    public void A_failing_lookup_gives_the_OS_keys_instead_of_throwing()
    {
        var hints = EditorKeyHints.For(() => throw new ObjectDisposedException("bridge"));

        Assert.Equal(EditorKeyHints.OsDefaults, hints);
    }
}
