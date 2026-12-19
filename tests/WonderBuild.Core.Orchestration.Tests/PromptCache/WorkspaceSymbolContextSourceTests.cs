using WonderBuild.Core.Ipc;
using WonderBuild.Core.Orchestration.PromptCache.Sources;

namespace WonderBuild.Core.Tests.PromptCache;

public sealed class WorkspaceSymbolContextSourceTests
{
    private static OutlineSymbol Sym(string name, string kind, int start, int end, params OutlineSymbol[] children) =>
        new(name, kind, start, end, children.Length == 0 ? null : children);

    private static FileSymbolOutline Outline(string path, params OutlineSymbol[] symbols) => new(path, symbols);

    private static OutlineSymbol Method(string signature) => Sym(signature, "method", 2, 5);

    /// <summary>A file holding one class (lines 1-10) with the given methods.</summary>
    private static FileSymbolOutline ClassFile(string path, string name, params string[] methodSignatures) =>
        Outline(path, Sym(name, "class", 1, 10, methodSignatures.Select(Method).ToArray()));

    private static FakeEditorPeripheral PeripheralWith(List<FileSymbolOutline> outlines) => new()
    {
        GetWorkspaceSymbolMapHandler = (_, _) => Task.FromResult<WorkspaceSymbolMapPayload?>(new(outlines, Ws))
    };

    private static List<FileSymbolOutline> CreateBaseOutlines(int fileCount) =>
        Enumerable.Range(1, fileCount)
            .Select(i => Outline(
                $"{Ws}/src/ProjectA/File{i}.cs",
                Sym($"Class{i}", "Class", 1, 50, Sym($"Method{i}(string, int) : void", "Method", 10, 20))))
            .ToList();

    [Fact]
    public async Task GetPhase0LeanAstAsync_WhenPeripheralIsNull_ReturnsEmpty()
    {
        var source = new WorkspaceSymbolContextSource(null);

        var (content, tokens, fileCount) = await source.GetPhase0LeanAstAsync();

        Assert.Equal(string.Empty, content);
        Assert.Equal(0, tokens);
        Assert.Equal(0, fileCount);
    }

    [Fact]
    public async Task GetPhase0LeanAstAsync_FormatsOutlinesWithLeanPlus()
    {
        var outlines = CreateBaseOutlines(3);
        var source = new WorkspaceSymbolContextSource(PeripheralWith(outlines));
        var (ast, tokens, fileCount) = await source.GetPhase0LeanAstAsync();

        Assert.Equal(3, fileCount);
        Assert.True(tokens > 0);
        Assert.Contains("class Class1", ast);
        Assert.Contains("Method1()", ast);
        Assert.DoesNotContain("string, int", ast);
    }

    [Fact]
    public async Task GetPhase0LeanAstAsync_PrunesControlsAndFields_KeepsStylesAndTemplates()
    {
        var outlines = new List<FileSymbolOutline>
        {
            Outline(Ws + "/src/Wpf/V.xaml",
                Sym("UserControl : Wb.V", "view", 1, 50,
                    Sym("RootGrid : Grid", "control", 2, 2),
                    Sym("VStyle : Button", "style", 10, 20),
                    Sym("Button", "control-template", 21, 30))),
            Outline(Ws + "/src/Core/Svc.cs",
                Sym("Svc", "class", 1, 40,
                    Sym("MaxRetries", "field", 2, 2),
                    Sym("Run()", "method", 5, 15)))
        };

        var source = new WorkspaceSymbolContextSource(PeripheralWith(outlines));
        var (ast, _, count) = await source.GetPhase0LeanAstAsync();

        Assert.Equal(2, count);
        Assert.Contains("view UserControl : Wb.V", ast);
        Assert.Contains("VStyle", ast);
        Assert.Contains("Run()", ast);
        Assert.DoesNotContain("RootGrid", ast);
        Assert.DoesNotContain("MaxRetries", ast);
    }

    [Fact]
    public async Task The_outline_request_asks_for_the_shared_limit_and_the_selected_scopes_first()
    {
        int requested = 0;
        var peripheral = new FakeEditorPeripheral
        {
            GetWorkspaceSymbolMapHandler = (maxFiles, _) =>
            {
                requested = maxFiles;
                return Task.FromResult<WorkspaceSymbolMapPayload?>(new(CreateBaseOutlines(1), Ws));
            }
        };
        var source = new WorkspaceSymbolContextSource(peripheral);

        await source.GetPhase0LeanAstAsync(new[] { "src/ProjectA/**" });

        Assert.Equal(WorkspaceOutlineLimits.MaxFiles, requested);
        Assert.Equal(new[] { "src/ProjectA/**" }, peripheral.LastScopePatterns);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(3000, false)]
    [InlineData(3001, true)]
    public void An_outline_the_editor_cut_says_how_many_files_were_left_out(int? found, bool cut)
    {
        var map = new WorkspaceSymbolMapPayload(CreateBaseOutlines(1), Ws, MatchedFileCount: found);

        string? notice = WorkspaceOutlineLimits.CutNotice(map, 3000);

        Assert.Equal(cut, notice != null);
        if (cut) Assert.Contains($"{3000:N0} of {3001:N0} source files; 1 are left out", notice);
    }

    [Fact]
    public void A_cut_that_drops_only_files_outside_the_scopes_needs_no_notice()
    {
        // 10,000 files, a 2-file scope: the editor outlines the scope first, then fills up with other files.
        var map = new WorkspaceSymbolMapPayload(
            new[]
            {
                Outline(Ws + "/src/Core/A.cs"), Outline(Ws + "/src/Core/B.cs"),
                Outline(Ws + "/src/Other/C.cs")
            },
            Ws, MatchedFileCount: 10_000);

        Assert.Null(WorkspaceOutlineLimits.CutNotice(map, 3, new[] { "src/Core/**" }));
    }

    [Fact]
    public void A_scope_larger_than_the_outline_is_reported()
    {
        var map = new WorkspaceSymbolMapPayload(
            new[] { Outline(Ws + "/src/Core/A.cs"), Outline(Ws + "/src/Core/B.cs") },
            Ws, MatchedFileCount: 10_000);

        string? notice = WorkspaceOutlineLimits.CutNotice(map, 2, new[] { "src/Core" });

        Assert.NotNull(notice);
        Assert.Contains("The selected scopes hold more than", notice);
    }

    [Fact]
    public async Task GetPhase0LeanAstAsync_WithMultipleOverlappingScopes_ProducesUnionWithoutDuplicates()
    {
        var outlines = new List<FileSymbolOutline>
        {
            Outline(Ws + "/src/Core/Auth.cs", Sym("AuthService", "class", 1, 10)),
            Outline(Ws + "/src/Core.Llm/Provider.cs", Sym("LlmProvider", "class", 1, 10)),
            Outline(Ws + "/src/Core.Orchestration/Engine.cs", Sym("OrchestrationEngine", "class", 1, 10)),
            Outline(Ws + "/src/Wpf/Main.xaml", Sym("MainView", "view", 1, 10)),
            Outline(Ws + "/src/Godot/Orbit.cs", Sym("OrbitNode", "class", 1, 10))
        };

        var source = new WorkspaceSymbolContextSource(PeripheralWith(outlines));

        // The same scope listed twice must not list its file twice
        var scopePatterns = new[] { "src/Core/**", "src/Core.Llm/**", "src/Core.Llm/**", "src/Core.Orchestration/**" };
        var (ast, _, count) = await source.GetPhase0LeanAstAsync(scopePatterns);

        // Should contain all 3 scoped files, with Provider.cs included exactly once
        Assert.Equal(3, count);
        Assert.Equal(1, ast.Split("LlmProvider").Length - 1);
        Assert.Contains("AuthService", ast);
        Assert.Contains("LlmProvider", ast);
        Assert.Contains("OrchestrationEngine", ast);
        Assert.DoesNotContain("MainView", ast);
        Assert.DoesNotContain("OrbitNode", ast);
    }

    [Fact]
    public async Task A_scope_written_without_a_wildcard_keeps_its_folder_as_the_Hands_do()
    {
        var outlines = new List<FileSymbolOutline>
        {
            Outline(Ws + "/src/Core/Auth.cs", Sym("AuthService", "class", 1, 10)),
            Outline(Ws + "/src/Core.Llm/Provider.cs", Sym("LlmProvider", "class", 1, 10)),
            Outline(Ws + "/lib/src/Core/Copy.cs", Sym("CopyService", "class", 1, 10))
        };

        var (ast, _, count) = await new WorkspaceSymbolContextSource(PeripheralWith(outlines)).GetPhase0LeanAstAsync(new[] { "src/Core" });

        Assert.Equal(1, count);
        Assert.Contains("AuthService", ast);
        Assert.DoesNotContain("LlmProvider", ast);
        Assert.DoesNotContain("CopyService", ast);
    }

    [Fact]
    public async Task The_lean_outline_lists_path_only_files_and_collapsed_folders_in_scope_and_knows_them_for_the_plan()
    {
        var outlines = new List<FileSymbolOutline> { Outline(Ws + "/src/Core/Auth.cs", Sym("AuthService", "class", 1, 10)) };
        var map = new WorkspaceSymbolMapPayload(outlines, Ws,
            ListedFiles: new[] { Ws + "/src/Core/appsettings.json", Ws + "/docs/notes.md" },
            CollapsedFolders: new[]
            {
                new CollapsedFolderSummary(Ws + "/src/Core/Images", 600, new[] { new FileExtensionCount(".png", 600) }),
                new CollapsedFolderSummary(Ws + "/assets", 900, new[] { new FileExtensionCount(".png", 900) })
            });
        var source = new WorkspaceSymbolContextSource(new FakeEditorPeripheral
        {
            GetWorkspaceSymbolMapHandler = (_, _) => Task.FromResult<WorkspaceSymbolMapPayload?>(map)
        });

        var (ast, _, count) = await source.GetPhase0LeanAstAsync(new[] { "src/Core" });

        Assert.Equal(1, count); // listed files are not outlines
        Assert.Contains(WorkspaceSymbolFormatter.ListedFilesHeading, ast);
        Assert.Contains("src/Core: appsettings.json", ast);
        Assert.Contains("src/Core/Images/ · 600 files (.png 600), not listed", ast);
        Assert.DoesNotContain("notes.md", ast);
        Assert.DoesNotContain("assets/", ast);
        Assert.Contains(Ws + "/src/Core/appsettings.json", source.LastLeanOutlineFiles);
    }

    [Fact]
    public async Task An_empty_outline_clears_the_previous_workspaces_lean_outline_files()
    {
        var full = new WorkspaceSymbolMapPayload(
            new List<FileSymbolOutline> { Outline(Ws + "/src/Core/Auth.cs", Sym("AuthService", "class", 1, 10)) }, Ws);
        var empty = new WorkspaceSymbolMapPayload(new List<FileSymbolOutline>(), Ws);
        var map = full;
        var peripheral = new FakeEditorPeripheral { GetWorkspaceSymbolMapHandler = (_, _) => Task.FromResult<WorkspaceSymbolMapPayload?>(map) };
        var source = new WorkspaceSymbolContextSource(peripheral);

        await source.GetPhase0LeanAstAsync();
        Assert.NotEmpty(source.LastLeanOutlineFiles);

        map = empty;
        await source.GetPhase0LeanAstAsync();
        Assert.Empty(source.LastLeanOutlineFiles);

        map = full;
        await source.GetPhase0LeanAstAsync();
        Assert.NotEmpty(source.LastLeanOutlineFiles);
        peripheral.IsConnected = false;
        await source.GetPhase0LeanAstAsync();
        Assert.Empty(source.LastLeanOutlineFiles);
    }

    [Fact]
    public async Task The_lean_outline_of_a_workspace_with_only_listed_files_is_not_empty()
    {
        var map = new WorkspaceSymbolMapPayload(new List<FileSymbolOutline>(), Ws, ListedFiles: new[] { Ws + "/docs/notes.md" });
        var source = new WorkspaceSymbolContextSource(new FakeEditorPeripheral
        {
            GetWorkspaceSymbolMapHandler = (_, _) => Task.FromResult<WorkspaceSymbolMapPayload?>(map)
        });

        var (ast, _, count) = await source.GetPhase0LeanAstAsync();

        Assert.Equal(0, count);
        Assert.Contains("docs: notes.md", ast);
    }

    [Theory]
    [InlineData("Assets/Images/Icons", true)]       // the scope lies inside the collapsed folder: its files are counted there
    [InlineData("Assets/Images/Icons/**", true)]
    [InlineData("Assets", true)]                    // the collapsed folder lies inside the scope
    [InlineData("Assets/Sounds", false)]
    [InlineData("Assets/ImagesOld", false)]
    public void A_collapsed_folder_is_kept_for_a_scope_inside_or_around_it(string scope, bool kept)
    {
        var folders = WorkspaceSymbolContextSource.FilterPaths(new[] { Ws + "/Assets/Images" }, null, new[] { scope },
            WorkspaceSymbolFormatter.NormalizeRoots(Ws, null), folder: true);

        Assert.Equal(kept, folders.Count == 1);
    }

    [Fact]
    public void FormatPhase1TargetedExtendedAst_FiltersToHydratedProjectRoots()
    {
        var outlines = new List<FileSymbolOutline>
        {
            Outline(Ws + "/src/Wpf/Views/TaskStripView.xaml", Sym("TaskStripView", "view", 1, 10)),
            ClassFile(Ws + "/src/Wpf/ViewModels/TaskTabViewModel.cs", "TaskTabViewModel", "ExecuteAsync(string, CancellationToken) : Task"),
            ClassFile(Ws + "/src/Godot/OrbitNode.cs", "OrbitNode")
        };

        var symbolMap = new WorkspaceSymbolMapPayload(outlines, Ws);
        var source = new WorkspaceSymbolContextSource(null);

        var extendedAst = source.FormatPhase1TargetedExtendedAst(
            symbolMap,
            new[] { Ws + "/src/Wpf/ViewModels/TaskTabViewModel.cs" }
        );

        Assert.Contains("TaskTabViewModel", extendedAst);
        Assert.Contains("ExecuteAsync(string, CancellationToken) : Task", extendedAst);
        Assert.DoesNotContain("OrbitNode", extendedAst);
    }

    [Fact]
    public void FormatPhase1TargetedExtendedAst_ExcludesFullyHydratedFiles_AndAppliesTieredDetail()
    {
        var outlines = new List<FileSymbolOutline>
        {
            ClassFile(Ws + "/src/Wpf/ViewModels/TaskTabViewModel.cs", "TaskTabViewModel", "ExecuteAsync(string, CancellationToken) : Task"),
            ClassFile(Ws + "/src/Wpf/ViewModels/OtherViewModel.cs", "OtherViewModel", "SiblingMethod(int id, bool flag) : void"),
            ClassFile(Ws + "/src/Wpf/Views/TaskStripView.cs", "TaskStripView", "DistantMethod(string text) : void")
        };

        var symbolMap = new WorkspaceSymbolMapPayload(outlines, Ws);
        var source = new WorkspaceSymbolContextSource(null);

        // Candidate file is TaskTabViewModel.cs, and it is also fully hydrated in context
        var candidates = new[] { Ws + "/src/Wpf/ViewModels/TaskTabViewModel.cs" };
        var fullyHydrated = new[] { Ws + "/src/Wpf/ViewModels/TaskTabViewModel.cs" };

        var extendedAst = source.FormatPhase1TargetedExtendedAst(
            symbolMap,
            candidateFilePaths: candidates,
            fullyHydratedFilePaths: fullyHydrated
        );

        // TaskTabViewModel should be excluded because it is already hydrated in full
        Assert.DoesNotContain("TaskTabViewModel", extendedAst);

        // OtherViewModel is a sibling in the same directory (ViewModels/) -> Tiered Extended detail
        Assert.Contains("OtherViewModel", extendedAst);
        Assert.Contains("SiblingMethod(int id, bool flag) : void", extendedAst);

        // TaskStripView is in a different directory (Views/) and unreferenced -> omitted from AST (Tier 3 dropped), but present in compressed inventory
        Assert.DoesNotContain("DistantMethod", extendedAst);
        Assert.Contains("src/Wpf/Views: TaskStripView.cs", extendedAst);
    }

    [Fact]
    public void FormatPhase1TargetedExtendedAst_WhenBudgetExceeded_DowngradesToLeanPlus()
    {
        var outlines = new List<FileSymbolOutline>
        {
            ClassFile(Ws + "/src/Wpf/ViewModels/OtherViewModel.cs", "OtherViewModel", "SiblingMethod(int id, bool flag) : void")
        };

        var symbolMap = new WorkspaceSymbolMapPayload(outlines, Ws);
        var source = new WorkspaceSymbolContextSource(null);

        // Set budget to a very small token count (e.g. 5 tokens) to trigger downgrade
        var extendedAst = source.FormatPhase1TargetedExtendedAst(
            symbolMap,
            candidateFilePaths: new[] { Ws + "/src/Wpf/ViewModels/OtherViewModel.cs" },
            fullyHydratedFilePaths: null,
            maxAstTokens: 5
        );

        // Should be downgraded to LeanPlus (stripped parameters)
        Assert.Contains("OtherViewModel", extendedAst);
        Assert.Contains("SiblingMethod()", extendedAst);
        Assert.DoesNotContain("int id, bool flag", extendedAst);
    }

    [Fact]
    public void FormatPhase1TargetedExtendedAst_OverTheHardLimit_PrunesFilesUnderIt()
    {
        var outlines = Enumerable.Range(1, 30)
            .Select(i => ClassFile($"{Ws}/src/Wpf/ViewModels/Sibling{i:00}ViewModel.cs", $"Sibling{i:00}ViewModel", $"Load{i}(int id) : void"))
            .ToList();
        var symbolMap = new WorkspaceSymbolMapPayload(outlines, Ws);
        var source = new WorkspaceSymbolContextSource(null);
        const int hardLimit = 150;

        string full = source.FormatPhase1TargetedExtendedAst(symbolMap, new[] { outlines[0].FilePath }, maxAstTokens: 5);
        string pruned = source.FormatPhase1TargetedExtendedAst(
            symbolMap, new[] { outlines[0].FilePath }, maxAstTokens: 5, maxAstTokenLimit: hardLimit);

        // The outline lists a file as "[path]"; the inventory after it lists the pruned ones by file name only.
        static string OutlinePart(string ast)
        {
            int inventory = ast.IndexOf(WonderBuild.Core.Llm.PromptCache.RunContextSections.FileInventoryHeader, StringComparison.Ordinal);
            return (inventory < 0 ? ast : ast[..inventory]).TrimEnd();
        }
        static int Shown(string ast) => OutlinePart(ast).Split("ViewModel.cs]").Length - 1;

        Assert.Equal(30, Shown(full));
        Assert.InRange(Shown(pruned), 1, 29);
        Assert.True(WonderBuild.Core.Llm.TokenEstimator.EstimateTokens(OutlinePart(pruned)) <= hardLimit);
    }

    [Fact]
    public async Task GetPhase0LeanAstAsync_WorkspaceUnderExcludedParentFolder_MatchesExclusionsOnRelativePath()
    {
        string rootUnderBuild = OperatingSystem.IsWindows() ? "C:/projects/build/myrepo" : "/projects/build/myrepo";
        var outlines = new List<FileSymbolOutline>
        {
            ClassFile($"{rootUnderBuild}/src/App.cs", "App", "Run() : void"),
            ClassFile($"{rootUnderBuild}/build/Gen.cs", "Gen", "Make() : void")
        };
        var peripheral = new FakeEditorPeripheral
        {
            GetWorkspaceSymbolMapHandler = (_, _) => Task.FromResult<WorkspaceSymbolMapPayload?>(new(outlines, rootUnderBuild))
        };
        var repo = new FakeExclusionRepo(new[] { "**/build/**", "**/out/**" });
        var source = new WorkspaceSymbolContextSource(peripheral, repo, () => "ws-build");

        var (ast, _, fileCount) = await source.GetPhase0LeanAstAsync();

        Assert.Equal(1, fileCount);
        Assert.Contains("src/App.cs", ast);
        Assert.DoesNotContain("build/Gen.cs", ast);
    }

    private sealed class FakeExclusionRepo(string[] excludes) : WonderBuild.Core.History.IWorkspaceExclusionRepository
    {
        public Task<WonderBuild.Core.Models.WorkspaceExclusionRecord> GetExclusionsAsync(string workspaceKey, string? workspaceRoot = null, CancellationToken ct = default) =>
            Task.FromResult(new WonderBuild.Core.Models.WorkspaceExclusionRecord { Id = workspaceKey, Exclusions = excludes.ToList() });
        public Task SaveExclusionsAsync(WonderBuild.Core.Models.WorkspaceExclusionRecord record, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<WonderBuild.Core.Models.WorkspaceExclusionRecord>> ListWorkspaceExclusionsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<WonderBuild.Core.Models.WorkspaceExclusionRecord>>(Array.Empty<WonderBuild.Core.Models.WorkspaceExclusionRecord>());
    }

    [Fact]
    public void ResolveSingleProjectRoot_SupportsLanguageAgnosticMarkers_AndMemoizes()
    {
        var tempBase = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wb_proj_test_" + System.Guid.NewGuid().ToString("N"));
        var rustDir = System.IO.Path.Combine(tempBase, "rust_service", "src");
        var pyDir = System.IO.Path.Combine(tempBase, "py_service", "sub");

        System.IO.Directory.CreateDirectory(rustDir);
        System.IO.Directory.CreateDirectory(pyDir);

        try
        {
            // Create Rust Cargo.toml
            System.IO.File.WriteAllText(System.IO.Path.Combine(tempBase, "rust_service", "Cargo.toml"), "[package]\nname = \"demo\"");
            // Create Python pyproject.toml
            System.IO.File.WriteAllText(System.IO.Path.Combine(tempBase, "py_service", "pyproject.toml"), "[build-system]");

            var rustFile = System.IO.Path.Combine(rustDir, "main.rs");
            var pyFile = System.IO.Path.Combine(pyDir, "app.py");

            var rustRoot = WorkspaceSymbolContextSource.ResolveSingleProjectRoot(rustFile, tempBase);
            var pyRoot = WorkspaceSymbolContextSource.ResolveSingleProjectRoot(pyFile, tempBase);

            Assert.EndsWith("/rust_service/", rustRoot);
            Assert.EndsWith("/py_service/", pyRoot);

            // Move the marker one level down: a fresh walk would now stop at rust_service/src/, so an unchanged
            // answer can only come from the cache.
            System.IO.File.Move(
                System.IO.Path.Combine(tempBase, "rust_service", "Cargo.toml"),
                System.IO.Path.Combine(rustDir, "Cargo.toml"));
            Assert.Equal(rustRoot, WorkspaceSymbolContextSource.ResolveSingleProjectRoot(rustFile, tempBase));

            // Invalidate drops the cache, so the moved marker is seen
            new WorkspaceSymbolContextSource(null).Invalidate();
            Assert.EndsWith("/rust_service/src/", WorkspaceSymbolContextSource.ResolveSingleProjectRoot(rustFile, tempBase));
        }
        finally
        {
            if (System.IO.Directory.Exists(tempBase))
            {
                System.IO.Directory.Delete(tempBase, true);
            }
        }
    }

    [Fact]
    public void ResolveOwningProjectRoots_DirectoryBuildPropsAndSln_DoNotHijackRoot()
    {
        var tempBase = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wonderbuild_test_root_" + System.Guid.NewGuid().ToString("N"));
        try
        {
            var srcDir = System.IO.Path.Combine(tempBase, "src");
            var projDir = System.IO.Path.Combine(srcDir, "MyProject");
            System.IO.Directory.CreateDirectory(projDir);

            // Create monorepo/solution marker files at top levels
            System.IO.File.WriteAllText(System.IO.Path.Combine(tempBase, "MySolution.sln"), "");
            System.IO.File.WriteAllText(System.IO.Path.Combine(srcDir, "Directory.Build.props"), "<Project />");
            System.IO.File.WriteAllText(System.IO.Path.Combine(projDir, "MyProject.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");

            var csFile = System.IO.Path.Combine(projDir, "Foo.cs");
            var propsFile = System.IO.Path.Combine(srcDir, "Directory.Build.props");

            // 1. A .props file candidate must be ignored (not a supported code extension)
            var propsRoots = WorkspaceSymbolContextSource.ResolveOwningProjectRoots(new[] { propsFile }, tempBase);
            Assert.Empty(propsRoots);

            // 2. A .cs file in MyProject must resolve strictly to MyProject, not src/ or tempBase/
            var projRoots = WorkspaceSymbolContextSource.ResolveOwningProjectRoots(new[] { csFile }, tempBase);
            Assert.Single(projRoots);
            var resolved = projRoots.First();
            Assert.EndsWith("/src/MyProject/", resolved);
            Assert.DoesNotContain("/src/", resolved.Substring(0, resolved.Length - "/MyProject/".Length));
        }
        finally
        {
            if (System.IO.Directory.Exists(tempBase))
            {
                System.IO.Directory.Delete(tempBase, true);
            }
        }
    }

    [Fact]
    public void FormatPhase1TargetedExtendedAst_Resolves1stDegreeDependenciesFromMethodBodies_AtExtendedDetail()
    {
        var outlines = new List<FileSymbolOutline>
        {
            Outline(Ws + "/src/Wpf/ViewModels/TaskTabViewModel.cs", Sym("TaskTabViewModel", "class", 1, 20)),
            ClassFile(Ws + "/src/Wpf/Services/SpecialCalculationEngine.cs", "SpecialCalculationEngine : ICalculationEngine", "Compute(int factor, double rate) : int"),
            ClassFile(Ws + "/src/Wpf/Views/TaskStripView.cs", "TaskStripView", "DistantMethod(string text) : void")
        };

        var symbolMap = new WorkspaceSymbolMapPayload(outlines, Ws);
        var source = new WorkspaceSymbolContextSource(null);

        var candidates = new[] { Ws + "/src/Wpf/ViewModels/TaskTabViewModel.cs" };
        var fullyHydrated = new[] { Ws + "/src/Wpf/ViewModels/TaskTabViewModel.cs" };
        var hydratedSourceText = "public void Execute() { var engine = new SpecialCalculationEngine(); engine.Compute(1, 2.0); }";

        var extendedAst = source.FormatPhase1TargetedExtendedAst(
            symbolMap,
            candidateFilePaths: candidates,
            fullyHydratedFilePaths: fullyHydrated,
            hydratedSourceText: hydratedSourceText
        );

        // TaskTabViewModel itself excluded (already hydrated)
        Assert.DoesNotContain("TaskTabViewModel", extendedAst);

        // SpecialCalculationEngine is a 1st-degree dependency referenced in the method body -> Extended detail (full params)
        Assert.Contains("SpecialCalculationEngine", extendedAst);
        Assert.Contains("Compute(int factor, double rate) : int", extendedAst);

        // TaskStripView is an unreferenced distant project file -> omitted from AST (Tier 3 dropped), but present in compressed inventory
        Assert.DoesNotContain("DistantMethod", extendedAst);
        Assert.Contains("src/Wpf/Views: TaskStripView.cs", extendedAst);
    }

    [Fact]
    public void FormatPhase1TargetedExtendedAst_WithAScope_KeepsCalledDependenciesAndDropsOutOfScopeSiblings()
    {
        var outlines = new List<FileSymbolOutline>
        {
            ClassFile(Ws + "/src/Wpf/ViewModels/TaskTabViewModel.cs", "TaskTabViewModel"),
            ClassFile(Ws + "/src/Wpf/ViewModels/PlanTabViewModel.cs", "PlanTabViewModel", "Refresh() : void"),
            ClassFile(Ws + "/src/Wpf/Services/SpecialCalculationEngine.cs", "SpecialCalculationEngine", "Compute(int factor) : int"),
            ClassFile(Ws + "/src/Wpf/Views/TaskStripView.cs", "TaskStripView"),
            ClassFile(Ws + "/src/Wpf/Views/OtherStripView.cs", "OtherStripView", "DistantMethod(string text) : void")
        };
        var symbolMap = new WorkspaceSymbolMapPayload(outlines, Ws);
        var source = new WorkspaceSymbolContextSource(null);
        var loaded = new[] { Ws + "/src/Wpf/ViewModels/TaskTabViewModel.cs", Ws + "/src/Wpf/Views/TaskStripView.cs" };

        string ast = source.FormatPhase1TargetedExtendedAst(
            symbolMap,
            candidateFilePaths: loaded,
            fullyHydratedFilePaths: loaded,
            hydratedSourceText: "var engine = new SpecialCalculationEngine(); engine.Compute(1);",
            scopeFolderPatterns: new[] { "src/Wpf/ViewModels/**" });

        Assert.Contains("Compute(int factor) : int", ast);    // called dependency outside the scope: kept (read-only contract)
        Assert.Contains("Refresh() : void", ast);             // sibling inside the scope: kept
        Assert.DoesNotContain("DistantMethod", ast);           // sibling outside the scope: dropped
    }

    private static string ScopedInventory(bool? limit, IReadOnlyList<string>? scope)
    {
        var outlines = new List<FileSymbolOutline>
        {
            ClassFile(Ws + "/src/Proj/Core/Models/Target.cs", "Target"),
            ClassFile(Ws + "/src/Proj/Core/Services/Runner.cs", "Runner"),
            ClassFile(Ws + "/src/Proj/Core/Util/Helper.cs", "Helper"),
            ClassFile(Ws + "/src/Proj/Test/Cases/RunnerTests.cs", "RunnerTests"),
            ClassFile(Ws + "/src/Proj/Test/Fakes/FakeRunner.cs", "FakeRunner")
        };
        var symbolMap = new WorkspaceSymbolMapPayload(outlines, Ws);
        var source = new WorkspaceSymbolContextSource(null);
        var candidates = new[] { Ws + "/src/Proj/Core/Models/Target.cs" };

        string output = limit is { } flag
            ? source.FormatPhase1TargetedExtendedAst(symbolMap, candidates, scopeFolderPatterns: scope, limitInventoryToScope: flag)
            : source.FormatPhase1TargetedExtendedAst(symbolMap, candidates, scopeFolderPatterns: scope);

        const string header = "=== PROJECT FILE INVENTORY ===";
        int at = output.IndexOf(header, System.StringComparison.Ordinal);
        Assert.True(at >= 0, "The output has no file inventory section:" + System.Environment.NewLine + output);
        return output.Substring(at + header.Length);
    }

    // An absolute root on every OS: "C:/Workspace" is a relative path on Linux and macOS.
    private static readonly string Ws = OperatingSystem.IsWindows() ? "C:/Workspace" : "/Workspace";

    private static readonly string[] CoreScope = { "src/Proj/Core/**" };

    [Theory]
    [InlineData(null, true, false)]   // scope present, limit unset: only in-scope files are listed
    [InlineData(false, true, true)]   // scope present, limit off: every project file is listed
    [InlineData(false, false, true)]  // no scope, limit off: every project file is listed
    public void FormatPhase1TargetedExtendedAst_InventoryScope_ListsFilesPerLimitAndScope(bool? limit, bool withScope, bool expectTests)
    {
        string inventory = ScopedInventory(limit, withScope ? CoreScope : null);

        Assert.Equal(expectTests, inventory.Contains("Test"));
        Assert.Equal(expectTests, inventory.Contains("RunnerTests.cs"));
        Assert.Equal(expectTests, inventory.Contains("FakeRunner.cs"));
        Assert.Contains("Runner.cs", inventory);
        Assert.Contains("Helper.cs", inventory);
    }

    [Fact]
    public void FormatPhase1TargetedExtendedAst_WithTheLimitOnButNoScope_ListsEveryProjectFileInTheInventory()
    {
        string unlimited = ScopedInventory(limit: false, null);

        Assert.Contains("RunnerTests.cs", unlimited);
        Assert.Equal(unlimited, ScopedInventory(limit: true, null));
        Assert.Equal(unlimited, ScopedInventory(limit: true, System.Array.Empty<string>()));
    }
}
