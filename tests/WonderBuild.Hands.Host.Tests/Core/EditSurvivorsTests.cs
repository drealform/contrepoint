using System.Text.RegularExpressions;
using WonderBuild.Hands.Host.Core;
using WonderBuild.Hands.Host.Core.Locator;
using Range = WonderBuild.Hands.Host.Core.Range;

namespace WonderBuild.Hands.Host.Tests.Core;

/// <summary>
/// Edit-area entry points the oracle fixtures cannot reach: functions that were not on the locator's wire (the direct-apply
/// reasons, the log line, FlattenDocumentSymbols, ComputeAdditionInsertPosition with its own arguments,
/// PlanEdit with a resolution given here) or answers the wire flattens (a plan without warnings, a refusal's Ok). The
/// expected values are the TypeScript core's: its modules, compiled by tsc, were called in Node with the same arguments
/// before the core was removed, and their answers copied here.
/// </summary>
[Collection(CoreLoggerCollection.Name)] // swaps Logger.Sink
public sealed class EditSurvivorsTests
{
    // --- applyReasons.ts isDirectApplyReason ---

    [Theory]
    [InlineData("Applied directly", true)]
    [InlineData("File created and saved directly", true)]
    [InlineData("File deleted directly", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("applied directly", false)]
    [InlineData("Applied directly ", false)]
    [InlineData("Saved", false)]
    public void OnlyTheThreeDirectApplyReasonsAreDirect(string? reason, bool expected) =>
        Assert.Equal(expected, ApplyReasons.IsDirectApplyReason(reason));

    // --- logger.ts: "[HH:mm:ss.fff] [LEVEL] [scope] message" ---

    [Fact]
    public void ALogLineNamesItsLevelAndScope()
    {
        const string scope = "EditSurvivorsTests.log";
        var lines = new List<string>();
        var previous = Logger.Sink;
        Logger.Sink = line =>
        {
            lock (lines) lines.Add(line);
        };
        try
        {
            Logger.Info(scope, "message");
            Logger.Warn(scope, "message");
            Logger.Error(scope, "message");
        }
        finally
        {
            Logger.Sink = previous;
        }
        List<string> ours;
        lock (lines) ours = lines.Where(l => l.Contains($"[{scope}]", StringComparison.Ordinal)).ToList(); // other tests log too
        Assert.Equal(3, ours.Count);
        string[] levels = ["INFO", "WARN", "ERROR"];
        for (int i = 0; i < 3; i++)
        {
            Assert.Matches(new Regex($@"^\[\d\d:\d\d:\d\d\.\d\d\d\] \[{levels[i]}\] \[{Regex.Escape(scope)}\] message$"), ours[i]);
        }
    }

    // --- astVerifier.ts flattenDocumentSymbols ---

    private static readonly Range Zero = new(0, 0, 0, 1);

    private static SymbolNode Sym(string name, SymbolKind kind, params SymbolNode[] children) => new(name, kind, Zero, Zero, children, "");

    [Fact]
    public void FlattenKeysChildrenUnderTheirParentAndMarksOnlyTheTopLevel()
    {
        var flat = AstVerifier.FlattenDocumentSymbols([
            Sym("A", SymbolKind.Class, Sym("M()", SymbolKind.Method, Sym("local", SymbolKind.Variable))),
            Sym("B", SymbolKind.Class),
            Sym(" ", SymbolKind.Class, Sym("c", SymbolKind.Field)),
        ]);
        Assert.Equal(
        [
            new FlattenedSymbolEntry("a", "A", "", "a", SymbolKind.Class, true),
            new FlattenedSymbolEntry("m", "M()", "a", "a.m", SymbolKind.Method, false),
            new FlattenedSymbolEntry("local", "local", "a.m", "a.m.local", SymbolKind.Variable, false),
            new FlattenedSymbolEntry("b", "B", "", "b", SymbolKind.Class, true),
            new FlattenedSymbolEntry("", " ", "", "", SymbolKind.Class, true),
            new FlattenedSymbolEntry("c", "c", "", "c", SymbolKind.Field, false),
        ], flat);
    }

    // --- editPlan.ts planEdit, with a resolution given here ---

    private static readonly string Source = string.Join('\n', "class A {", "    void Keep() { }", "    void Drop() { }", "}");

    private static TextSnapshot Doc() => new(Source, "/A.cs", "csharp");

    private static TargetRangeResolution Located(bool degraded) => new()
    {
        Range = new Range(2, 4, 2, 19),
        Source = degraded ? ResolutionSource.SignatureOnly : ResolutionSource.Ast,
        IsDegradedSignatureOnly = degraded,
    };

    private static LocateMutationPayload Payload(string action, string? targetSymbol, string? anchor, string? expectedReplacement) =>
        new("m1", "/A.cs", action, targetSymbol, anchor, expectedReplacement);

    [Fact]
    public void APlanWithoutAdjustmentsHasNoWarnings()
    {
        // The core leaves warnings out (not an empty list); the wire cannot tell the two apart.
        var plan = Assert.IsType<EditPlan>(EditPlan.PlanEdit(Doc(), Payload("ReplaceBlock", null, "void Drop() { }", "void Drop() { Log(); }"), Located(false), PlanMode.Direct));
        Assert.True(plan.Ok);
        Assert.Equal("    void Drop() { Log(); }", plan.Text);
        Assert.Null(plan.Warnings);
        Assert.Null(plan.NextBaselineText);
    }

    [Theory]
    [InlineData("Drop", "Cannot direct-apply 'Drop': AST is degraded and symbol bounds could not be verified.")]
    [InlineData(null, "Cannot direct-apply 'null': AST is degraded and symbol bounds could not be verified.")]
    public void DirectApplyNamesTheTargetItRefusesOnADegradedLocation(string? targetSymbol, string reason)
    {
        var refusal = Assert.IsType<EditPlanRefusal>(EditPlan.PlanEdit(Doc(), Payload("ReplaceSymbol", targetSymbol, "void Drop() { }", "void Drop() { }"), Located(true), PlanMode.Direct));
        Assert.False(refusal.Ok);
        Assert.Equal(RefusalStage.Locator, refusal.Stage);
        Assert.Equal(reason, refusal.Reason);
        Assert.Null(refusal.RevealRange);
    }

    // --- editPlan.ts computeAdditionInsertPosition: the kind of the document symbol decides, the resolution's only without one ---

    private static readonly TextSnapshot Attributed = new(string.Join('\n', "[Attr]", "public class A", "{", "    int x;", "}"), "/A.cs", "csharp");

    private static SymbolNode Declared(SymbolKind kind) => new("A", kind, new Range(1, 0, 4, 1), new Range(1, 13, 1, 14), [], "");

    [Theory]
    [InlineData(SymbolKind.Namespace, SymbolKind.Class, 0)] // a type's header: before it, above its attribute
    [InlineData(SymbolKind.Class, SymbolKind.Namespace, 1)] // a namespace's header: at the anchor
    public void AnAnchorOnAContainerHeaderGoesByTheDocumentSymbolsKind(SymbolKind resolvedKind, SymbolKind documentKind, int insertLine)
    {
        var pos = EditPlan.ComputeAdditionInsertPosition(Attributed, new Range(1, 0, 1, 14), true, resolvedKind, Declared(documentKind));
        Assert.Equal(new AdditionInsertPosition(insertLine, 1, false), pos);
    }
}
