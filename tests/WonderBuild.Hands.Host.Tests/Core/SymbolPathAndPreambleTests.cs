using WonderBuild.Hands.Host.Core;
using Range = WonderBuild.Hands.Host.Core.Range;

namespace WonderBuild.Hands.Host.Tests.Core;

/// <summary>symbolPath.test.ts and symbolPreamble.test.ts, ported.</summary>
public sealed class SymbolPathAndPreambleTests
{
    private static SymbolNode Sym(string name, SymbolKind kind, int line, params SymbolNode[] children) =>
        new(name, kind, new Range(line, 0, line, 0), new Range(line, 0, line, 0), children);

    private static readonly SymbolNode[] Tree =
    [
        Sym("WonderBuild.Core", SymbolKind.Namespace, 0,
            Sym("Repository<T>", SymbolKind.Class, 1,
                Sym("Find(System.String id)", SymbolKind.Method, 2),
                Sym("Find(int id)", SymbolKind.Method, 3)),
            Sym("Runner", SymbolKind.Class, 6,
                Sym("Find()", SymbolKind.Method, 7))),
    ];

    [Fact]
    public void DropsGenericArgumentsAndNeverSplitsOnDotsInsideParameters()
    {
        Assert.Equal("Repository.Find", SymbolPath.NormalizeSymbolPath("Repository<T>.Find(System.String id)"));
        Assert.Equal("Map.Get", SymbolPath.NormalizeSymbolPath("Map<string, List<int>>.Get"));
        Assert.Equal(["Ns", "Repo", "Run"], SymbolPath.SymbolPathSegments("Ns.Repo<Ns.Item>.Run(System.Int32)"));
    }

    [Fact]
    public void FindsAMemberOfAGenericTypeWithOrWithoutItsTypeParameters()
    {
        Assert.Equal(2, SymbolPath.FindSymbolAtPath(Tree, "Repository<T>.Find(System.String)")?.Range.Start.Line);
        Assert.Equal(2, SymbolPath.FindSymbolAtPath(Tree, "Repository.Find")?.Range.Start.Line);
    }

    [Fact]
    public void MatchesADottedNamespaceNameAgainstAsManySegments()
    {
        Assert.Equal(7, SymbolPath.FindSymbolAtPath(Tree, "WonderBuild.Core.Runner.Find")?.Range.Start.Line);
        Assert.Equal(1, SymbolPath.FindSymbolAtPath(Tree, "WonderBuild.Core.Repository")?.Range.Start.Line);
    }

    [Fact]
    public void StaysCaseSensitiveAndGivesUpOnAnAmbiguousBareName()
    {
        Assert.Null(SymbolPath.FindSymbolAtPath(Tree, "runner.Find"));
        Assert.Null(SymbolPath.FindSymbolAtPath(Tree, "Gone.Find"));
    }

    private const string Declaration = "public sealed partial class DiagnosticConsoleViewModel : ViewModelBase";

    private static readonly string Original = string.Join('\n',
        "/// <summary>Diagnostics console.</summary>", "[GenViewModel]", Declaration, "{", "    private int _a;", "}");

    [Fact]
    public void RefusesAReplacementThatDropsTheAttributesAndDocComment()
    {
        string replacement = $"{Declaration}\n{{\n    private int _a;\n    private int _b;\n}}";
        Assert.Equal(["/// <summary>Diagnostics console.</summary>", "[GenViewModel]"], SymbolPreamble.FindOmittedPreamble(Original, Declaration, replacement));
    }

    [Fact]
    public void AcceptsAReplacementThatRepeatsOrRewritesThePreamble()
    {
        Assert.Null(SymbolPreamble.FindOmittedPreamble(Original, Declaration, $"[GenViewModel]\n{Declaration}\n{{\n}}"));
        Assert.Null(SymbolPreamble.FindOmittedPreamble(Original, Declaration, $"/// <summary>New text.</summary>\n[GenViewModel(Strict = true)]\n{Declaration}\n{{\n}}"));
    }

    [Fact]
    public void IgnoresIndentationAndSpacingDifferences()
    {
        string indented = string.Join("\r\n", Original.Split('\n').Select(line => $"    {line}"));
        Assert.Null(SymbolPreamble.FindOmittedPreamble(indented, Declaration, $"  [GenViewModel]\n    {Declaration}\n{{\n}}"));
    }

    [Fact]
    public void HasNothingToRefuseWithoutAPreambleOrADeclarationLine()
    {
        Assert.Null(SymbolPreamble.FindOmittedPreamble($"{Declaration}\n{{\n}}", Declaration, $"{Declaration}\n{{\n    int x;\n}}"));
        Assert.Null(SymbolPreamble.FindOmittedPreamble(Original, "class Elsewhere", $"{Declaration}\n{{\n}}"));
        Assert.Null(SymbolPreamble.FindOmittedPreamble(Original, null, $"{Declaration}\n{{\n}}"));
    }

    [Fact]
    public void WorksForDecoratorsInOtherLanguages()
    {
        string python = "@dataclass\nclass Point:\n    x: int";
        Assert.Equal(["@dataclass"], SymbolPreamble.FindOmittedPreamble(python, "class Point:", "class Point:\n    x: int\n    y: int"));
        Assert.Null(SymbolPreamble.FindOmittedPreamble(python, "class Point:", "@dataclass(frozen=True)\nclass Point:\n    x: int"));
    }

    private static readonly string[] File =
    [
        "public static class SourceCodeFormatter",   // 0
        "{",                                          // 1
        "    // ordinary comment, not documentation", // 2
        "",                                           // 3
        "    /// <summary>",                          // 4
        "    /// Corrects method headers.",           // 5
        "    /// </summary>",                         // 6
        "    [Pure]",                                 // 7  <- Roslyn's range starts here
        "    public static string Normalize(string? code)", // 8
        "    {",                                      // 9
        "    }",                                      // 10
    ];

    [Fact]
    public void ExtendsTheSpanOverTheDocCommentDirectlyAboveOnly()
    {
        Assert.Equal(4, SymbolPreamble.StartIncludingDocComment(l => File[l], 7));
        Assert.Equal(4, SymbolPreamble.StartIncludingDocComment(l => File[l], 4));
        Assert.Equal(1, SymbolPreamble.StartIncludingDocComment(l => File[l], 1));
        Assert.Equal(0, SymbolPreamble.StartIncludingDocComment(l => File[l], 0));
    }

    [Fact]
    public void CoversBlockDocCommentsButNeverAnOrdinaryBlockOrAContinuedExpression()
    {
        string[] ts = ["/**", " * Adds.", " */", "@Injectable()", "export class Adder {}"];
        Assert.Equal(0, SymbolPreamble.StartIncludingDocComment(l => ts[l], 3));
        string[] plain = ["/*", " * Helper.", " */", "void Run() {}"];
        Assert.Equal(3, SymbolPreamble.StartIncludingDocComment(l => plain[l], 3));
        string[] code = ["int x = a", "    * b;", "void Run() {}"];
        Assert.Equal(2, SymbolPreamble.StartIncludingDocComment(l => code[l], 2));
    }

    [Fact]
    public void WithTheDocCommentInTheSpanADroppedOneIsRefusedAndARepeatedOneIsNot()
    {
        string span = string.Join('\n', File[SymbolPreamble.StartIncludingDocComment(l => File[l], 7)..11]);
        string declaration = "public static string Normalize(string? code)";
        Assert.NotNull(SymbolPreamble.FindOmittedPreamble(span, declaration, $"{declaration}\n{{\n}}"));
        string repeated = "/// <summary>\n/// Corrects method headers.\n/// </summary>\n[Pure]\npublic static string AlignHeader(string? code)\n{\n}";
        Assert.Null(SymbolPreamble.FindOmittedPreamble(span, declaration, repeated));
    }

    [Fact]
    public void OmittedPreambleReasonNamesWhatWasDropped()
    {
        string reason = SymbolPreamble.OmittedPreambleReason("DiagnosticConsoleViewModel", ["[GenViewModel]"]);
        Assert.Contains("DiagnosticConsoleViewModel", reason);
        Assert.Contains("[GenViewModel]", reason);
    }
}
