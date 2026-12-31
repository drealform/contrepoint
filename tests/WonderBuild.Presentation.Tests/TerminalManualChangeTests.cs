using System.Text.RegularExpressions;
using WonderBuild.Brain.Terminal;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Tests;

/// <summary>A Manual change in the terminal: its steps where a change's code goes, and its row in the list.</summary>
public sealed class TerminalManualChangeTests
{
    private static string Plain(IEnumerable<string> rows) =>
        Regex.Replace(string.Join("\n", rows), "\x1b\\[[0-9;]*m", string.Empty);

    [Fact]
    public void The_steps_wrap_under_their_text_and_the_marked_one_has_a_pointer()
    {
        var change = new MutationVertex
        {
            Action = MutationAction.Manual,
            ReplacementCode = "1. Open `combat.tscn` and select the HUD node.\n2. Add a Panel.\n3. Check: it shows."
        };
        Assert.True(change.ToggleResumeStep(2));
        var body = new List<string>();

        ChangeView.AddSteps(body, change.Steps!, 30);

        Assert.Equal(
            "✓  1. Open combat.tscn and\n" +
            "      select the HUD node.\n" +
            "▶  2. Add a Panel.\n" +
            "   3. Check: it shows.",
            Plain(body));
        Assert.Contains(Term.Dim, body[1]); // passed
        Assert.Contains(Term.Accent, body[0]); // a name
        Assert.Contains(Term.Bold, body[2]); // continue from here
    }

    [Fact]
    public void A_task_with_only_manual_changes_counts_no_files()
    {
        var manual = new MutationVertex { Action = MutationAction.Manual, FilePath = string.Empty };
        var code = new MutationVertex { Action = MutationAction.ReplaceSymbol, FilePath = "A.cs" };

        Assert.Equal("1 change", TerminalApp.ChangeCount([manual]));
        Assert.Equal("2 changes in 1 file", TerminalApp.ChangeCount([manual, code]));
        Assert.Equal("No changes", TerminalApp.ChangeCount([]));
    }

    [Fact]
    public void Its_row_in_the_list_needs_no_file()
    {
        var change = new MutationVertex
        {
            FilePath = string.Empty,
            TargetSymbol = "Docker",
            Description = "Start the database",
            Action = MutationAction.Manual
        };

        string rows = Plain(TerminalApp.ChangeRows(change, 1, 60));

        Assert.Equal(2, rows.Split('\n').Length);
        Assert.Contains("Start the database", rows);
        Assert.Contains("Manual", rows);
        Assert.EndsWith("Docker", rows.TrimEnd());
    }
}
