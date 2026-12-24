using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Pipelines.Stages;
using WonderBuild.Core.Orchestration.PromptCache.Sources;

namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

public sealed class KnowledgeDocumentsTests
{
    private const string Root = "C:/Workspace";
    private const string Knowledge = """
        === WORKSPACE KNOWLEDGE (CONTREPOINT.md) ===
        [File: CONTREPOINT.md]
        ```
        - docs/billing.md — read for invoice rules
        - [Styles](./docs/ui/styles.md): colors and spacing. See also docs\api.txt.
        - src/Core/Program.cs starts the app; settings are in appsettings.json
        ```
        ====================================================
        """;

    [Theory]
    [InlineData(Root + "/docs/billing.md", true)]
    [InlineData("docs/billing.md", true)]
    [InlineData("DOCS\\Billing.md", true)]
    [InlineData(Root + "/docs/ui/styles.md", true)] // a markdown link
    [InlineData(Root + "/docs/api.txt", true)]      // the end of a sentence
    [InlineData(Root + "/README.md", false)]        // a document nobody named
    [InlineData(Root + "/old/docs/billing.md", false)]
    [InlineData(Root + "/billing.md", false)]
    [InlineData(Root + "/src/Core/Program.cs", false)] // code and data are never rules
    [InlineData(Root + "/appsettings.json", false)]
    [InlineData(Root + "/CONTREPOINT.md", false)]   // always sent, in full
    public void Only_documents_the_knowledge_names_count(string path, bool expected)
    {
        var documents = KnowledgeDocuments.In(Knowledge, [Root]);

        Assert.Equal(expected, documents.IsDocument(path));
        Assert.Equal(path.EndsWith("CONTREPOINT.md", StringComparison.Ordinal), documents.IsAlwaysSent(path));
        Assert.False(KnowledgeDocuments.In("", [Root]).IsDocument(path));
    }

    [Fact]
    public void Documents_go_last_marked_as_rules_and_cut_and_other_files_stay_as_they_are()
    {
        string billing = new string('b', KnowledgeDocuments.MaxChars) + "TAIL";
        var files = new List<(string, string)>
        {
            (Root + "/docs/billing.md", billing), (Root + "/README.md", "readme"), (Root + "/src/A.cs", new string('a', 50_000)),
        };

        string context = WorkspaceHydrationPhase.Compose(files, [Root], KnowledgeDocuments.In(Knowledge, [Root])).ReplaceLineEndings("\n");

        Assert.Contains($"[File: docs/billing.md (first 16000 characters)]\n{KnowledgeDocuments.FollowNote}\n```\nbbb", context);
        Assert.Contains("[cut: the first 16000 of 16004 characters]", context);
        Assert.DoesNotContain("TAIL", context);
        Assert.Contains("[File: README.md]\n```\nreadme", context);
        Assert.Contains(new string('a', 50_000), context);
        Assert.True(context.IndexOf("docs/billing.md", StringComparison.Ordinal) > context.IndexOf("src/A.cs", StringComparison.Ordinal));
    }

    // Without the end of the file, code that replaces the whole document would delete what the model never saw.
    [Fact]
    public async Task A_document_a_change_edits_is_loaded_whole_though_its_start_was_read()
    {
        const string path = Root + "/docs/billing.md";
        string text = new string('b', KnowledgeDocuments.MaxChars) + "TAIL";
        var peripheral = new FakeEditorPeripheral
        {
            IsConnected = true,
            ReadFilesBatchHandler = (paths, _) => Task.FromResult<IReadOnlyList<(string FilePath, string Content)>>(paths.Select(p => (p, text)).ToList()),
        };
        var run = new PipelineRun(
            new LedgerSnapshot(L0_SystemInstruction: "sys", L1_WorkspaceKnowledge: Knowledge), new RunSegment(R0_BaseContext: "base"),
            "Update the invoice rules", attachments: null, AttachmentPhases.Default, reasoningEffort: null, scopePatterns: null,
            isQuickMode: false, precomputedPhase0Ast: null,
            new RunSettings([new ModelProviderConfig { ProfileName = "p" }], "p", false, MutationSynthesisMode.Parallel, false))
        {
            SymbolMap = new WorkspaceSymbolMapPayload([], Root, MatchedFileCount: 0) { ListedFiles = [path] },
        };
        var expander = new RunContextExpander(peripheral, new WorkspaceHydrationPhase(peripheral), new WorkspaceSymbolContextSource(peripheral), promptLedger: null);

        Assert.True(await expander.ExpandAsync(run, [path], CancellationToken.None));
        Assert.DoesNotContain("TAIL", run.RunSegment.R0_BaseContext);
        Assert.False(await expander.ExpandAsync(run, [path], CancellationToken.None)); // asked for again, it is loaded already

        Assert.True(await expander.ExpandAsync(run, [path], CancellationToken.None, whole: true));
        Assert.Contains("TAIL", run.RunSegment.R0_BaseContext);
        Assert.Equal([path], run.HydratedFiles);
        // Changes are checked against the whole file either way.
        Assert.Equal(text, Assert.Single(run.FileTexts.BaselinesFor([path], run.SymbolMap)).Text);
        Assert.False(await expander.ExpandAsync(run, [path], CancellationToken.None, whole: true));
    }
}
