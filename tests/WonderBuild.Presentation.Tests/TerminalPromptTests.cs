using System.Text.RegularExpressions;
using WonderBuild.Brain.Terminal;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using Xunit;

namespace WonderBuild.Presentation.Tests;

/// <summary>The terminal front end's prompt: what is typed, and the rows above it.</summary>
public sealed class TerminalPromptTests
{
    private static TermKey Key(ConsoleKey key) => new(new ConsoleKeyInfo('\0', key, false, false, false), false);

    [Fact]
    public void Up_and_back_down_keeps_what_was_being_typed()
    {
        var box = new PromptBox();
        box.Remember("first");
        box.Remember("second");
        box.Set("half typed");

        box.OnKey(Key(ConsoleKey.UpArrow));
        box.OnKey(Key(ConsoleKey.UpArrow));
        Assert.Equal("first", box.Text);
        box.OnKey(Key(ConsoleKey.DownArrow));
        box.OnKey(Key(ConsoleKey.DownArrow));

        Assert.Equal("half typed", box.Text);
    }

    [Fact]
    public void A_message_is_shown_while_a_run_goes()
    {
        var rows = TerminalApp.StatusRows("Coding (12s)", "A run is going.", isError: false, width: 80);

        Assert.Equal(2, rows.Count);
        Assert.Contains("Coding", rows[0]);
        Assert.Contains("A run is going.", rows[1]);
    }

    [Theory]
    [InlineData(true)]  // saved: the next change comes up
    [InlineData(false)] // disarmed: the same change stays
    public void What_arming_said_goes_when_the_change_is_no_longer_armed(bool anotherIsShown)
    {
        const string paste = "[09:23:34] Paste to apply (Ctrl+V).";
        object first = new(), next = new();
        var message = new ArmMessage();

        Assert.Equal(paste, message.Of(paste, first, isArmed: false)); // reported just before the change shows as armed
        Assert.Equal(paste, message.Of(paste, first, isArmed: true));

        object shown = anotherIsShown ? next : first;
        Assert.Equal(string.Empty, message.Of(paste, shown, isArmed: false));
        Assert.Equal(string.Empty, message.Of(paste, shown, isArmed: false));
        Assert.Equal("[09:24:01] Paste to apply (Ctrl+V).", message.Of("[09:24:01] Paste to apply (Ctrl+V).", shown, isArmed: true));
    }

    [Fact]
    public void A_message_that_came_with_the_end_of_the_arm_or_without_one_stays()
    {
        object first = new(), next = new();
        var message = new ArmMessage();
        message.Of("Paste to apply.", first, isArmed: true);

        Assert.Equal("The paste broke the file.", message.Of("The paste broke the file.", first, isArmed: false));
        Assert.Equal("The paste broke the file.", message.Of("The paste broke the file.", next, isArmed: false));
    }

    private static string Plain(string row) => Regex.Replace(row, "\x1b\\[[0-9;]*m", string.Empty);

    private static MutationVertex Change(string description, bool hasCode) => new()
    {
        Description = description, TargetSymbol = "Add", Action = MutationAction.InsertBefore, FilePath = "Calc.cs", ReplacementCode = hasCode ? "code" : null,
    };

    [Fact]
    public void The_running_row_ticks_the_finished_phases_and_counts_the_code_written()
    {
        var changes = new[] { Change("a", true), Change("b", true), Change("c", false) };
        var phases = new RunPhases();
        string Row(int width) => Plain(phases.Row("*", phase => RunPhases.CountOf(phase, 4, changes), "Starting", "(9s)", width));

        Assert.Equal(" * Starting (9s)", Row(80));
        phases.Enter(PromptPhaseLabels.Hydration);
        phases.Enter(PromptPhaseLabels.Design);
        phases.Enter(PromptPhaseLabels.Coding);
        Assert.Equal(" ✓ Hydration 4 files  ✓ Design 3 changes  * Coding 2/3 (9s)", Row(80));
        Assert.Equal(" ✓ Design 3 changes  * Coding 2/3 (9s)", Row(45));
        Assert.Equal(" * Coding 2/3 (9s)", Row(20));

        // A design that asks for more files goes back.
        phases.Enter(PromptPhaseLabels.Hydration);
        Assert.Equal(" * Hydration 4 files (9s)", Row(80));
    }

    [Fact]
    public void A_change_without_code_is_retried_not_reviewed()
    {
        var failed = Change("failed", hasCode: false);
        failed.State = MutationState.Error;
        var ready = Change("ready", hasCode: true);

        Assert.Equal((false, true), (TerminalApp.IsReviewable(failed), TerminalApp.IsRetryable(failed)));
        Assert.Equal((true, false), (TerminalApp.IsReviewable(ready), TerminalApp.IsRetryable(ready)));
        failed.IsRejected = true;
        Assert.False(TerminalApp.IsRetryable(failed));
    }

    [Fact]
    public void The_end_of_a_run_lists_only_the_changes_left_without_code()
    {
        Assert.Equal(new[] { " ● The code is ready 9s" }, TerminalApp.CodeRows([Change("a", true), Change("b", true)], "9s", 80).Select(Plain));

        var rows = TerminalApp.CodeRows([Change("a", true), Change("b", false)], "9s", 80).Select(Plain).ToList();
        Assert.Equal(" ● 1 of 2 changes have their code 9s, not these:", rows[0]);
        Assert.StartsWith("    2 ○ b  Calc.cs", rows[1]);
        Assert.Equal(3, rows.Count);
    }

    private static List<string> Listed(string description, string symbol, MutationAction action, int width = 85, string file = "Calc.cs") =>
        TerminalApp.ChangeRows(new MutationVertex { Description = description, TargetSymbol = symbol, Action = action, FilePath = file }, 1, width)
            .Select(Plain).ToList();

    [Fact]
    public void An_inserted_member_is_listed_by_what_it_is_not_by_its_neighbour()
    {
        Assert.Equal(new[] { "    1 ○ Insert Divide method  Calc.cs", "        ↑ Insert before  int Add(int a, int b)" },
            Listed("Insert Divide method", "int Add(int a, int b)", MutationAction.InsertBefore));
    }

    [Theory]
    [InlineData("TerminalApp.ChangeRows", 40, "TerminalApp.ChangeRows")]
    [InlineData("WonderBuild.Brain.Terminal.TerminalApp.ChangeRows", 25, "…TerminalApp.ChangeRows")]
    [InlineData("WonderBuild.Brain.Terminal.TerminalApp.ChangeRows", 12, "…ChangeRows")]
    [InlineData("public static Dictionary<string, List<int>> GroupByLength(string text)", 30, "…GroupByLength(string text)")]
    [InlineData("My.Name.Space.Cache<System.Guid, int>.Add(System.Guid key)", 45, "…Cache<System.Guid, int>.Add(System.Guid key)")]
    [InlineData("AVeryLongMemberNameWithoutAnyNamespace", 12, "AVeryLongMe…")]
    public void A_long_symbol_loses_its_front_and_keeps_the_members_name(string symbol, int width, string shown) =>
        Assert.Equal(shown, Plain(TerminalApp.FitSymbol(symbol, width)));

    [Fact]
    public void A_description_of_two_rows_is_shown_in_full_under_itself()
    {
        const string text = "Modify Subtract to throw OverflowException on integer overflow using Math.SubtractExact";
        var rows = Listed(text, "public static int Subtract(int a, int b)", MutationAction.ReplaceSymbol, width: 60);

        Assert.All(rows, row => Assert.True(Term.Width(row) <= 60, row));
        Assert.All(rows.Skip(1), row => Assert.StartsWith("        ", row));
        Assert.StartsWith(text, string.Join(" ", rows.Select(row => row[8..].Trim())));
        Assert.StartsWith("☉ Replace symbol", rows[^1].Trim());
    }

    [Fact]
    public void A_very_long_description_is_cut_at_two_rows_with_the_file_after_it()
    {
        string text = string.Join(" ", Enumerable.Range(1, 60).Select(i => $"word{i}"));
        var rows = Listed(text, "Add", MutationAction.InsertBefore, width: 60);

        Assert.Equal(3, rows.Count);
        Assert.EndsWith("…  Calc.cs", rows[1]);
        Assert.Equal("↑ Insert before  Add", rows[2].Trim());

        // A long path gets its own row rather than squeezing the text out.
        rows = Listed(text, "Add", MutationAction.InsertBefore, width: 60, file: "src/Some/Deep/Folder/With/A/LongFileName.cs");
        Assert.Equal(4, rows.Count);
        Assert.EndsWith("…", rows[1]);
        Assert.Equal("src/Some/Deep/Folder/With/A/LongFileName.cs", rows[2].Trim());
        Assert.All(rows, row => Assert.True(Term.Width(row) <= 60, row));
    }

    [Fact]
    public void Without_a_description_the_symbol_is_shown_and_a_new_file_is_not_named_twice()
    {
        Assert.Equal(new[] { "    1 ○ ↑ Insert before  Add  Calc.cs" }, Listed("", "Add", MutationAction.InsertBefore));
        Assert.Equal(new[] { "    1 ○ Add the notes  docs/notes.md", "        + New file" },
            Listed("Add the notes", "notes.md", MutationAction.CreateFile, file: "docs/notes.md"));
    }
}
