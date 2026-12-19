using WonderBuild.Hands.Host.Core;
using WonderBuild.Hands.Host.Core.Locator;
using Range = WonderBuild.Hands.Host.Core.Range;

namespace WonderBuild.Hands.Host.Tests.Core;

/// <summary>
/// Bugs the C# core inherited from the TypeScript core, fixed in the C# only: the post-edit check's target and collapse
/// rules, positions outside their line, a start line near int.MaxValue, and a glob that backtracks without end.
/// </summary>
public sealed class CoreFixesTests
{
    private static SymbolNode Symbol(string name, SymbolKind kind, params SymbolNode[] children)
    {
        var range = new Range(0, 0, 0, 0);
        return new SymbolNode(name, kind, range, range, children, "");
    }

    private static PostEditVerificationResult Verify(SymbolNode[] before, SymbolNode[] after, string target, string action) =>
        AstVerifier.VerifyPostEditIntegrity(new PostEditVerificationInput("csharp", "x", "x", before, after, target, action));

    // --- AstVerifier: which symbol the target names ---

    [Fact]
    public void A_qualified_target_is_the_symbol_of_that_parent_not_the_first_of_its_name()
    {
        // ClassB.Run replaced, but ClassA.Run went with it: ClassA.Run is collateral, not the target.
        var before = new[] { Symbol("ClassA", SymbolKind.Class, Symbol("Run()", SymbolKind.Method)), Symbol("ClassB", SymbolKind.Class, Symbol("Run()", SymbolKind.Method)) };
        var after = new[] { Symbol("ClassA", SymbolKind.Class), Symbol("ClassB", SymbolKind.Class, Symbol("Run()", SymbolKind.Method)) };

        var result = Verify(before, after, "ClassB.Run", "ReplaceSymbol");

        Assert.False(result.Valid);
        Assert.Equal("AST verification failed: mutation corrupted or removed adjacent symbol 'Run()'.", result.Reason);
    }

    [Fact]
    public void A_qualified_target_may_remove_its_own_symbol_but_not_the_same_name_in_another_class()
    {
        var before = new[] { Symbol("ClassA", SymbolKind.Class, Symbol("Run()", SymbolKind.Method)), Symbol("ClassB", SymbolKind.Class, Symbol("Run()", SymbolKind.Method)) };
        var after = new[] { Symbol("ClassA", SymbolKind.Class, Symbol("Run()", SymbolKind.Method)), Symbol("ClassB", SymbolKind.Class) };

        Assert.True(Verify(before, after, "ClassB.Run", "DeleteSymbol").Valid);
    }

    [Fact]
    public void An_unqualified_name_two_classes_share_names_neither_so_neither_is_checked_as_the_target()
    {
        // Which Run is meant is unknown: both are left to the edit, every other symbol is still checked.
        var before = new[] { Symbol("ClassA", SymbolKind.Class, Symbol("Run()", SymbolKind.Method), Symbol("Stop()", SymbolKind.Method)), Symbol("ClassB", SymbolKind.Class, Symbol("Run()", SymbolKind.Method)) };
        var lostRun = new[] { Symbol("ClassA", SymbolKind.Class, Symbol("Stop()", SymbolKind.Method)), Symbol("ClassB", SymbolKind.Class, Symbol("Run()", SymbolKind.Method)) };
        var lostStop = new[] { Symbol("ClassA", SymbolKind.Class, Symbol("Run()", SymbolKind.Method)), Symbol("ClassB", SymbolKind.Class, Symbol("Run()", SymbolKind.Method)) };

        Assert.True(Verify(before, lostRun, "Run", "ReplaceSymbol").Valid);
        Assert.Contains("'Stop()'", Verify(before, lostStop, "Run", "ReplaceSymbol").Reason);
    }

    [Fact]
    public void A_target_found_nowhere_skips_the_members_of_a_parent_of_its_name_not_of_a_name_ending_in_it()
    {
        // "Bar" is not in the tree: Foobar's member is not Bar's and must survive.
        var before = new[] { Symbol("Foobar", SymbolKind.Class, Symbol("Child()", SymbolKind.Method)) };
        var after = new[] { Symbol("Foobar", SymbolKind.Class) };

        var result = Verify(before, after, "Bar", "ReplaceBlock");

        Assert.Equal("AST verification failed: mutation corrupted or removed adjacent symbol 'Child()'.", result.Reason);
    }

    [Fact]
    public void An_unqualified_name_of_two_classes_leaves_the_second_one_to_the_edit_too()
    {
        // "Run" names neither ClassA.Run nor ClassB.Run for sure: losing ClassB.Run is no collateral damage.
        var before = new[] { Symbol("ClassA", SymbolKind.Class, Symbol("Run()", SymbolKind.Method)), Symbol("ClassB", SymbolKind.Class, Symbol("Run()", SymbolKind.Method)) };
        var lostSecond = new[] { Symbol("ClassA", SymbolKind.Class, Symbol("Run()", SymbolKind.Method)), Symbol("ClassB", SymbolKind.Class) };

        Assert.True(Verify(before, lostSecond, "Run", "ReplaceSymbol").Valid);
    }

    [Fact]
    public void A_name_is_nested_in_the_first_only_below_its_dotted_key_not_below_a_key_it_starts()
    {
        // Runb.Run is not inside Run: of the two Runs the target is unknown, so Runb.Run is not the target's to lose either.
        var before = new[] { Symbol("A", SymbolKind.Class, Symbol("Run()", SymbolKind.Method), Symbol("Runb", SymbolKind.Class, Symbol("Run()", SymbolKind.Method))) };
        var lostInner = new[] { Symbol("A", SymbolKind.Class, Symbol("Run()", SymbolKind.Method), Symbol("Runb", SymbolKind.Class)) };

        Assert.True(Verify(before, lostInner, "Run", "ReplaceSymbol").Valid);
    }

    [Fact]
    public void A_type_and_its_constructor_of_one_name_are_one_target()
    {
        var before = new[] { Symbol("Widget", SymbolKind.Class, Symbol("Widget()", SymbolKind.Constructor), Symbol("Run()", SymbolKind.Method)), Symbol("Other", SymbolKind.Class) };
        var lostRun = new[] { Symbol("Widget", SymbolKind.Class, Symbol("Widget()", SymbolKind.Constructor)), Symbol("Other", SymbolKind.Class) };
        var lostOther = new[] { Symbol("Widget", SymbolKind.Class, Symbol("Widget()", SymbolKind.Constructor), Symbol("Run()", SymbolKind.Method)) };

        // Widget and everything in it are the target's; Other is not.
        Assert.True(Verify(before, lostRun, "Widget", "ReplaceSymbol").Valid);
        Assert.Contains("'Other'", Verify(before, lostOther, "Widget", "ReplaceSymbol").Reason);
    }

    [Fact]
    public void A_qualified_target_is_not_matched_by_a_longer_parent_name_ending_in_its_own()
    {
        var before = new[] { Symbol("XClassB", SymbolKind.Class, Symbol("Run()", SymbolKind.Method)), Symbol("ClassB", SymbolKind.Class, Symbol("Run()", SymbolKind.Method)) };
        var lostX = new[] { Symbol("XClassB", SymbolKind.Class), Symbol("ClassB", SymbolKind.Class, Symbol("Run()", SymbolKind.Method)) };

        var result = Verify(before, lostX, "ClassB.Run", "ReplaceSymbol");

        Assert.Equal("AST verification failed: mutation corrupted or removed adjacent symbol 'Run()'.", result.Reason);
    }

    [Fact]
    public void A_qualifier_of_three_names_is_matched_whole()
    {
        var before = new[]
        {
            Symbol("Outer", SymbolKind.Class,
                Symbol("ClassA", SymbolKind.Class, Symbol("Run()", SymbolKind.Method)),
                Symbol("ClassB", SymbolKind.Class, Symbol("Run()", SymbolKind.Method))),
        };
        var lostA = new[] { Symbol("Outer", SymbolKind.Class, Symbol("ClassA", SymbolKind.Class), Symbol("ClassB", SymbolKind.Class, Symbol("Run()", SymbolKind.Method))) };

        var result = Verify(before, lostA, "Outer.ClassB.Run", "ReplaceSymbol");

        Assert.Equal("AST verification failed: mutation corrupted or removed adjacent symbol 'Run()'.", result.Reason);
    }

    [Theory]
    [InlineData("ClassB<T>.Run")]
    [InlineData("ClassB<A<B>C>.Run")]
    [InlineData("ClassB<Dictionary<string, int>>.Run(int)")]
    [InlineData("ClassB..Run")]
    public void A_qualified_target_with_generic_arguments_or_an_empty_part_is_still_the_symbol_of_its_parent(string target)
    {
        var before = new[] { Symbol("ClassA", SymbolKind.Class, Symbol("Run()", SymbolKind.Method)), Symbol("ClassB", SymbolKind.Class, Symbol("Run()", SymbolKind.Method)) };
        var lostA = new[] { Symbol("ClassA", SymbolKind.Class), Symbol("ClassB", SymbolKind.Class, Symbol("Run()", SymbolKind.Method)) };

        var result = Verify(before, lostA, target, "ReplaceSymbol");

        Assert.Equal("AST verification failed: mutation corrupted or removed adjacent symbol 'Run()'.", result.Reason);
    }

    // --- AstVerifier: an empty tree after the edit ---

    [Fact]
    public void Deleting_one_of_two_symbols_is_no_collapse_even_when_the_others_name_starts_with_its_name()
    {
        var before = new[] { Symbol("Widget", SymbolKind.Class), Symbol("WidgetFactory", SymbolKind.Class) };

        Assert.Equal("AST verification failed: document symbol tree collapsed after edit.", Verify(before, [], "Widget", "DeleteSymbol").Reason);
    }

    [Fact]
    public void Deleting_the_files_only_symbol_with_its_members_is_no_collapse()
    {
        var before = new[] { Symbol("Widget", SymbolKind.Class, Symbol("Run()", SymbolKind.Method), Symbol("_count", SymbolKind.Field)) };

        Assert.True(Verify(before, [], "Widget", "DeleteSymbol").Valid);
    }

    [Fact]
    public void An_empty_tree_is_still_a_collapse_when_the_edit_was_not_a_delete_of_every_symbol()
    {
        var one = new[] { Symbol("Widget", SymbolKind.Class, Symbol("Run()", SymbolKind.Method)) };
        var two = new[] { Symbol("Widget", SymbolKind.Class), Symbol("Other", SymbolKind.Class) };
        const string collapsed = "AST verification failed: document symbol tree collapsed after edit.";

        Assert.Equal(collapsed, Verify(one, [], "Widget", "ReplaceSymbol").Reason);
        Assert.Equal(collapsed, Verify(one, [], "Widget.Run", "DeleteSymbol").Reason);
        Assert.Equal(collapsed, Verify(two, [], "Widget", "DeleteSymbol").Reason);
        Assert.Equal(collapsed, Verify(one, [], "Widget", "DeleteBlock").Reason);
    }

    // --- Positions outside their line ---

    [Fact]
    public void A_negative_character_in_the_baseline_edit_is_the_start_of_its_line()
    {
        var comparison = new BaselineComparison("a\nbc\nd", "a\nbc\nd");

        Assert.Equal("a\nXc\nd", comparison.ApplyEdit(new LivePosition(1, -5), new LivePosition(1, 1), "X"));
        Assert.Equal("a\nXbc\nd", comparison.ApplyEdit(new LivePosition(1, -5), new LivePosition(1, -1), "X"));
    }

    [Fact]
    public void A_negative_end_character_of_a_delete_is_the_start_of_its_line()
    {
        var doc = new TextSnapshot("a\n    X\nb", "/A.cs", "csharp");

        var span = EditPlan.WholeLineDeleteSpan(doc, new Range(1, 0, 1, -2));

        // As at character 0: the code on the line takes the deleted span's place, which is empty here.
        Assert.Equal(EditPlan.WholeLineDeleteSpan(doc, new Range(1, 0, 1, 0)), span);
        Assert.Equal(new Range(1, 4, 1, 4), span);
    }

    [Fact]
    public void A_saved_check_starting_near_int_MaxValue_is_past_the_end_of_the_file()
    {
        var result = IndentationCheck.CheckSaved("a\nb", int.MaxValue, "\n    x");

        Assert.Null(result.Mismatch);
        Assert.Equal(int.MaxValue, result.FirstLine);
        Assert.Null(result.Repairs);
    }

    // --- Glob: a pattern that backtracks without end ---

    [Fact]
    public void A_glob_match_that_runs_out_of_time_is_no_match()
    {
        // Every "**" can take any of the a's: the backtracking grows as the length to the eleventh power.
        var glob = Glob.CompileGlob(string.Concat(Enumerable.Repeat("**a", 11)) + "**c", ignoreCase: false);
        string path = new('a', 400);

        Assert.False(glob.Matches(path));
        Assert.False(glob.MatchesPathOrFolder(path));
        Assert.True(Glob.CompileGlob("**a**c", ignoreCase: false).Matches("xxaxxc"));
    }
}
