using WonderBuild.Core.Models;
using WonderBuild.Presentation.Common.Interop;
using WonderBuild.Presentation.Staging.Coordination;

namespace WonderBuild.Presentation.Tests;

/// <summary>The status hint after Arm &amp; Locate: the action in words, the editor's keys in brackets.</summary>
public class StagingActionsHintTests
{
    private static readonly EditorKeyHints Neovim = new("p", ":w", "d");

    [Fact]
    public void A_change_names_the_editors_paste_key()
    {
        Assert.Equal("Anchor focused & armed. Paste to apply (p).", StagingActions.WhatToDoNext(MutationAction.ReplaceBlock, "x", Neovim));
        Assert.Equal("Anchor focused & armed. Paste to apply (Ctrl+V).", StagingActions.WhatToDoNext(MutationAction.ReplaceBlock, "x", EditorKeyHints.WindowsAndLinux));
    }

    [Fact]
    public void A_new_file_and_a_deletion_name_the_save_key_too()
    {
        Assert.Equal("New file initialized. Paste, then save (p, then :w).", StagingActions.WhatToDoNext(MutationAction.CreateFile, "x", Neovim));
        Assert.Equal("DELETE: delete the highlighted code, then save (Delete, then Cmd+S). Do not paste (clipboard unchanged).",
            StagingActions.WhatToDoNext(MutationAction.DeleteBlock, null, EditorKeyHints.MacOS));
    }

    [Fact]
    public void Hints_without_a_key_stay_as_they_were()
    {
        Assert.Equal("DELETE FILE: confirm 'Move to Trash' in the prompt.", StagingActions.WhatToDoNext(MutationAction.DeleteFile, null, Neovim));
        Assert.Equal("Empty file created; nothing to paste (clipboard unchanged).", StagingActions.WhatToDoNext(MutationAction.CreateFile, " ", Neovim));
    }
}
