using WonderBuild.Hands.Host.Core;
using WonderBuild.Hands.Host.Core.Locator;
using Range = WonderBuild.Hands.Host.Core.Range;

namespace WonderBuild.Hands.Host.Tests.Core;

/// <summary>anchorMatcher.test.ts and ambiguousAnchor.test.ts, ported.</summary>
public sealed class AnchorMatcherTests
{
    /// <summary>
    /// The symbol lookup as the TypeScript tests' coreLocator runs it: the language server's tree (none: no symbols), the
    /// core's match in it, then the fallbacks with no provider known.
    /// </summary>
    internal static SymbolResolutionResult LocateSymbol(TextSnapshot document, IReadOnlyList<SymbolNode> symbols, SymbolLookupRequest request)
    {
        SymbolResolutionResult astResult;
        if (symbols.Count == 0)
        {
            astResult = new SymbolResolutionResult { Source = ResolutionSource.None, IsDegradedSignatureOnly = false, Reason = "LSP returned 0 document symbols.", NoDocumentSymbols = true };
        }
        else
        {
            var match = SymbolMatching.MatchSymbolInTree(document, symbols, request);
            astResult = match.Result ?? new SymbolResolutionResult
            {
                Source = ResolutionSource.None,
                IsDegradedSignatureOnly = false,
                Reason = $"Symbol '{request.TargetSymbol}' not found in AST.",
                SymbolsWithoutTarget = symbols,
            };
        }
        return SymbolLocator.LocateSymbolRange(document, request, astResult, new SymbolFallbackOptions { SymbolProviderKnown = false });
    }

    private static SymbolNode Sym(string name, SymbolKind kind, (int, int, int, int) range, SymbolNode[]? children = null, (int, int, int, int)? selection = null)
    {
        var r = new Range(range.Item1, range.Item2, range.Item3, range.Item4);
        var s = selection ?? range;
        return new SymbolNode(name, kind, r, new Range(s.Item1, s.Item2, s.Item3, s.Item4), children ?? []);
    }

    /// <summary>Resolves a mutation against source (a C# file at /Options.cs, strict direct apply unless told otherwise).</summary>
    private static TargetRangeResolution Resolve(
        string source,
        SymbolNode[]? lsp = null,
        string action = "ReplaceBlock",
        string? targetSymbol = null,
        string anchor = "",
        string? expectedReplacement = null,
        string filePath = "/Options.cs",
        string languageId = "csharp",
        bool strict = true)
    {
        var document = EditPlanTests.Mock(source, filePath, languageId);
        var payload = new LocateMutationPayload("m", filePath, action, targetSymbol, anchor, expectedReplacement);
        var request = AnchorMatcher.SymbolLookupFor(payload, document.FileName);
        var symbolResult = request != null ? LocateSymbol(document, lsp ?? [], request) : null;
        return AnchorMatcher.ResolveTargetRange(document, payload, strict, symbolResult);
    }

    private static (int?, int?) Lines(TargetRangeResolution r) => (r.Range?.Start.Line, r.Range?.End.Line);

    [Fact]
    public void BoundsSingleAndMultiLineReplacementsFromColumnZero()
    {
        string source = string.Join('\n', "function handle() {", "    const oldVar = 1;", "    replaceMe();", "    keepThis();", "}");
        var single = Resolve(source, anchor: "const oldVar = 1;", filePath: "/test.ts", languageId: "typescript", strict: false);
        Assert.Equal((1, 1), Lines(single));
        Assert.Equal(0, single.Range?.Start.Character);

        var multi = Resolve(source, anchor: "const oldVar = 1;\nreplaceMe();", filePath: "/test.ts", languageId: "typescript", strict: false);
        Assert.Equal((1, 2), Lines(multi));
    }

    [Theory]
    [InlineData("CryptoAnalysis.cs", "c:/workspace/CryptoAnalysis.cs", true)]
    [InlineData("", "a.cs", true)]
    [InlineData(null, "a.cs", true)]
    [InlineData("ProcessPayment", "c:/workspace/OrderService.cs", false)]
    [InlineData("Coordinator", "Coordinator.cs", false)] // a type named like its file is still a member, not the file
    public void TreatsASymbolEqualToTheFileNameOrAnEmptySymbolAsFileLevel(string? targetSymbol, string fileName, bool fileLevel)
    {
        Assert.Equal(fileLevel, AnchorMatcher.IsFileLevelTarget(new LocateMutationPayload("m", fileName, "ReplaceBlock", targetSymbol, ""), fileName));
        Assert.Null(AnchorMatcher.AnalyzeFileLevelConsistency(new LocateMutationPayload("m", "a.cs", "ReplaceBlock", "a.cs", ""), "a.cs").Warning);
    }

    [Fact]
    public void LocatesFileScopeCodeByItsAnchorAndTheWholeDocumentOnlyForReplaceFile()
    {
        string source = string.Join('\n', "using System;", "using System.Collections.Generic;", "", "namespace Demo;", "public class Test {}");
        var usings = Resolve(source, targetSymbol: "CryptoAnalysis.cs", anchor: "using System;\nusing System.Collections.Generic;", filePath: "/test/CryptoAnalysis.cs", strict: false);
        Assert.Equal((0, 1), Lines(usings));
        Assert.False(usings.IsDegradedSignatureOnly);

        var full = Resolve(source, targetSymbol: "CryptoAnalysis.cs", action: "ReplaceFile", filePath: "/test/CryptoAnalysis.cs", strict: false);
        Assert.Equal((0, 4), Lines(full));
    }

    [Fact]
    public void AcceptsOnlyTheCurrentActionNames()
    {
        Assert.Equal(WonderBuild.Core.Models.MutationAction.ReplaceSymbol, MutationActions.TraitsOf("replacesymbol").Action);
        foreach (string? retired in new[] { "Replace", null, "Explode" })
        {
            Assert.ThrowsAny<Exception>(() => MutationActions.TraitsOf(retired));
        }
    }

    /// <summary>A Manual change is the user's own work: the app never sends one, and Hands refuses it if it ever arrives.</summary>
    [Fact]
    public void RefusesAManualChange()
    {
        string manual = nameof(WonderBuild.Core.Models.MutationAction.Manual);

        Assert.ThrowsAny<Exception>(() => MutationActions.TraitsOf(manual));
        Assert.Throws<WonderBuild.Hands.Host.Editing.ChangeRefusedException>(() => WonderBuild.Hands.Host.Editing.MutationTraits.Of(manual));
    }

    private static readonly string ClassSource = string.Join('\n',
        "public sealed class Options",
        "{",
        "    private Foo? _bar;",
        "    public void Run()",
        "    {",
        "        if (_bar != null) { Stop(); }",
        "    }",
        "}");

    // The field range covers only the declarator `_bar`, as Roslyn reports it.
    private static SymbolNode[] OptionsTree() =>
    [
        Sym("Options", SymbolKind.Class, (0, 0, 7, 1), [
            Sym("_bar", SymbolKind.Field, (2, 17, 2, 21)),
            Sym("Run", SymbolKind.Method, (3, 4, 6, 5), [], (3, 16, 3, 19)),
        ], (0, 20, 0, 27)),
    ];

    [Fact]
    public void ExtendsADeclaratorOnlyFieldRangeToItsStatementForAStrictDelete()
    {
        var resolution = Resolve(ClassSource, OptionsTree(), action: "DeleteSymbol", targetSymbol: "_bar");
        Assert.Equal(ResolutionSource.Ast, resolution.Source);
        Assert.Equal((0, 22), (resolution.Range?.Start.Character, resolution.Range?.End.Character));
        Assert.Equal((2, 2), Lines(resolution));
    }

    [Fact]
    public void RefusesADirectApplyWhenTheLanguageServerDoesNotKnowTheSymbol()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Resolve(ClassSource, OptionsTree(), targetSymbol: "TryParse", anchor: "if (_bar != null) { Stop(); }"));
        Assert.Matches("could not be resolved|not found in AST", error.Message);
    }

    [Fact]
    public void LocatesAnInsertBeforeForASymbolNotInTheAstYetByItsUniqueAnchor() =>
        Assert.Equal(3, Resolve(ClassSource, OptionsTree(), action: "InsertBefore", targetSymbol: "TryParse", anchor: "public void Run()").Range?.Start.Line);

    private static readonly string MethodSource = string.Join('\n',
        "public sealed class Options", "{", "    private Foo? _bar;", "    public void Run()", "    {", "        if (_bar != null)", "        {", "            Stop();", "        }", "    }", "}");

    private static readonly string TwoTypes = string.Join('\n', "public class A", "{", "    public int X { get; }", "}", "public class B", "{", "    public int Y { get; }", "}");

    [Fact]
    public void InsertBeforeClosingBraceATypeResolvesToItsOwnClosingBrace()
    {
        var resolution = Resolve(ClassSource, OptionsTree(), action: "InsertBefore", targetSymbol: "Options", anchor: "}");
        Assert.Equal((7, 0), (resolution.Range?.Start.Line, resolution.Range?.Start.Character));
    }

    [Fact]
    public void InsertBeforeClosingBraceAnAbsentMemberGoesBeforeTheOnlyTypesBrace()
    {
        var resolution = Resolve(ClassSource, OptionsTree(), action: "InsertBefore", targetSymbol: "NewTest", anchor: "}");
        Assert.Equal((7, 0), (resolution.Range?.Start.Line, resolution.Range?.Start.Character));
        Assert.Equal("Options", resolution.DocumentSymbol?.Name);
    }

    [Fact]
    public void InsertBeforeClosingBraceInsideAMethodIsStillAmbiguous()
    {
        SymbolNode[] tree = [Sym("Options", SymbolKind.Class, (0, 0, 10, 1), [Sym("Run", SymbolKind.Method, (3, 4, 9, 5), [], (3, 16, 3, 19))], (0, 20, 0, 27))];
        var error = Assert.Throws<InvalidOperationException>(() => Resolve(MethodSource, tree, action: "InsertBefore", targetSymbol: "Run", anchor: "}"));
        Assert.Contains("Ambiguous", error.Message);
    }

    [Fact]
    public void InsertBeforeClosingBraceForAnAbsentMemberIsRefusedWithSeveralTypes()
    {
        SymbolNode[] tree = [Sym("A", SymbolKind.Class, (0, 0, 3, 1), [], (0, 13, 0, 14)), Sym("B", SymbolKind.Class, (4, 0, 7, 1), [], (4, 13, 4, 14))];
        var error = Assert.Throws<InvalidOperationException>(() => Resolve(TwoTypes, tree, action: "InsertBefore", targetSymbol: "TryParse", anchor: "}"));
        Assert.Contains("Ambiguous", error.Message);
    }

    [Fact]
    public void AnInsertAnchorAmbiguousFileWideNamesTheFileNotTheSymbol()
    {
        string source = string.Join('\n', "using System;", "using System;", "", "namespace Demo;", "public sealed class Options", "{", "    public int X { get; }", "}");
        SymbolNode[] tree = [Sym("Options", SymbolKind.Class, (4, 0, 7, 1), [Sym("X", SymbolKind.Property, (6, 4, 6, 25), [], (6, 15, 6, 16))], (4, 20, 4, 27))];
        var error = Assert.Throws<InvalidOperationException>(() => Resolve(source, tree, action: "InsertBefore", targetSymbol: "X", anchor: "using System;"));
        Assert.Contains("Ambiguous", error.Message);
        Assert.Contains("'Options.cs'", error.Message);
        Assert.DoesNotContain("'X'", error.Message);
    }

    private static readonly string UsingsSource =string.Join('\n', "using System;", "", "namespace Demo;", "", "public sealed class Options", "{", "    public int X { get; }", "}");

    private static SymbolNode[] UsingsTree() =>
        [Sym("Options", SymbolKind.Class, (4, 0, 7, 1), [Sym("X", SymbolKind.Property, (6, 4, 6, 25), [], (6, 15, 6, 16))], (4, 20, 4, 27))];

    [Fact]
    public void InsertsAtFileLevelBeforeAUniqueAnchorOutsideTheSymbol()
    {
        var resolution = Resolve(UsingsSource, UsingsTree(), action: "InsertBefore", targetSymbol: "Options", anchor: "namespace Demo;");
        Assert.Equal(2, resolution.Range?.Start.Line);
        Assert.Null(resolution.DocumentSymbol);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StillRefusesAReplaceWhoseAnchorIsOutsideTheSymbol(bool strict)
    {
        var error = Assert.Throws<InvalidOperationException>(() => Resolve(UsingsSource, UsingsTree(), targetSymbol: "Options", anchor: "namespace Demo;", strict: strict));
        Assert.Contains("not found inside target symbol", error.Message);
    }

    private static readonly string FormatterSource = string.Join('\n',
        "public static class Formatter", "{", "    public static string Normalize(string? code)", "    {", "        return code ?? string.Empty;", "    }", "}");

    private static SymbolNode[] FormatterTree() =>
        [Sym("Formatter", SymbolKind.Class, (0, 0, 6, 1), [Sym("Normalize(string?) : string", SymbolKind.Method, (2, 4, 5, 5), [], (2, 25, 2, 34))], (0, 20, 0, 29))];

    private static TargetRangeResolution Rename(string anchor) =>
        Resolve(FormatterSource, FormatterTree(), action: "ReplaceSymbol", targetSymbol: "AlignHeader", anchor: anchor, filePath: "/Formatter.cs");

    [Fact]
    public void ARenameResolvesTheDeclarationWhoseHeaderHoldsTheAnchor()
    {
        var resolution = Rename("public static string Normalize(string? code)");
        Assert.Equal((2, 5), Lines(resolution));
        Assert.Equal("Normalize(string?) : string", resolution.ResolvedTargetSymbol);
    }

    [Fact]
    public void ARenameIsRefusedWhenTheAnchorIsInABody()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Rename("return code ?? string.Empty;"));
        Assert.Matches("could not be resolved|no language-server range", error.Message);
    }

    [Fact]
    public void ARenameResolvesTheDeclarationWhenTheAnchorStartsAtItsDocComment()
    {
        string documented = string.Join('\n',
            "public static class Formatter", "{", "    /// <summary>", "    /// Normalizes.", "    /// </summary>",
            "    public static string Normalize(string? code)", "    {", "        return code ?? string.Empty;", "    }", "}");
        SymbolNode[] tree = [Sym("Formatter", SymbolKind.Class, (0, 0, 9, 1), [Sym("Normalize(string?) : string", SymbolKind.Method, (5, 4, 8, 5), [], (5, 25, 5, 34))], (0, 20, 0, 29))];
        string anchor = string.Join('\n', documented.Split('\n')[2..8]);

        var resolution = Resolve(documented, tree, action: "ReplaceSymbol", targetSymbol: "AlignHeader", anchor: anchor, filePath: "/Formatter.cs");
        Assert.Equal("Normalize(string?) : string", resolution.ResolvedTargetSymbol);
        Assert.Equal((5, 8), Lines(resolution));
    }

    private static readonly string SameNameSource = string.Join('\n',
        "public sealed class Options",
        "{",
        "    public Options(string name)",
        "    {",
        "        Name = name;",
        "    }",
        "    public void Run(int count) { }",
        "    public void Run(string label) { }",
        "}");

    private static SymbolNode[] SameNameTree()
    {
        SymbolNode Member(string name, SymbolKind kind, int start, int end) => Sym(name, kind, (start, 4, end, 40), [], (start, 16, start, 19));
        return
        [
            Sym("Options", SymbolKind.Class, (0, 0, 8, 1), [
                Member("Options(string)", SymbolKind.Constructor, 2, 5),
                Member("Run(int) : void", SymbolKind.Method, 6, 6),
                Member("Run(string) : void", SymbolKind.Method, 7, 7),
            ], (0, 20, 0, 27)),
        ];
    }

    public static TheoryData<string, string, string, string?, int, int> SameNameCases() => new()
    {
        { "keeps the class for a class/constructor name clash", "Options", "public Options(string name)", null, 0, 8 },
        {
            "picks the constructor for a replacement sized like the constructor", "Options", "public Options(string name)",
            "public Options(string name, int level)\n{\n    Name = name;\n    Level = level;\n}", 2, 5
        },
        { "keeps the class for a replacement sized like the class", "Options", "public Options(string name)", SameNameSource.Replace("Name = name;", "Name = name.Trim();"), 0, 8 },
        { "picks the overload that contains the anchor", "Run", "public void Run(string label) { }", null, 7, 7 },
    };

    [Theory]
    [MemberData(nameof(SameNameCases))]
    public void SameNameSymbolsAreToldApartByTheAnchor(string name, string targetSymbol, string anchor, string? expectedReplacement, int start, int end)
    {
        var resolution = Resolve(SameNameSource, SameNameTree(), action: "ReplaceSymbol", targetSymbol: targetSymbol, anchor: anchor, expectedReplacement: expectedReplacement);
        Assert.True((start, end) == Lines(resolution), name);
    }

    // ambiguousAnchor.test.ts: an anchor that matches several places: direct apply refuses it, and Arm & Locate takes the
    // first match with a warning carrying the count.
    private static readonly string[] PickLines = ["function pick(a, b) {", "    if (!a) {", "        return null;", "    }", "    if (!b) {", "        return null;", "    }", "    return a;", "}"];

    private static LocateAndPlanResult Pick(string anchor, PlanMode mode) => LocateAndPlan.Run(new LocateAndPlanInput(
        new TextSnapshot(string.Join('\n', PickLines), "/pick.ts", "typescript"),
        null,
        new LocateMutationPayload("m", "/pick.ts", "ReplaceBlock", "pick.ts", anchor, "return undefined;"),
        mode,
        false));

    [Fact]
    public void ArmAndLocateSelectsTheFirstOfSeveralPlaces_NamingTheOthers()
    {
        // The developer decides (the user, 2026-12-22): 1.0.3 refused here.
        var plan = Assert.IsType<EditPlan>(Pick("return null;", PlanMode.Arm).Plan);
        Assert.Equal(2, plan.EditRange.Start.Line);
        Assert.Equal(["Contrepoint: 2 places match. Selected line 3; also fits line 6."], plan.Resolution.Warnings);
    }

    [Fact]
    public void AMarkupAnchorFoundInSeveralPlacesTakesTheFirstsElementOnlyInArm()
    {
        // 2026-12-19: "<MenuFlyoutSeparator />" matched five separators; the first, in the column menu, was the wrong one.
        var document = EditPlanTests.Mock(string.Join("\n",
            "<Page>",
            "  <MenuFlyout x:Name=\"ColumnMenu\">",
            "    <MenuFlyoutItem Text=\"Rename\" />",
            "    <MenuFlyoutSeparator />",
            "  </MenuFlyout>",
            "  <MenuFlyout x:Name=\"TaskMenu\">",
            "    <MenuFlyoutItem Text=\"Move Next\" />",
            "    <MenuFlyoutSeparator />",
            "  </MenuFlyout>",
            "</Page>"), "/Views/BoardPage.xaml", "xml");

        LocateAndPlanResult Run(string action, string code, PlanMode mode) => LocateAndPlan.Run(new LocateAndPlanInput(
            document, null, new LocateMutationPayload("m", "/Views/BoardPage.xaml", action, "MenuFlyout", "<MenuFlyoutSeparator />", code), mode, false));

        var refusal = Assert.IsType<EditPlanRefusal>(Run("ReplaceBlock", "<Sep />", PlanMode.Direct).Plan);
        Assert.Contains("matches 2 places", refusal.Reason);
        Assert.Contains("(lines 4, 8)", refusal.Reason);
        Assert.IsType<EditPlanRefusal>(Run("ReplaceSymbol", "<MenuFlyout>\n  <MenuFlyoutItem Text=\"Rename\" />\n</MenuFlyout>", PlanMode.Direct).Plan);

        var block = Assert.IsType<EditPlan>(Run("ReplaceBlock", "<Sep />", PlanMode.Arm).Plan);
        Assert.Equal((3, 3), (block.EditRange.Start.Line, block.EditRange.End.Line));
        Assert.Equal(["Contrepoint: 2 places match. Selected line 4; also fits line 8."], block.Resolution.Warnings);

        // A whole element: the one around the first match, not only the anchor's line.
        var element = Assert.IsType<EditPlan>(Run("ReplaceSymbol", "<MenuFlyout>\n  <MenuFlyoutItem Text=\"Rename\" />\n</MenuFlyout>", PlanMode.Arm).Plan);
        Assert.Equal((1, 4), (element.EditRange.Start.Line, element.EditRange.End.Line));
        Assert.Equal(["Contrepoint: 2 places match. Selected line 2; also fits line 8."], element.Resolution.Warnings);
    }

    [Fact]
    public void TheRefusalListsOnlyTheMatchesOfTheSearchedRange()
    {
        // Three separators; a search of lines 3-6 found two. The message names those two, not the one before.
        var document = EditPlanTests.Mock("a\n<Sep />\nb\n<Sep />\nc\n<Sep />\nd", "/P.xaml", "xml");

        string message = NormalizedTextScanner.AmbiguousAnchorMessage(document, "<Sep />", 2, "Menu", 2, 6);

        Assert.Contains("matches 2 places in 'Menu' (lines 4, 6)", message);
    }

    [Fact]
    public void TheLocatorStillTakesAMarkupAnchorFoundOnce()
    {
        var document = EditPlanTests.Mock("<Page>\n  <MenuFlyout>\n    <MenuFlyoutSeparator />\n  </MenuFlyout>\n</Page>", "/Views/P.xaml", "xml");

        var result = LocateSymbol(document, [], new SymbolLookupRequest("MenuFlyout", "<MenuFlyoutSeparator />"));

        Assert.NotNull(result.Range); // the one <MenuFlyout>, which holds the separator
        Assert.InRange(2, result.Range!.Start.Line, result.Range.End.Line);
    }

    [Fact]
    public void AUniqueAnchorCarriesNoSuchWarning() =>
        Assert.DoesNotContain(Pick("return a;", PlanMode.Arm).Resolution?.Warnings ?? [], w => w.Contains("places"));

    [Fact]
    public void DirectApplyRefusesAnAmbiguousAnchor()
    {
        var refusal = Assert.IsType<EditPlanRefusal>(Pick("return null;", PlanMode.Direct).Plan);
        Assert.Contains("Ambiguous", refusal.Reason);
    }
}
