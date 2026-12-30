using WonderBuild.Core.Ipc;

namespace WonderBuild.Core.Tests.Pipelines;

public sealed class ChangeSetSoftValidatorTests
{
    private static readonly IReadOnlyDictionary<string, string> NoFiles = new Dictionary<string, string>();
    private static readonly IReadOnlyDictionary<string, string> NoSnippets = new Dictionary<string, string>();

    private static TargetChangeItem MakeTarget(
        string id = "t1",
        string path = "src/App.cs",
        string anchor = "Margin=\"16,12\"",
        MutationAction action = MutationAction.ReplaceBlock,
        IReadOnlyList<string>? consumes = null,
        IReadOnlyList<string>? provides = null,
        string symbol = "Foo") => new(
        Id: id,
        FilePath: path,
        Description: "test",
        TargetSymbol: symbol,
        Action: action,
        SearchAnchor: anchor,
        Consumes: consumes,
        Provides: provides);

    [Theory]
    [InlineData("unique anchor", "Margin=\"16,12\"", MutationAction.ReplaceBlock, "src/App.cs", "var a = 1;\nMargin=\"16,12\"\nvar b = 2;")]
    [InlineData("multi-line LF anchor against CRLF file", "if (x)\n{\n    y();\n}", MutationAction.ReplaceBlock, "src/App.cs", "var a = 1;\r\nif (x)\r\n{\r\n    y();\r\n}\r\nvar b = 2;")]
    [InlineData("CreateFile skips the check", "Margin=\"16,12\"", MutationAction.CreateFile, "src/New.cs", "x")]
    [InlineData("DeleteFile skips the check", "Margin=\"16,12\"", MutationAction.DeleteFile, "src/New.cs", "x")]
    [InlineData("empty anchor skips the check", "", MutationAction.ReplaceBlock, "src/New.cs", "x")]
    [InlineData("missing file content", "Margin=\"16,12\"", MutationAction.ReplaceBlock, null, null)]
    public void EvaluateAnchorWarning_ReturnsNull(string caseName, string anchor, MutationAction action, string? contentPath, string? content)
    {
        _ = caseName;
        IReadOnlyDictionary<string, string> contents = contentPath is null || content is null
            ? NoFiles
            : new Dictionary<string, string> { [contentPath] = content };

        Assert.Null(ChangeSetSoftValidator.EvaluateAnchorWarning(MakeTarget(anchor: anchor, action: action), contents));
    }

    [Theory]
    [InlineData(0, "anchor not found in current file content")]
    [InlineData(3, "anchor matches 3 locations in file")]
    public void EvaluateAnchorWarning_NonUniqueAnchor_ReturnsWarning(int occurrences, string expected)
    {
        var content = occurrences == 0
            ? "no match here"
            : string.Join("\n", System.Linq.Enumerable.Repeat("Margin=\"16,12\"", occurrences));
        var contents = new Dictionary<string, string> { ["src/App.cs"] = content };

        var warning = ChangeSetSoftValidator.EvaluateAnchorWarning(MakeTarget(), contents);

        Assert.NotNull(warning);
        Assert.Contains(expected, warning);
    }

    private const string TestClassFile = """
        namespace Demo.Tests;

        public sealed class BadgeFormatterTests
        {
            [Fact]
            public void A()
            {
                Run();
            }

            [Fact]
            public void B()
            {
                Run();
            }
        }

        """;

    [Theory]
    [InlineData("BadgeFormatterTests", "}")]
    [InlineData("Demo.Tests.BadgeFormatterTests", "}")]
    [InlineData("BadgeFormatterTests", "};")]
    public void EvaluateAnchorWarning_ClosingBraceOnDeclaredType_IsUnique(string symbol, string anchor)
    {
        var contents = new Dictionary<string, string> { ["src/App.cs"] = TestClassFile };

        Assert.Null(ChangeSetSoftValidator.EvaluateAnchorWarning(
            MakeTarget(anchor: anchor, action: MutationAction.InsertBefore, symbol: symbol), contents));
    }

    [Theory]
    [InlineData("BadgeFormatterTests.C", MutationAction.InsertBefore)]
    [InlineData("MissingType", MutationAction.InsertBefore)]
    [InlineData("BadgeFormatterTests", MutationAction.ReplaceBlock)]
    public void EvaluateAnchorWarning_ClosingBraceOtherwise_StaysAmbiguous(string symbol, MutationAction action)
    {
        var contents = new Dictionary<string, string> { ["src/App.cs"] = TestClassFile };

        var warning = ChangeSetSoftValidator.EvaluateAnchorWarning(MakeTarget(anchor: "}", action: action, symbol: symbol), contents);

        Assert.Equal("anchor matches 3 locations in file", warning);
    }

    [Fact]
    public void EvaluateConsumesWarning_ResolvedByIndexOrProvides_ReturnsNull()
    {
        var symbols = new HashSet<string>(System.Linq.Enumerable.Empty<string>()) { "ExistingType" };
        var provided = new HashSet<string>(System.Linq.Enumerable.Empty<string>()) { "NewHelper" };

        Assert.Null(ChangeSetSoftValidator.EvaluateConsumesWarning(MakeTarget(consumes: new[] { "ExistingType", "NewHelper" }), symbols, provided));
    }

    [Fact]
    public void EvaluateConsumesWarning_UnresolvedSymbols_ReturnsWarning()
    {
        var symbols = new HashSet<string> { "ExistingType" };
        var provided = new HashSet<string>();

        var warning = ChangeSetSoftValidator.EvaluateConsumesWarning(MakeTarget(consumes: new[] { "ExistingType", "Ghost", "Phantom" }), symbols, provided);

        Assert.NotNull(warning);
        Assert.Contains("Ghost", warning);
        Assert.Contains("Phantom", warning);
        Assert.DoesNotContain("ExistingType", warning);
    }

    [Fact]
    public void Evaluate_AConsumeProvidedOnlyByAPredecessor_IsKnown_AnUnknownNameStillWarns()
    {
        var target = MakeTarget(path: "tests/TextSlugTests.cs", action: MutationAction.CreateFile, anchor: "",
            consumes: new[] { "TextSlug", "TextSlug.Slugify" });
        var ghost = MakeTarget(id: "t2", path: "tests/Other.cs", action: MutationAction.CreateFile, anchor: "",
            consumes: new[] { "TextSlug", "Ghost", "Existing.Missing" });

        // The predecessor names only the type it creates (as the delta does); its members count with it. A workspace
        // type's members are still checked.
        var warnings = ChangeSetSoftValidator.Evaluate(
            new[] { target, ghost }, NoFiles, new HashSet<string> { "Existing" }, NoSnippets, predecessorSymbols: new[] { "TextSlug" });

        Assert.False(warnings.ContainsKey("t1"));
        Assert.Equal("consumes not found in workspace symbols: Ghost, Existing.Missing", warnings["t2"]);
    }

    [Theory]
    [InlineData("SystemHealthTelemetryStore.TelemetryChanged")]
    [InlineData("WonderBuild.Core.Telemetry.Phase1MissingFileRecord.MissingFiles")]
    [InlineData("SystemHealthTelemetryStore.Instance")]
    [InlineData("SystemHealthTelemetryStore.RecordPhase1MissingFiles")]
    [InlineData("Repository")]
    public void EvaluateConsumesWarning_MembersOfARealOutline_AreFoundDespiteTypeDecoration(string consumed)
    {
        // Outline names as Hands sends them: members carry their type, types their bases, methods their parameters.
        var symbolMap = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Telemetry/SystemHealthTelemetryStore.cs", new[]
            {
                new OutlineSymbol("SystemHealthTelemetryStore", "class", 1, 200, new[]
                {
                    new OutlineSymbol("Instance : SystemHealthTelemetryStore", "property", 3, 3),
                    new OutlineSymbol("TelemetryChanged : Action?", "event", 5, 5),
                    new OutlineSymbol("RecordPhase1MissingFiles(IReadOnlyList<string> files)", "method", 7, 20)
                })
            }),
            new FileSymbolOutline("src/Core/Telemetry/Phase1MissingFileRecord.cs", new[]
            {
                new OutlineSymbol("Phase1MissingFileRecord", "class", 1, 5, new[]
                {
                    new OutlineSymbol("MissingFiles : IReadOnlyList<string>", "property", 4, 4)
                })
            }),
            new FileSymbolOutline("src/Data/Repository.cs", new[]
            {
                new OutlineSymbol("Repository<T> : IRepository<T>", "class", 1, 30)
            })
        });

        var symbols = ChangeSetSoftValidator.CollectSymbolNames(symbolMap);

        Assert.Null(ChangeSetSoftValidator.EvaluateConsumesWarning(MakeTarget(consumes: new[] { consumed }), symbols, new HashSet<string>()));
    }

    [Theory]
    [InlineData("Run", "Run(int count)")]
    [InlineData("TelemetryChanged", "TelemetryChanged : Action?")]
    [InlineData("Store", "Store : IStore, IDisposable")]
    [InlineData("Repository", "Repository<T> : IRepository<T>")]
    [InlineData("Plain", "Plain")]
    public void ToDeclaredName_DropsTypeBasesParametersAndGenerics(string expected, string outlineName)
    {
        Assert.Equal(expected, ChangeSetSoftValidator.ToDeclaredName(outlineName));
    }

    [Fact]
    public void EvaluateConsumesWarning_AGenuinelyMissingMember_StillWarns()
    {
        var symbolMap = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Store.cs", new[]
            {
                new OutlineSymbol("Store", "class", 1, 10, new[] { new OutlineSymbol("Changed : Action?", "event", 2, 2) })
            })
        });

        var warning = ChangeSetSoftValidator.EvaluateConsumesWarning(
            MakeTarget(consumes: new[] { "Store.Changed", "Store.Vanished" }), ChangeSetSoftValidator.CollectSymbolNames(symbolMap), new HashSet<string>());

        Assert.NotNull(warning);
        Assert.Contains("Store.Vanished", warning);
        Assert.DoesNotContain("Store.Changed", warning);
    }

    [Fact]
    public void EvaluateConsumesWarning_PrivateFieldsOfTheTargetFile_AreFoundInItsText()
    {
        // The lean outline leaves out `_` fields; the target file's own text declares them.
        const string file = "public sealed class Store\n{\n    private readonly object _syncLock = new();\n    private readonly List<string> _items = new();\n}";

        var warning = ChangeSetSoftValidator.EvaluateConsumesWarning(
            MakeTarget(consumes: new[] { "_syncLock", "Store._items" }), new HashSet<string>(), new HashSet<string>(), file);

        Assert.Null(warning);
    }

    [Fact]
    public void EvaluateConsumesWarning_FileTextMatchesWholeIdentifiersOnly()
    {
        const string file = "private readonly object _syncLockHolder = new(); // no _syncLock here";

        var warning = ChangeSetSoftValidator.EvaluateConsumesWarning(
            MakeTarget(consumes: new[] { "_sync", "_syncLock", "_missing" }), new HashSet<string>(), new HashSet<string>(), file);

        Assert.Equal("consumes not found in workspace symbols: _sync, _missing", warning);
    }

    [Theory]
    [InlineData("char")]
    [InlineData("string")]
    [InlineData("System.Char.IsLetterOrDigit")]
    [InlineData("Microsoft.Extensions.Logging.ILogger")]
    [InlineData("Xunit.Assert.Equal")]
    [InlineData("Assert")]
    [InlineData("Fact")]
    [InlineData("InlineData")]
    public void EvaluateConsumesWarning_FrameworkNames_AreNotChecked(string consumed)
    {
        var warning = ChangeSetSoftValidator.EvaluateConsumesWarning(
            MakeTarget(consumes: new[] { consumed }), new HashSet<string>(), new HashSet<string>());

        Assert.Null(warning);
    }

    [Theory]
    [InlineData("web/store.ts", "Promise", null)]
    [InlineData("web/store.ts", "console.log", null)]
    [InlineData("web/store.ts", "React.useState", null)]
    [InlineData("web/store.ts", "path.join", null)]
    [InlineData("tools/sync.py", "os.path.join", null)]
    [InlineData("cmd/main.go", "fmt.Println", null)]
    [InlineData("web/store.ts", "Store.vanished", "consumes not found in workspace symbols: Store.vanished")]
    [InlineData("web/store.ts", "Store.save(item)", null)]
    [InlineData("src/App.cs", "Promise", "consumes not found in workspace symbols: Promise")]
    public void EvaluateConsumesWarning_OutsideCSharp_OnlyAMissingMemberOfAWorkspaceTypeWarns(string file, string consumed, string? expected)
    {
        var symbols = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase) { "Store", "save", "path", "Console" }; // as CollectSymbolNames

        Assert.Equal(expected, ChangeSetSoftValidator.EvaluateConsumesWarning(MakeTarget(path: file, consumes: new[] { consumed }), symbols, new HashSet<string>()));
    }

    [Fact]
    public void Evaluate_PassesTheTargetFileTextToTheConsumesCheck()
    {
        var target = MakeTarget(anchor: "", action: MutationAction.InsertBefore, consumes: new[] { "_dispatcher", "_ghost" });
        var files = new Dictionary<string, string> { ["src/App.cs"] = "private readonly IUiDispatcher _dispatcher;" };

        var warnings = ChangeSetSoftValidator.Evaluate(new[] { target }, files, new HashSet<string>(), NoSnippets);

        Assert.Equal("consumes not found in workspace symbols: _ghost", warnings["t1"]);
    }

    [Theory]
    [InlineData(MutationAction.ReplaceBlock, true)]
    [InlineData(MutationAction.DeleteFile, true)]
    [InlineData(MutationAction.CreateFile, false)]
    public void IsConsumesCheckable_NeedsConsumesAndAnExistingFile(MutationAction action, bool expected)
    {
        Assert.Equal(expected, ChangeSetSoftValidator.IsConsumesCheckable(MakeTarget(action: action, consumes: new[] { "_x" })));
        Assert.False(ChangeSetSoftValidator.IsConsumesCheckable(MakeTarget(action: action)));
    }

    [Theory]
    [InlineData("OrderService.Process")]
    [InlineData("App.Services.OrderService")]
    [InlineData("Repository<OrderService>")]
    public void EvaluateConsumesWarning_QualifiedOrGenericNames_ResolveByFinalSegment(string consumed)
    {
        var symbols = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase) { "OrderService", "Process", "Repository" };

        var warning = ChangeSetSoftValidator.EvaluateConsumesWarning(MakeTarget(consumes: new[] { consumed }), symbols, new HashSet<string>());

        Assert.Null(warning);
    }

    [Theory]
    [InlineData("ambiguous suffix", new[] { "C:/repo/a/src/App.cs", "C:/repo/b/src/App.cs" }, "src/App.cs", null)]
    [InlineData("ambiguous suffix, exact path", new[] { "C:/repo/a/src/App.cs", "C:/repo/b/src/App.cs" }, "C:/repo/a/src/App.cs", "C:/repo/a/src/App.cs")]
    [InlineData("relative path matches by suffix", new[] { "C:/repo/src/Deep/App.cs" }, "src/Deep/App.cs", "C:/repo/src/Deep/App.cs")]
    [InlineData("relative path without match", new[] { "C:/repo/src/Deep/App.cs" }, "src/Other.cs", null)]
    public void ResolveOutlinePath_ResolvesByExactOrUniqueSuffix(string caseName, string[] outlinePaths, string requested, string? expected)
    {
        _ = caseName;
        var map = new WorkspaceSymbolMapPayload(outlinePaths
            .Select(path => new FileSymbolOutline(path, new[] { new OutlineSymbol("Foo", "class", 1, 10) }))
            .ToArray());

        Assert.Equal(expected, ChangeSetSoftValidator.ResolveOutlinePath(requested, map));
    }

    [Theory]
    [InlineData("missing name", new[] { "Vm.TrySetPrompt", "Vm.IsDirty" }, "public void SetUserPromptFromTask(string s) {} public bool IsDirty => _d;", "planned provides not found in generated code: Vm.TrySetPrompt")]
    [InlineData("planned parameter list ignored", new[] { "SystemHealthTelemetryStore.GetMostRequestedMissingFiles(int)", "Store.Merge(System.Collections.Generic.IEnumerable<string>)" }, "public IReadOnlyList<(string, int)> GetMostRequestedMissingFiles(int top) { } public void Merge(IEnumerable<string> items) { }", null)]
    [InlineData("all present", new[] { "Repo<T>.Save" }, "void Save() {}", null)]
    [InlineData("unverifiable without snippet", new[] { "Repo<T>.Save" }, null, null)]
    [InlineData("no provides", null, "void Save() {}", null)]
    public void EvaluateProvidesWarning_ReturnsWarningOrNull(string caseName, string[]? provides, string? snippet, string? expected)
    {
        _ = caseName;
        IReadOnlyDictionary<string, string> snippets = snippet is null
            ? new Dictionary<string, string>()
            : new Dictionary<string, string> { ["t1"] = snippet };

        Assert.Equal(expected, ChangeSetSoftValidator.EvaluateProvidesWarning(MakeTarget(provides: provides), snippets));
    }

    [Theory]
    [InlineData(MutationAction.CreateFile, ".github/workflows/publish.yml", null)]
    [InlineData(MutationAction.CreateFile, ".github\\workflows\\publish.yml", null)]
    [InlineData(MutationAction.CreateFile, "publish.yml", null)]
    [InlineData(MutationAction.CreateFile, ".github/workflows/release.yml", ".github/workflows/release.yml")] // another file than the one created
    [InlineData(MutationAction.CreateFile, "PublishJob", "PublishJob")]
    [InlineData(MutationAction.ReplaceBlock, "publish.yml", "publish.yml")]
    public void A_new_file_provides_itself_and_nothing_else_unseen(MutationAction action, string provided, string? missing)
    {
        var target = MakeTarget(path: ".github/workflows/publish.yml", action: action, provides: new[] { provided });

        string? warning = ChangeSetSoftValidator.EvaluateProvidesWarning(target, new Dictionary<string, string> { ["t1"] = "on: push" });

        Assert.Equal(missing == null ? null : $"planned provides not found in generated code: {missing}", warning);
    }

    [Fact]
    public void Evaluate_CombinesAnchorAndConsumesWarningsPerTarget()
    {
        var contents = new Dictionary<string, string> { ["src/App.cs"] = "no match" };
        var targets = new[] { MakeTarget(id: "bad", consumes: new[] { "Ghost" }), MakeTarget(id: "good", anchor: "no match") };
        var symbols = new HashSet<string>();

        var warnings = ChangeSetSoftValidator.Evaluate(targets, contents, symbols, NoSnippets);

        Assert.Single(warnings);
        Assert.True(warnings.ContainsKey("bad"));
        Assert.Contains("anchor not found", warnings["bad"]);
        Assert.Contains("consumes not found", warnings["bad"]);
    }

    [Fact]
    public void CollectSymbolNames_WalksOutlineChildrenCaseInsensitively()
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("C:/repo/src/App.cs", new[]
            {
                new OutlineSymbol("OrderService", "class", 1, 100, new[]
                {
                    new OutlineSymbol("Process", "method", 10, 20)
                })
            })
        });

        var names = ChangeSetSoftValidator.CollectSymbolNames(map);

        Assert.Contains("OrderService", names);
        Assert.Contains("Process", names);
        Assert.Contains("orderservice", names);
    }

    private const string ScopeFilePath = "src/App/Coordinator.cs";

    private static TargetChangeItem MakeScope(
        MutationAction action = MutationAction.ReplaceSymbol,
        string symbol = "Coordinator",
        string anchor = "public sealed class Coordinator",
        string id = "t1") => new(
        Id: id,
        FilePath: ScopeFilePath,
        Description: "d",
        TargetSymbol: symbol,
        Action: action,
        SearchAnchor: anchor);

    private static IReadOnlyDictionary<string, string> ScopeSnippet(string code, string id = "t1")
        => new Dictionary<string, string> { [id] = code };

    [Fact]
    public void IsAnchorCheckable_ReplaceFile_ReturnsFalse()
    {
        Assert.False(ChangeSetSoftValidator.IsAnchorCheckable(MakeScope(action: MutationAction.ReplaceFile, anchor: "x")));
    }

    [Theory]
    [InlineData("Coordinator", "    private async Task RestoreAsync(TaskRecord task)", "whole-symbol anchor does not declare 'Coordinator'")]
    [InlineData("Coordinator", "public sealed class Coordinator", null)]
    [InlineData("Compose()", "public static ComposedPrompt Compose(", null)]
    public void EvaluateSymbolAnchorWarning_FlagsAnchorForDifferentDeclaration(string symbol, string anchor, string? expected)
    {
        Assert.Equal(expected, ChangeSetSoftValidator.EvaluateSymbolAnchorWarning(MakeScope(symbol: symbol, anchor: anchor)));
    }

    [Fact]
    public void EvaluateFileHeaderRepeatWarning_WholeSymbolCodeStartingWithFileHeader_Warns()
    {
        var contents = new Dictionary<string, string>
        {
            [ScopeFilePath] = "using System;\r\nnamespace App;\r\n\r\npublic sealed class Coordinator\r\n{\r\n}"
        };

        var fullFileCode = "using System;\nnamespace App;\npublic sealed class Coordinator\n{\n    int _x;\n}";
        var symbolOnlyCode = "public sealed class Coordinator\n{\n    int _x;\n}";

        Assert.Equal(
            "whole-symbol code repeats the file header; expected only the symbol definition",
            ChangeSetSoftValidator.EvaluateFileHeaderRepeatWarning(MakeScope(), contents, ScopeSnippet(fullFileCode)));
        Assert.Null(ChangeSetSoftValidator.EvaluateFileHeaderRepeatWarning(MakeScope(), contents, ScopeSnippet(symbolOnlyCode)));
    }

    [Fact]
    public void EvaluateLargeReplaceWarning_LargeTypeCopiedForAFewEdits_Warns_AndASmallOrRewrittenOneDoesNot()
    {
        static string Class(int fields, Func<int, string> field) =>
            "public sealed class Coordinator\n{\n" + string.Concat(Enumerable.Range(0, fields).Select(i => $"    {field(i)}\n")) + "}";
        var contents = new Dictionary<string, string> { [ScopeFilePath] = "using System;\n\n" + Class(200, i => $"int _f{i};") };

        // 3 of 203 lines renamed: flagged.
        var renamed = Class(200, i => i < 3 ? $"int _g{i};" : $"int _f{i};");
        Assert.Equal("replaces all 203 lines of 'Coordinator' to change 3; expected one change per edited member",
            ChangeSetSoftValidator.EvaluateLargeReplaceWarning(MakeScope(), contents, ScopeSnippet(renamed)));

        // Most of it rewritten: a large change meant to be large.
        var rewritten = Class(200, i => i < 100 ? $"long _g{i};" : $"int _f{i};");
        Assert.Null(ChangeSetSoftValidator.EvaluateLargeReplaceWarning(MakeScope(), contents, ScopeSnippet(rewritten)));

        // A short type: never checked.
        var small = new Dictionary<string, string> { [ScopeFilePath] = Class(20, i => $"int _f{i};") };
        Assert.Null(ChangeSetSoftValidator.EvaluateLargeReplaceWarning(MakeScope(), small, ScopeSnippet(Class(20, i => i == 0 ? "int _g0;" : $"int _f{i};"))));
    }

    [Fact]
    public void EvaluateFileHeaderRepeatWarning_SymbolStartsTheFile_DoesNotWarn()
    {
        var contents = new Dictionary<string, string> { [ScopeFilePath] = "public sealed class Coordinator\n{\n}" };

        Assert.Null(ChangeSetSoftValidator.EvaluateFileHeaderRepeatWarning(
            MakeScope(), contents, ScopeSnippet("public sealed class Coordinator\n{\n    int _x;\n}")));
    }

    [Fact]
    public void EvaluateReplaceFileWarning_MissingOutlineNames_Warns()
    {
        var symbolMap = new WorkspaceSymbolMapPayload(new List<FileSymbolOutline>
        {
            new(ScopeFilePath, new List<OutlineSymbol>
            {
                new("Coordinator", "class", 1, 20, new List<OutlineSymbol>
                {
                    new("Restore", "method", 3, 8),
                    new("Dispose", "method", 10, 12)
                })
            })
        });
        var target = MakeScope(action: MutationAction.ReplaceFile, symbol: "Coordinator.cs", anchor: string.Empty);

        var truncated = ChangeSetSoftValidator.EvaluateReplaceFileWarning(
            target, symbolMap, ScopeSnippet("public sealed class Coordinator { void Restore() { } }"));
        var complete = ChangeSetSoftValidator.EvaluateReplaceFileWarning(
            target, symbolMap, ScopeSnippet("public sealed class Coordinator { void Restore() { } void Dispose() { } }"));

        Assert.Equal("full-file code is missing existing symbols: Dispose", truncated);
        Assert.Null(complete);
    }

    [Fact]
    public void Evaluate_CombinesNewScopeWarnings()
    {
        var target = MakeScope(anchor: "    private void Restore()");
        var contents = new Dictionary<string, string> { [ScopeFilePath] = "using System;\n    private void Restore()\n" };

        var warnings = ChangeSetSoftValidator.Evaluate(
            new[] { target },
            contents,
            new HashSet<string>(System.StringComparer.OrdinalIgnoreCase),
            ScopeSnippet("using System;\nclass Coordinator {}"));

        var warning = warnings[target.Id];
        Assert.Contains("whole-symbol anchor does not declare 'Coordinator'", warning);
        Assert.Contains("whole-symbol code repeats the file header", warning);
        Assert.Equal(1, warning.Split("; ").Count(w => w.StartsWith("whole-symbol anchor", System.StringComparison.Ordinal)));
    }
}
