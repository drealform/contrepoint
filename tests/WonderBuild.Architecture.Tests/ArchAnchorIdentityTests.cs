using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Architecture.Tests;

/// <summary>Anchor identity (exact overload vs overload group) and host-independent signature hashing.</summary>
public sealed class ArchAnchorIdentityTests
{
    private const string FilePath = "src/Core/Worker.cs";

    // Run(string) at 3..6, Run(int) at 7..10.
    private const string TwoOverloadsText =
        "class Worker\n" +
        "{\n" +
        "    public void Run(string name)\n" +
        "    {\n" +
        "        Log(name);\n" +
        "    }\n" +
        "    public void Run(int count)\n" +
        "    {\n" +
        "        Loop(count);\n" +
        "    }\n" +
        "}\n";

    private static FileSymbolOutline Outline(params OutlineSymbol[] members) =>
        new(FilePath, new[] { new OutlineSymbol("Worker", "class", 1, 100, members) });

    private static ArchStalenessEvaluator Evaluator() => new();

    private static WorkspaceArchitectureRecord Arch(params ArchAnchor[] anchors)
    {
        var steps = anchors
            .Select((a, i) => new ArchStepNode($"step:{i}", "sub:core", $"Step {i}", "Does work", ArchStepKind.Step, new[] { a }))
            .ToList();
        var level1 = new ArchLevel1Graph("sub:core", steps, Array.Empty<ArchStepEdge>(), MappedFiles: new[] { FilePath });
        return new WorkspaceArchitectureRecord(
            "ws-1", null,
            new[] { new ArchSubsystemNode("sub:core", "Core", "Core", new[] { "src/Core/**" }, "src/Core", Level1Graph: level1) },
            Array.Empty<ArchSubsystemEdge>());
    }

    private static ArchAnchor Stamp(FileSymbolOutline outline, string symbolPath, string text)
    {
        var matched = ArchSymbolUtilities.ResolveAnchorSymbols(outline, symbolPath);
        Assert.NotEmpty(matched);
        return new ArchAnchor(
            FilePath, symbolPath, matched[0].Kind,
            ArchSymbolUtilities.ComputeAnchorSignatureHash(outline, matched, text),
            matched.Min(s => s.StartLine), matched.Max(s => s.EndLine),
            BodyHash: ArchSymbolUtilities.ComputeAnchorBodyHash(text, matched),
            HashVersion: ArchSymbolUtilities.CurrentHashVersion);
    }

    private static async Task<ArchAnchorStalenessResult> EvaluateAsync(ArchAnchor anchor, FileSymbolOutline outline, string text)
    {
        var report = await Evaluator().EvaluateAsync(
            true, Arch(anchor), new WorkspaceSymbolMapPayload(new[] { outline }),
            includeLiveExactIpc: false, fileTextProvider: _ => text);
        return Assert.Single(report.SubsystemResults["sub:core"].StepResults["step:0"].Anchors);
    }

    [Fact]
    public void ExactOverloadMatch_BeatsEarlierBareNameMatch()
    {
        var runString = new OutlineSymbol("Run(string)", "method", 3, 6);
        var runInt = new OutlineSymbol("Run(int) : void", "method", 7, 10);
        var outline = Outline(runString, runInt);

        Assert.Same(runInt, ArchSymbolUtilities.FindSymbol(outline, "Worker.Run(int)"));
        Assert.Same(runInt, Assert.Single(ArchSymbolUtilities.ResolveAnchorSymbols(outline, "Worker.Run( int )")));

        // A bare path over two overloads is the overload group, in declaration order.
        Assert.Equal(new[] { runString, runInt }, ArchSymbolUtilities.ResolveAnchorSymbols(outline, "Worker.Run"));
        Assert.Same(runString, ArchSymbolUtilities.FindSymbol(outline, "Worker.Run"));

        // A path with parameters that no longer matches exactly falls back to the group (Drifted, not Broken).
        Assert.Equal(2, ArchSymbolUtilities.ResolveAnchorSymbols(outline, "Worker.Run(long)").Count);

        // Dots inside a parameter list do not split the path.
        var qualified = new OutlineSymbol("Run(System.String)", "method", 3, 6);
        Assert.Same(qualified, ArchSymbolUtilities.FindSymbol(Outline(runInt, qualified), "Worker.Run(System.String)"));
    }

    [Fact]
    public async Task AddingOverloadBeforeExactPathAnchor_DoesNotDriftIt()
    {
        const string initialText =
            "class Worker\n" +
            "{\n" +
            "    public void Run(int count)\n" +
            "    {\n" +
            "        Loop(count);\n" +
            "    }\n" +
            "}\n";
        var initialOutline = Outline(new OutlineSymbol("Run(int)", "method", 3, 6));
        var anchor = Stamp(initialOutline, "Worker.Run(int)", initialText);

        var updatedOutline = Outline(new OutlineSymbol("Run(string)", "method", 3, 6), new OutlineSymbol("Run(int)", "method", 7, 10));
        var result = await EvaluateAsync(anchor, updatedOutline, TwoOverloadsText);

        Assert.Equal(ArchNodeStaleness.Clean, result.Staleness);
        Assert.Null(result.RebaselinedAnchor);
    }

    [Theory]
    [InlineData("public void Run(string name)", "public void Run(string name, bool force)")]
    [InlineData("public void Run(int count)", "public void Run(long count)")]
    public async Task BarePathOverTwoOverloads_DriftsWhenEitherOverloadSignatureChanges(string before, string after)
    {
        var outline = Outline(new OutlineSymbol("Run", "method", 3, 6), new OutlineSymbol("Run", "method", 7, 10));
        var anchor = Stamp(outline, "Worker.Run", TwoOverloadsText);

        var unchanged = await EvaluateAsync(anchor, outline, TwoOverloadsText);
        Assert.Equal(ArchNodeStaleness.Clean, unchanged.Staleness);

        var drifted = await EvaluateAsync(anchor, outline, TwoOverloadsText.Replace(before, after));
        Assert.Equal(ArchNodeStaleness.Drifted, drifted.Staleness);
    }

    [Fact]
    public async Task BarePathOverTwoOverloads_IsEditedWhenEitherBodyChanges()
    {
        var outline = Outline(new OutlineSymbol("Run", "method", 3, 6), new OutlineSymbol("Run", "method", 7, 10));
        var anchor = Stamp(outline, "Worker.Run", TwoOverloadsText);

        var result = await EvaluateAsync(anchor, outline, TwoOverloadsText.Replace("Loop(count);", "Loop(count + 1);"));
        Assert.Equal(ArchNodeStaleness.Edited, result.Staleness);
    }

    [Fact]
    public void SameFileText_HashesIdentically_WhateverTheHostSignatureAndName()
    {
        const string text =
            "class Worker\n" +
            "{\n" +
            "    /// <summary>Runs.</summary>\n" +
            "    [Obsolete(\"use RunAsync; or not\")]\n" +
            "    public void Run(int count,\n" +
            "                    [NotNull] string name) // trailing\n" +
            "    {\n" +
            "        Loop(count);\n" +
            "    }\n" +
            "}\n";

        // VS Code: LSP detail; Visual Studio: empty detail with a "Name(types) : return" name; span from the attribute.
        var vsCode = Outline(new OutlineSymbol("Run(int, string)", "method", 4, 9, Signature: "void Worker.Run(int count, string name)"));
        var headerText = Outline(new OutlineSymbol("Run(int, string)", "method", 5, 9, Signature: "public void Run(int count, [NotNull] string name)"));
        var visualStudio = Outline(new OutlineSymbol("Run(int, string) : void", "method", 4, 9, Signature: ""));
        var docCommentStart = Outline(new OutlineSymbol("Run", "method", 3, 9));

        string expected = ArchSymbolUtilities.ComputeSignatureHash(vsCode, vsCode.Symbols[0].Children![0], text);
        Assert.Equal(expected, ArchSymbolUtilities.ComputeSignatureHash(headerText, headerText.Symbols[0].Children![0], text));
        Assert.Equal(expected, ArchSymbolUtilities.ComputeSignatureHash(visualStudio, visualStudio.Symbols[0].Children![0], text));
        Assert.Equal(expected, ArchSymbolUtilities.ComputeSignatureHash(docCommentStart, docCommentStart.Symbols[0].Children![0], text));

        // The whole-type hash (members included) is host-independent too.
        Assert.Equal(
            ArchSymbolUtilities.ComputeSignatureHash(vsCode, vsCode.Symbols[0], text),
            ArchSymbolUtilities.ComputeSignatureHash(visualStudio, visualStudio.Symbols[0], text));

        var lines = text.Split('\n');
        // Attributes inside a parameter list are part of the signature; the one before the declaration is not.
        Assert.Equal("public void Run(int count, [NotNull] string name)", ArchSymbolUtilities.ExtractDeclarationHeader(lines, 4, 9));

        // Without text the hash falls back to kind + name and never reads Signature.
        var noTextA = new OutlineSymbol("Run", "method", 5, 9, Signature: "void Run(int)");
        var noTextB = new OutlineSymbol("Run", "method", 5, 9, Signature: null);
        Assert.Equal(
            ArchSymbolUtilities.ComputeSignatureHash(Outline(noTextA), noTextA),
            ArchSymbolUtilities.ComputeSignatureHash(Outline(noTextB), noTextB));
    }

    [Fact]
    public void ExtractDeclarationHeader_StopsAtBodyExpressionOrSemicolon()
    {
        string[] lines =
        {
            "public int Count => _items.Count;",
            "public string Name { get; set; }",
            "private readonly int _x = 5;",
            "def run(self, count):",
            "    return count",
            "public Worker(int x)",
            "    : base(x)",
            "{"
        };

        Assert.Equal("public int Count", ArchSymbolUtilities.ExtractDeclarationHeader(lines, 1, 1));
        Assert.Equal("public string Name", ArchSymbolUtilities.ExtractDeclarationHeader(lines, 2, 2));
        Assert.Equal("private readonly int _x = 5", ArchSymbolUtilities.ExtractDeclarationHeader(lines, 3, 3));
        Assert.Equal("def run(self, count):", ArchSymbolUtilities.ExtractDeclarationHeader(lines, 4, 5));
        Assert.Equal("public Worker(int x) : base(x)", ArchSymbolUtilities.ExtractDeclarationHeader(lines, 6, 8));
        Assert.Null(ArchSymbolUtilities.ExtractDeclarationHeader(lines, 99, 99));
    }

    [Fact]
    public async Task LegacyHashVersionAnchor_IsRebaselinedSilently()
    {
        var outline = Outline(new OutlineSymbol("Run", "method", 3, 6), new OutlineSymbol("Run", "method", 7, 10));
        var current = Stamp(outline, "Worker.Run", TwoOverloadsText);

        // Persisted before versioning: hashed from the host Signature, body of the first overload only.
        var legacy = new ArchAnchor(
            FilePath, "Worker.Run", "method", "OLD-SIGNATURE-HASH", 3, 6,
            BodyHash: ArchSymbolUtilities.ComputeSymbolBodyHash(TwoOverloadsText, 3, 6));
        Assert.Equal(0, legacy.HashVersion);

        var result = await EvaluateAsync(legacy, outline, TwoOverloadsText);

        Assert.Equal(ArchNodeStaleness.Clean, result.Staleness);
        var rebaselined = Assert.IsType<ArchAnchor>(result.RebaselinedAnchor);
        Assert.Equal(ArchSymbolUtilities.CurrentHashVersion, rebaselined.HashVersion);
        Assert.Equal(current.SignatureHash, rebaselined.SignatureHash);
        Assert.Equal(current.BodyHash, rebaselined.BodyHash);
        Assert.Equal((3, 10), (rebaselined.LastKnownStartLine, rebaselined.LastKnownEndLine));

        // Once kept, the re-baselined anchor evaluates Clean under the current rules with nothing more to re-baseline.
        var next = await EvaluateAsync(rebaselined, outline, TwoOverloadsText);
        Assert.Equal(ArchNodeStaleness.Clean, next.Staleness);
        Assert.Null(next.RebaselinedAnchor);
    }

    [Fact]
    public async Task ArchAnchorRebaseline_StoresRebaselinedAnchorsOnce_AndNeverOverwritesCurrentOnes()
    {
        var outline = Outline(new OutlineSymbol("Run", "method", 3, 6), new OutlineSymbol("Run", "method", 7, 10));
        var legacy = new ArchAnchor(FilePath, "Worker.Run", "method", "OLD-SIGNATURE-HASH", 3, 6,
            BodyHash: ArchSymbolUtilities.ComputeSymbolBodyHash(TwoOverloadsText, 3, 6));
        var record = Arch(legacy);
        var map = new WorkspaceSymbolMapPayload(new[] { outline });

        var report = await Evaluator().EvaluateAsync(true, record, map, includeLiveExactIpc: false, fileTextProvider: _ => TwoOverloadsText);
        var updated = ArchAnchorRebaseline.Apply(record, report);

        var stored = Assert.Single(updated.Subsystems.Single(s => s.Id == "sub:core").Level1Graph!.Steps.Single().SafeAnchors);
        Assert.Equal(ArchSymbolUtilities.CurrentHashVersion, stored.HashVersion);

        // A second pass has nothing left to store and returns the same record instance (no save).
        var report2 = await Evaluator().EvaluateAsync(true, updated, map, includeLiveExactIpc: false, fileTextProvider: _ => TwoOverloadsText);
        Assert.Same(updated, ArchAnchorRebaseline.Apply(updated, report2));

        // A stale report never replaces an anchor that is already current.
        Assert.Same(updated, ArchAnchorRebaseline.Apply(updated, report));
    }

    [Fact]
    public async Task LegacySingleSymbolAnchor_StillReportsRealBodyEdits()
    {
        var outline = Outline(new OutlineSymbol("Run(string)", "method", 3, 6), new OutlineSymbol("Run(int)", "method", 7, 10));
        var legacy = new ArchAnchor(
            FilePath, "Worker.Run(int)", "method", "OLD-SIGNATURE-HASH", 7, 10,
            BodyHash: ArchSymbolUtilities.ComputeSymbolBodyHash(TwoOverloadsText, 7, 10));

        var result = await EvaluateAsync(legacy, outline, TwoOverloadsText.Replace("Loop(count);", "Loop(count * 2);"));

        Assert.Equal(ArchNodeStaleness.Edited, result.Staleness);
        Assert.NotNull(result.RebaselinedAnchor);
        Assert.Equal(legacy.BodyHash, result.RebaselinedAnchor!.BodyHash);
    }

    [Theory]
    [InlineData("Repository<T>", "Repository")]
    [InlineData("Repo<T>.Find", "Repo.Find")]
    [InlineData("Repo<T>.Find(int id)", "Repo.Find")]
    [InlineData("Cache<TKey, TValue>.Get<TOut>(TKey key)", "Cache.Get")]
    [InlineData("Map<string, List<int>>", "Map")]
    [InlineData("Engine : IDto", "Engine")]
    [InlineData("record Foo", "Foo")]
    [InlineData("Run(IDto dto)", "Run")]
    [InlineData("operator <", "operator")]
    public void StripSignatureParameters_KeepsTheSymbolPath(string symbol, string expected) =>
        Assert.Equal(expected, ArchSymbolUtilities.StripSignatureParameters(symbol));

    [Fact]
    public void GenericClassMethodChange_ResolvesToThatMethodsStepOnly()
    {
        const string file = "src/Core/Repo.cs";
        var flow = new ArchLevel1Graph("sub:core", new[]
        {
            new ArchStepNode("step:find", "sub:core", "Find", "b", Anchors: new[] { new ArchAnchor(file, "Repo<T>.Find", "method", "h") }),
            new ArchStepNode("step:save", "sub:core", "Save", "b", Anchors: new[] { new ArchAnchor(file, "Repo<T>.Save", "method", "h") })
        }, Array.Empty<ArchStepEdge>());
        var arch = new WorkspaceArchitectureRecord("ws", null, new[]
        {
            new ArchSubsystemNode("sub:core", "Core", "s", new[] { "src/Core/**" }, "src/Core", Level1Graph: flow)
        }, Array.Empty<ArchSubsystemEdge>());

        var chip = Assert.Single(new ReverseAnchorIndex(arch).ResolveChipsForFile(file, "Repo<T>.Save(T item)"));

        Assert.Equal("step:save", chip.StepId);
        Assert.False(chip.IsFileLevel);
    }
}
