using WonderBuild.Hands.Host.Core;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Locator;
using WonderBuild.Hands.Host.Rpc;
using Range = WonderBuild.Hands.Host.Core.Range;
using LocateMutationPayload = WonderBuild.Hands.Host.Core.LocateMutationPayload;

namespace WonderBuild.Hands.Host.Tests.Core;

/// <summary>
/// Symbol trees entering the core are cut at <see cref="SymbolDepth.DefaultMax"/> levels (a deeper tree ended the core's
/// recursive walks in an uncatchable StackOverflowException), and CoreLocator refuses a missing required argument with the
/// locator's "Missing or invalid required parameter" instead of a NullReferenceException.
/// </summary>
public sealed class SymbolDepthTests
{
    private const int Deep = 100_000;

    private const string Code = "function handle() {\n    const oldVar = 1;\n    replaceMe();\n    keepThis();\n}";

    private static readonly CoreLocator Locator = new();

    private static readonly TextRange Whole = new(new TextPosition(0, 0), new TextPosition(4, 1));

    private static OpenDocument Doc(string text = Code) => new("/test.ts", text, 1, "typescript", false);

    private static LocateMutationPayload Payload(string? target = "handle") =>
        new("m", "/test.ts", "ReplaceBlock", TargetSymbol: target, Anchor: "const oldVar = 1;", ExpectedReplacement: "const newVar = 2;");

    /// <summary>"handle" with a chain of <paramref name="depth"/> - 1 nested symbols below it, built without recursion.</summary>
    private static List<DocumentSymbol> Chain(int depth)
    {
        IReadOnlyList<DocumentSymbol> children = [];
        for (int level = depth; level > 1; level--)
        {
            children = [new DocumentSymbol($"inner{level}", "", (int)SymbolKind.Function, Whole, Whole, children)];
        }
        return [new DocumentSymbol("handle", "", (int)SymbolKind.Function, Whole, Whole, children)];
    }

    private static int Depth(IReadOnlyList<SymbolNode> symbols)
    {
        int depth = 0;
        for (var level = symbols; level.Count > 0; level = level[0].Children ?? [])
        {
            depth++;
        }
        return depth;
    }

    [Fact]
    public void CapKeepsTheFirstLevelsAndLeavesAShallowTreeAsItIs()
    {
        var shallow = Chain(SymbolDepth.DefaultMax);
        Assert.Same(shallow, SymbolDepth.Cap(shallow));

        var capped = CoreLocator.Symbols(Chain(SymbolDepth.DefaultMax + 1));
        Assert.Equal(SymbolDepth.DefaultMax, Depth(capped));
        Assert.Equal(3, Depth(SymbolDepth.Cap(CoreLocator.Symbols(Chain(10)), max: 3)));
    }

    private static SymbolNode Node(string name, params SymbolNode[] children)
    {
        var range = new Range(0, 0, 0, 0);
        return new SymbolNode(name, SymbolKind.Function, range, range, children, "");
    }

    [Fact]
    public void CapRefusesAMaxBelowOneAndTakesOne()
    {
        var tree = new[] { Node("a", Node("b")) };
        var editorTree = Chain(2);

        Assert.Throws<ArgumentOutOfRangeException>(() => SymbolDepth.Cap(tree, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => SymbolDepth.Cap(tree, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => SymbolDepth.Cap(editorTree, 0));
        // At one level the top-level symbols stay and their children go.
        var capped = SymbolDepth.Cap(tree, 1);
        Assert.Equal("a", Assert.Single(capped).Name);
        Assert.Empty(capped[0].Children!);
        Assert.Empty(Assert.Single(SymbolDepth.Cap(editorTree, 1)).Children!);
    }

    [Fact]
    public void CapKeepsNullSymbolsAndSymbolsWithoutChildrenAsTheyAre()
    {
        var leafNull = new SymbolNode("n", SymbolKind.Function, new Range(0, 0, 0, 0), new Range(0, 0, 0, 0), null, "");
        var leafEmpty = Node("e");
        var deep = Node("d", Node("d2", Node("d3")));
        var tree = new SymbolNode[] { null!, leafNull, leafEmpty, deep }.ToList();

        var capped = SymbolDepth.Cap(tree, 2);

        Assert.NotSame(tree, capped);
        Assert.Null(capped[0]);
        Assert.Same(leafNull, capped[1]);
        Assert.Same(leafEmpty, capped[2]);
        Assert.Empty(capped[3].Children![0].Children!);
        // A null symbol alone, and one inside a symbol, do not stop the walk of a tree that is not too deep.
        var shallow = new SymbolNode[] { null!, Node("p", Node("c")) }.ToList();
        Assert.Same(shallow, SymbolDepth.Cap(shallow, 2));
    }

    [Fact]
    public void CapOfEditorSymbolsKeepsNullAndChildlessSymbolsAsTheyAre()
    {
        var childless = new DocumentSymbol("c", "", (int)SymbolKind.Function, Whole, Whole, null!);
        var empty = new DocumentSymbol("e", "", (int)SymbolKind.Function, Whole, Whole, []);
        var tree = new DocumentSymbol[] { null!, childless, empty, Chain(3)[0] }.ToList();

        var capped = SymbolDepth.Cap(tree, 2);

        Assert.Null(capped[0]);
        Assert.Same(childless, capped[1]);
        Assert.Same(empty, capped[2]);
        Assert.Empty(capped[3].Children![0].Children!);
        var shallow = new DocumentSymbol[] { null!, Chain(2)[0] }.ToList();
        Assert.Same(shallow, SymbolDepth.Cap(shallow, 2));
    }

    [Fact]
    public void LocateAndPlanReturnsOnADeepTree()
    {
        var result = Locator.LocateAndPlan(Doc(), Chain(Deep), Payload(), PlanMode.Arm);
        Assert.True(result.Plan.Ok);
    }

    [Fact]
    public void VerifyEditReturnsOnDeepTrees()
    {
        var plan = (EditPlan)Locator.LocateAndPlan(Doc(), Chain(3), Payload(), PlanMode.Arm).Plan;
        string after = Code.Replace("const oldVar = 1;", "const newVar = 2;", StringComparison.Ordinal);
        var result = Locator.VerifyEdit(plan, Payload(), "typescript", Code, Chain(Deep), after, Chain(Deep));
        Assert.NotNull(result);
    }

    [Fact]
    public void OutlineFileReturnsOnADeepTree()
    {
        var result = Locator.OutlineFile("/w/test.ts", Code, Chain(Deep));
        Assert.NotEmpty(result.Symbols);
    }

    [Fact]
    public void ConvertingADeepTreeReturns() => Assert.Equal(SymbolDepth.DefaultMax, Depth(CoreLocator.Symbols(Chain(Deep))));

    private static void AssertMissing(string method, string parameter, Action call)
    {
        var refused = Assert.Throws<RpcException>(call);
        Assert.Equal($"The locator could not answer {method}: Missing or invalid required parameter: '{parameter}'", refused.Message);
    }

    [Fact]
    public void MissingRequiredArgumentsAreRefusedAsTheLocatorRefusedThem()
    {
        var plan = (EditPlan)Locator.LocateAndPlan(Doc(), null, Payload(null), PlanMode.Arm).Plan;
        AssertMissing("locator/verifyEdit", "plan", () => Locator.VerifyEdit(null!, Payload(), "typescript", Code, null, Code, null));
        AssertMissing("locator/verifyEdit", "payload", () => Locator.VerifyEdit(plan, null!, "typescript", Code, null, Code, null));
        AssertMissing("locator/findAnchor", "document", () => Locator.FindAnchor(null!, "x"));
        AssertMissing("locator/locateAndPlan", "document", () => Locator.LocateAndPlan(null!, null, Payload(), PlanMode.Arm));
        AssertMissing("locator/locateAndPlan", "payload", () => Locator.LocateAndPlan(Doc(), null, null!, PlanMode.Arm));
        AssertMissing("locator/outlineFile", "filePath", () => Locator.OutlineFile(null!, Code, null));
        AssertMissing("locator/collapseFolders", "files' or 'counts", () => Locator.CollapseFolders(null!, null));
    }
}
