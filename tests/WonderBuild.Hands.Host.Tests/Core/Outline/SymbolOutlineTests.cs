using WonderBuild.Hands.Host.Core.Outline;
using WonderBuild.Hands.Host.Editor;

namespace WonderBuild.Hands.Host.Tests.Core.Outline;

/// <summary>The prompt-facing outline (symbolOutline.test.ts and outlineHeaderParsing.test.ts in WonderBuild.Hands).</summary>
public sealed class SymbolOutlineTests
{
    private static readonly string[] KindNumbers =
    {
        "File", "Module", "Namespace", "Package", "Class", "Method", "Property", "Field", "Constructor", "Enum", "Interface",
        "Function", "Variable", "Constant", "String", "Number", "Boolean", "Array", "Object", "Key", "Null", "EnumMember",
        "Struct", "Event", "Operator", "TypeParameter",
    };

    internal static DocumentSymbol Sym(string name, string kind, int line, DocumentSymbol[]? children = null, int? endLine = null, int? selectionLine = null, string detail = "") =>
        new(name, detail, Array.IndexOf(KindNumbers, kind),
            new TextRange(new TextPosition(line, 0), new TextPosition(endLine ?? line, 0)),
            new TextRange(new TextPosition(selectionLine ?? line, 0), new TextPosition(selectionLine ?? line, 0)),
            children ?? Array.Empty<DocumentSymbol>());

    [Fact]
    public void DropsLocalVariablesInsideFunctionsButKeepsTopLevelVariablesAndHoistsNamespaces()
    {
        var symbols = new[]
        {
            Sym("logger", "Variable", 1),
            Sym("run", "Function", 3, new[] { Sym("tmp", "Variable", 4), Sym("LIMIT", "Constant", 5) }, 9),
            Sym("My.Ns", "Namespace", 10, new[] { Sym("Foo", "Class", 11) }, 20),
        };

        var outline = SymbolOutline.BuildOutline(symbols, null);

        Assert.Equal(new[] { "variable:logger", "function:run", "class:Foo" }, outline.Select(o => $"{o.Kind}:{o.Name}"));
        Assert.Null(outline[1].Children);
    }

    [Fact]
    public void DropsPlainPrivateFieldsButMapsAttributedFieldsToGeneratedProperties()
    {
        var lines = new[]
        {
            "class A {",
            "  private int _plain;",
            "  [ObservableProperty]",
            "  private int _count;",
            "  [ObservableProperty] private string _title;",
            "  private int _unattributed;",
            "}",
        };
        var outline = SymbolOutline.BuildOutline(new[]
        {
            Sym("A", "Class", 0, new[]
            {
                Sym("_plain : int", "Field", 1),
                Sym("_count : int", "Field", 3),
                Sym("_title : string", "Field", 4),
                Sym("_unattributed : int", "Field", 5),
            }, 6),
        }, lines);

        Assert.Equal(new[] { "property:Count : int", "property:Title : string" }, outline[0].Children!.Select(c => $"{c.Kind}:{c.Name}"));
    }

    [Fact]
    public void MergesGetterSetterPairsIntoOneProperty()
    {
        var outline = SymbolOutline.BuildOutline(
            new[] { Sym("C", "Class", 0, new[] { Sym("(get) value", "Property", 1, null, 2), Sym("(set) value", "Property", 3, null, 4) }, 5) },
            null);

        var property = Assert.Single(outline[0].Children!);
        Assert.Equal("value", property.Name);
        Assert.Equal(5, property.EndLine);
    }

    [Fact]
    public void ExtractsBaseClassAndImplementedInterfacesFromSingleAndMultiLineDeclarations()
    {
        var singleLine = new[] { "public sealed class TaskTabViewModel : ViewModelBase, IDisposable", "{", "}" };
        var outlineSingle = SymbolOutline.BuildOutline(new[] { Sym("TaskTabViewModel", "Class", 0, null, 2) }, singleLine);
        Assert.Equal("TaskTabViewModel : ViewModelBase, IDisposable", outlineSingle[0].Name);

        var multiLine = new[] { "public class WpfAudioPlayer :", "    IAudioPlayer,", "    INarratorProvider", "{", "}" };
        var outlineMulti = SymbolOutline.BuildOutline(new[] { Sym("WpfAudioPlayer", "Class", 0, null, 4) }, multiLine);
        Assert.Equal("WpfAudioPlayer : IAudioPlayer, INarratorProvider", outlineMulti[0].Name);
    }

    [Fact]
    public void TreatsOnlyARecordKeywordRightBeforeTheTypeNameAsARecordDeclaration()
    {
        Assert.True(SymbolOutline.IsRecordDeclaration("public sealed record RunSegment(", "RunSegment"));
        Assert.True(SymbolOutline.IsRecordDeclaration("public record struct Point(int X, int Y);", "Point"));
        Assert.True(SymbolOutline.IsRecordDeclaration("internal record class Box<T>(T Value)", "Box<T>"));
        Assert.False(SymbolOutline.IsRecordDeclaration("public class Ledger // keeps a record of entries", "Ledger"));
        Assert.False(SymbolOutline.IsRecordDeclaration("public class Archive(Record record) /* record */", "Archive"));
        Assert.False(SymbolOutline.IsRecordDeclaration("public class RecordStore", "RecordStore"));
    }

    [Fact]
    public void ExtractsPositionalCSharpRecordParametersAsProperties()
    {
        var recordLines = new[]
        {
            "public sealed record RunSegment(",
            "    string R0_BaseContext,",
            "    string? R1_ReboundContext = null,",
            "    IReadOnlyList<string>? HydratedFiles = null",
            ");",
        };
        var outline = SymbolOutline.BuildOutline(new[] { Sym("RunSegment", "Class", 0, null, 4) }, recordLines);
        Assert.Equal("record", outline[0].Kind);
        Assert.Equal(new[]
        {
            "property:R0_BaseContext : string",
            "property:R1_ReboundContext : string?",
            "property:HydratedFiles : IReadOnlyList<string>?",
        }, outline[0].Children!.Select(c => $"{c.Kind}:{c.Name}"));
    }

    [Fact]
    public void CapturesOptionalSignatureFromDetailOrCallableHeaderWithoutChangingPromptFacingName()
    {
        var tsLines = new[]
        {
            "export async function validateToken(token: string, offline: boolean): Promise<boolean> {",
            "  return true;",
            "}",
        };
        var bareFn = Sym("validateToken", "Function", 0, null, 2);
        var withDetail = Sym("otherFn", "Function", 0, null, 2, detail: "(x: number) => void");

        var output = SymbolOutline.BuildOutline(new[] { bareFn, withDetail }, tsLines);
        Assert.Equal("validateToken", output[0].Name);
        Assert.Equal("export async function validateToken(token: string, offline: boolean): Promise<boolean>", output[0].Signature);
        Assert.Equal("otherFn", output[1].Name);
        Assert.Equal("(x: number) => void", output[1].Signature);
    }

    [Fact]
    public void DerivesGeneratedPropertyNamesAndDetectsUnderscoreFieldsRecursively()
    {
        Assert.Equal("Count : int", SymbolOutline.ToGeneratedPropertyName("_count : int"));
        Assert.Equal("X", SymbolOutline.ToGeneratedPropertyName("__x"));

        Assert.True(SymbolOutline.ContainsPrivateField(new[] { Sym("A", "Class", 0, new[] { Sym("_x", "Field", 1) }) }));
        Assert.False(SymbolOutline.ContainsPrivateField(new[] { Sym("A", "Class", 0, new[] { Sym("X", "Field", 1) }) }));
    }

    private static readonly string[] TestLines =
    {
        "class FooTests {",
        "  private readonly Fake _fake = new();",
        "  [Fact]",
        "  public void Works() {}",
        "  private static Helper Make() => null;",
        "  [Theory]",
        "  [InlineData(1)]",
        "  public void Theorem(int a) {}",
        "  class Stub {}",
        "}",
    };

    private static DocumentSymbol[] TestTree() => new[]
    {
        Sym("FooTests", "Class", 0, new[]
        {
            Sym("_fake : Fake", "Field", 1),
            Sym("Works()", "Method", 3, null, 3, 3),
            Sym("Make()", "Method", 4, null, 4, 4),
            Sym("Theorem(int a)", "Method", 7, null, 7, 7),
            Sym("Stub", "Class", 8),
        }, 9),
    };

    [Fact]
    public void DetectsTestSourcesAndFiltersOutlineToTopLevelAttributedTestMethods()
    {
        Assert.True(SymbolOutline.IsTestSource(TestLines));
        Assert.False(SymbolOutline.IsTestSource(new[] { "class A {}" }));

        var cls = SymbolOutline.BuildTestOutline(TestTree(), TestLines)[0];
        Assert.Equal("FooTests", cls.Name);
        Assert.Equal(new[] { "Works()", "Theorem(int a)" }, cls.Children!.Select(c => c.Name));

        // Classes without test methods are omitted
        Assert.Empty(SymbolOutline.BuildTestOutline(new[] { Sym("Helper", "Class", 0, new[] { Sym("Make()", "Method", 1) }) }, TestLines));
    }

    // outlineHeaderParsing.test.ts

    /// <summary>A class or record symbol declared on line 0.</summary>
    private static DocumentSymbol Declared(string name, int endLine = 0) => Sym(name, "Class", 0, null, endLine, 0);

    [Fact]
    public void DoesNotReadAColonInsideACommentAsABaseList()
    {
        string? bases = SymbolOutline.ExtractInheritance(Declared("Ledger"), new[] { "public class Ledger // Note: keeps entries", "{", "}" });
        Assert.True(string.IsNullOrEmpty(bases), $"expected no base list, got \"{bases}\"");
    }

    [Fact]
    public void ReadsTheBaseListWhenAnAttributeWithANamedArgumentPrecedesTheTypeOnTheSameLine()
    {
        string bases = SymbolOutline.ExtractInheritance(Declared("Box"), new[] { "[Display(Name: \"box\")] public class Box<T> : Base<T>, IThing", "{", "}" }) ?? "";
        Assert.Contains("Base<T>", bases);
        Assert.Contains("IThing", bases);
    }

    [Fact]
    public void ReadsEveryRecordParameterWhenAParameterLineHoldsATupleType()
    {
        var lines = new[] { "public record Item(", "    (int X, int Y) Pos,", "    string Name);" };
        var names = SymbolOutline.ExtractRecordParameters(Declared("Item", 2), lines).Select(p => p.Name).ToList();
        Assert.Contains(names, n => n.Contains("Pos"));
        Assert.Contains(names, n => n.Contains("Name"));
    }

    // locator/outlineFile

    [Fact]
    public void OutlinesMarkupFromItsTextAndCodeFromItsSymbols()
    {
        var markup = SymbolOutline.OutlineFile("Views/Main.xaml", "<Window x:Class=\"App.Main\"></Window>", null);
        Assert.Equal(MarkupFormat.Xaml, markup.Markup);
        Assert.Equal("Window : App.Main", Assert.Single(markup.Symbols).Name);

        var none = SymbolOutline.OutlineFile("src/A.cs", "class A {}", Array.Empty<DocumentSymbol>());
        Assert.Null(none.Markup);
        Assert.Empty(none.Symbols);

        var tests = SymbolOutline.OutlineFile("src/FooTests.cs", string.Join("\r\n", TestLines), TestTree());
        Assert.Equal(new[] { "Works()", "Theorem(int a)" }, Assert.Single(tests.Symbols).Children!.Select(c => c.Name));

        // Only C# sources are read for attributes: elsewhere a '_' field is dropped.
        var ts = SymbolOutline.OutlineFile("src/a.ts", "class A {\n  [x]\n  _y = 1;\n}", new[] { Sym("A", "Class", 0, new[] { Sym("_y", "Field", 2, null, 2, 2) }, 3) });
        Assert.Null(Assert.Single(ts.Symbols).Children);
    }
}
