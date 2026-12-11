using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Tests.Shared;
using WonderBuild.Core.Prompts;
using WonderBuild.Core.Orchestration.Schemas;

namespace WonderBuild.Core.Tests.Llm;

public class PromptLayoutComposerTests
{
    [Fact]
    public void Compose_BuildsDeterministicPrefixAndProof()
    {
        var ledger = new LedgerSnapshot(
            L0_SystemInstruction: "Expert software engineer.",
            L1_WorkspaceKnowledge: "Agents guidelines content."
        );

        var run = new RunSegment(
            R0_BaseContext: "Active file: MyService.cs\npublic class MyService { void Test() {} }"
        );

        var tail1 = new PhaseTail(
            UserPrompt: "Add a new method called Process()",
            OutputSpec: OrchestrationToolSpecs.SubmitChangeSet(TestPrompts.Catalog)
        );

        var tail2 = new PhaseTail(
            UserPrompt: "Add a new method called Process()",
            OutputSpec: OrchestrationToolSpecs.SubmitChangeSet(TestPrompts.Catalog)
        );

        var composed1 = PromptLayoutComposer.Compose(ledger, run, tail1);
        var composed2 = PromptLayoutComposer.Compose(ledger, run, tail2);

        // Byte and Hash Parity
        Assert.Equal(composed1.Proof.SessionPrefixBytes, composed2.Proof.SessionPrefixBytes);
        Assert.Equal(composed1.Proof.SessionPrefixHash, composed2.Proof.SessionPrefixHash);
        Assert.Equal(composed1.Proof.RunPrefixBytes, composed2.Proof.RunPrefixBytes);
        Assert.Equal(composed1.Proof.RunPrefixHash, composed2.Proof.RunPrefixHash);

        // Segments presence
        Assert.Equal(7, composed1.Composition.Segments.Count);
        Assert.Equal("T0", composed1.Composition.Segments[0].Id);
        Assert.Equal("L0", composed1.Composition.Segments[1].Id);
        Assert.Equal("L1", composed1.Composition.Segments[2].Id);
        Assert.Equal("H0", composed1.Composition.Segments[3].Id);
        Assert.Equal("RA", composed1.Composition.Segments[4].Id);
        Assert.Equal("RC", composed1.Composition.Segments[5].Id);
        Assert.Equal("T1", composed1.Composition.Segments[6].Id);

        // 4-Message Multi-Turn Layout with Explicit Breakpoint
        Assert.Equal(4, composed1.Messages.Count);
        Assert.Equal(WonderBuild.Core.Llm.LlmRole.System, composed1.Messages[0].Role);
        Assert.Equal(WonderBuild.Core.Llm.LlmRole.User, composed1.Messages[1].Role);
        Assert.True(composed1.Messages[1].IsCacheBreakpoint);
        Assert.Equal(WonderBuild.Core.Llm.LlmRole.Assistant, composed1.Messages[2].Role);
        Assert.Equal(WonderBuild.Core.Llm.LlmRole.User, composed1.Messages[3].Role);
        Assert.False(composed1.Messages[3].IsCacheBreakpoint);

        // Run context mutation test: R changing must NOT mutate SessionPrefixHash
        var mutatedRun = run with { R0_BaseContext = "Diff: +void NewMethod() {}" };
        var composedWithMutatedRun = PromptLayoutComposer.Compose(ledger, mutatedRun, tail1);
        Assert.Equal(composed1.Proof.SessionPrefixHash, composedWithMutatedRun.Proof.SessionPrefixHash);
    }

    [Fact]
    public void Compose_ExpectedCacheableTokens_RunToTheLastMarkedContextChunk()
    {
        var ledger = new LedgerSnapshot(L0_SystemInstruction: "System instruction.", L1_WorkspaceKnowledge: "Workspace knowledge.");
        var tail = new PhaseTail(UserPrompt: "Do the work", OutputDirective: "ROLE: Answer.");
        const string first = "first chunk of the run context";
        const string second = "second chunk of the run context, somewhat longer";
        const string third = "third chunk, after the last marker";

        int Expected(ContextChunks? chunks) => PromptLayoutComposer
            .Compose(ledger, new RunSegment(R0_BaseContext: $"{first}\n{second}\n{third}"), tail, contextChunks: chunks)
            .Composition.ExpectedCacheableTokens;

        int prefixOnly = Expected(null);
        int firstTokens = TokenEstimator.EstimateTokens(first);
        int secondTokens = TokenEstimator.EstimateTokens(second);
        int thirdTokens = TokenEstimator.EstimateTokens(third);
        var parts = new[] { first, second, third };

        Assert.Equal(prefixOnly + firstTokens + secondTokens + thirdTokens, Expected(new ContextChunks(parts)));
        // The second chunk's marker caches the unmarked first chunk before it; the third follows the last marker.
        Assert.Equal(prefixOnly + firstTokens + secondTokens, Expected(new ContextChunks(parts, Marked: new[] { false, true, false })));
        Assert.Equal(prefixOnly, Expected(new ContextChunks(parts, Marked: new[] { false, false, false })));
    }

    [Fact]
    public void Compose_ExpectedCacheableTokens_CountARunSegmentKeptInCacheParts()
    {
        var ledger = new LedgerSnapshot(L0_SystemInstruction: "System instruction.", L1_WorkspaceKnowledge: "Workspace knowledge.");
        var tail = new PhaseTail(UserPrompt: "Do the work", OutputDirective: "ROLE: Answer.");
        const string context = "hydrated files and outline of the run";

        int whole = PromptLayoutComposer.Compose(ledger, new RunSegment(R0_BaseContext: context), tail).Composition.ExpectedCacheableTokens;
        int inParts = PromptLayoutComposer.Compose(ledger, new RunSegment(R0_BaseContext: context, CacheParts: new[] { context }), tail)
            .Composition.ExpectedCacheableTokens;

        Assert.Equal(whole + TokenEstimator.EstimateTokens(context), inParts);
    }

    [Fact]
    public void Compose_PlacesStableRunContextBeforeVolatileJournal()
    {
        var ledger = new LedgerSnapshot(
            L0_SystemInstruction: "System instruction.",
            L1_WorkspaceKnowledge: string.Empty
        );

        var run = new RunSegment(
            R0_BaseContext: "STABLE_AST_OR_FILES",
            H0_ConversationJournal: "VOLATILE_JOURNAL_TURN_1"
        );
        var tail = new PhaseTail(
            UserPrompt: "Do the work",
            OutputSpec: OrchestrationToolSpecs.SubmitChangeSet(TestPrompts.Catalog),
            OutputDirective: "ROLE: Change-set design."
        );

        var composed = PromptLayoutComposer.Compose(ledger, run, tail);
        string content = composed.UserContent;

        int runIndex = content.IndexOf("STABLE_AST_OR_FILES", StringComparison.Ordinal);
        int journalIndex = content.IndexOf("VOLATILE_JOURNAL_TURN_1", StringComparison.Ordinal);
        int requestIndex = content.IndexOf("Request: Do the work", StringComparison.Ordinal);

        Assert.True(runIndex >= 0 && journalIndex >= 0 && requestIndex >= 0);
        Assert.True(runIndex < journalIndex, "Stable run context must precede the volatile journal so prefix caching can cover it.");
        Assert.True(journalIndex < requestIndex, "The request tail must remain the final content.");
    }

    [Fact]
    public void Compose_InJsonSchemaMode_NormalizesSegmentPercentagesTo100()
    {
        var ledger = new LedgerSnapshot(
            L0_SystemInstruction: "System instruction text.",
            L1_WorkspaceKnowledge: string.Empty
        );

        var run = new RunSegment(
            R0_BaseContext: "class OrderProcessingService { }",
            H0_ConversationJournal: "Previous conversation turn history."
        );

        var tail = new PhaseTail(
            UserPrompt: "Are you happy ?",
            OutputSpec: OrchestrationToolSpecs.SubmitChangeSet(TestPrompts.Catalog),
            OutputDirective: DesignPhase.BuildDesignDirective(TestPrompts.Catalog, isQuickMode: true)
        );

        // JSON Schema mode (supportsForcedTools: false) injects a large schema instruction into T1
        var composed = PromptLayoutComposer.Compose(ledger, run, tail, supportsForcedTools: false);

        double totalPercent = composed.Composition.Segments.Sum(s => s.PercentOfTotal);
        Assert.InRange(totalPercent, 99.5, 100.5);
        Assert.All(composed.Composition.Segments, s => Assert.InRange(s.PercentOfTotal, 0.0, 100.0));
    }

    [Fact]
    public void EvaluateCacheVerdict_ReturnsCorrectVerdicts()
    {
        var tracker = new WonderBuild.Core.Llm.PromptCache.PromptCacheLedger();

        // 1. Below 1024 tokens without actual cache hit
        var (verdictLow, _, isHitLow) = PromptLayoutComposer.EvaluateCacheVerdict("hash123", expectedCacheTokens: 500, actualCachedTokens: 0, isResponseReceived: true, tracker: tracker);
        Assert.False(isHitLow);
        Assert.Contains("BELOW PROVIDER CACHE THRESHOLD", verdictLow);

        // 2. Active Cache Hit
        var (verdictHit, _, isHit) = PromptLayoutComposer.EvaluateCacheVerdict("hash123", expectedCacheTokens: 2000, actualCachedTokens: 1800, isResponseReceived: true, tracker: tracker);
        Assert.True(isHit);
        Assert.Contains("ACTIVE CACHE HIT", verdictHit);

        // 3. First time seeing hash >= 1024 -> Warming
        var (verdictWarming, _, isHitWarming) = PromptLayoutComposer.EvaluateCacheVerdict("new_hash_456", expectedCacheTokens: 2500, actualCachedTokens: 0, isResponseReceived: true, tracker: tracker);
        Assert.False(isHitWarming);
        Assert.Contains("CACHE WARMING", verdictWarming);

        // 4. Commit hash, then compose next prompt (isResponseReceived = false) -> Awaiting Response
        tracker.CommitSessionPrefixHash("new_hash_456");
        var (verdictAwaiting, _, isHitAwaiting) = PromptLayoutComposer.EvaluateCacheVerdict("new_hash_456", expectedCacheTokens: 2500, actualCachedTokens: 0, isResponseReceived: false, tracker: tracker);
        Assert.False(isHitAwaiting);
        Assert.Contains("Awaiting Response", verdictAwaiting);

        // 5. Subsequent request with committed hash finishes with 0 tokens -> Miss / Evicted
        var (verdictEvicted, _, isHitEvicted) = PromptLayoutComposer.EvaluateCacheVerdict("new_hash_456", expectedCacheTokens: 2500, actualCachedTokens: 0, isResponseReceived: true, tracker: tracker);
        Assert.False(isHitEvicted);
        Assert.Contains("CACHE MISS / EVICTED", verdictEvicted);
    }

    [Fact]
    public void Compose_L0IsModeIndependent_SoModeSwitchesPreserveCachePrefix()
    {
        var ledger = new LedgerSnapshot(
            L0_SystemInstruction: PromptPayloadBuilder.BuildInvariantSystemInstruction(TestPrompts.Catalog),
            L1_WorkspaceKnowledge: string.Empty
        );

        var run = new RunSegment(R0_BaseContext: string.Empty);
        var quickTail = new PhaseTail(
            UserPrompt: "Fix formatting",
            OutputSpec: OrchestrationToolSpecs.SubmitChangeSet(TestPrompts.Catalog),
            OutputDirective: DesignPhase.BuildDesignDirective(TestPrompts.Catalog, isQuickMode: true)
        );
        var standardTail = new PhaseTail(
            UserPrompt: "Fix formatting",
            OutputSpec: OrchestrationToolSpecs.SubmitChangeSet(TestPrompts.Catalog),
            OutputDirective: DesignPhase.BuildDesignDirective(TestPrompts.Catalog, isQuickMode: false)
        );

        var quickComposed = PromptLayoutComposer.Compose(ledger, run, quickTail, supportsForcedTools: true);
        var standardComposed = PromptLayoutComposer.Compose(ledger, run, standardTail, supportsForcedTools: true);

        Assert.Equal(quickComposed.SystemInstruction, standardComposed.SystemInstruction);
        Assert.Equal(quickComposed.Proof.SessionPrefixHash, standardComposed.Proof.SessionPrefixHash);
        Assert.Contains("MODE: QUICK", quickComposed.UserContent);
        Assert.DoesNotContain("MODE: QUICK", standardComposed.UserContent);
    }

    [Fact]
    public void Compose_InAskMode_PlacesDirectiveBeforeUserPrompt()
    {
        var ledger = new LedgerSnapshot(
            L0_SystemInstruction: "System Instruction",
            L1_WorkspaceKnowledge: string.Empty
        );
        var run = new RunSegment(R0_BaseContext: string.Empty);
        var tail = new PhaseTail(
            UserPrompt: "What is this function doing?",
            OutputSpec: null,
            OutputDirective: "MODE: Conversational Consultation & Technical Explanation (Ask)."
        );

        var composed = PromptLayoutComposer.Compose(ledger, run, tail);

        int directiveIndex = composed.UserContent.IndexOf("MODE: Conversational Consultation & Technical Explanation (Ask).", StringComparison.Ordinal);
        int requestIndex = composed.UserContent.IndexOf("Request: What is this function doing?", StringComparison.Ordinal);

        Assert.True(directiveIndex >= 0);
        Assert.True(requestIndex >= 0);
        Assert.True(directiveIndex < requestIndex, "Directive must precede UserPrompt in Ask / Consultation mode.");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BuildDesignDirective_WhenTerminalPass_InjectsTerminalDirective(bool isQuickMode)
    {
        string standardDirective = DesignPhase.BuildDesignDirective(TestPrompts.Catalog, isQuickMode, isTerminalPass: false);
        string terminalDirective = DesignPhase.BuildDesignDirective(TestPrompts.Catalog, isQuickMode, isTerminalPass: true);

        Assert.DoesNotContain(TestPrompts.Catalog.Get(PromptIds.TaskPlanningTerminal), standardDirective);
        Assert.Contains(TestPrompts.Catalog.Get(PromptIds.TaskPlanningTerminal), terminalDirective);
        Assert.Contains("TERMINAL CHANGE-SET DIRECTIVE:", terminalDirective);
    }

    [Fact]
    public void BuildDesignDirective_WithAFolderScope_AddsTheScopeLineAfterTheRules()
    {
        string plain = DesignPhase.BuildDesignDirective(TestPrompts.Catalog, isQuickMode: false);
        string scoped = DesignPhase.BuildDesignDirective(TestPrompts.Catalog, isQuickMode: false, scopePatterns: new[] { "src/Core/**", "src/Ui/**" });

        Assert.DoesNotContain("SCOPE:", plain);
        Assert.Contains("SCOPE: the user limited this task to src/Core/**, src/Ui/**.", scoped);
        Assert.Contains("name the file and why in 'risks'", scoped);
        Assert.True(scoped.IndexOf("RULES:", StringComparison.Ordinal) < scoped.IndexOf("SCOPE:", StringComparison.Ordinal));
        Assert.Equal(plain, DesignPhase.BuildDesignDirective(TestPrompts.Catalog, isQuickMode: false, scopePatterns: Array.Empty<string>()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BuildDesignDirective_BugSet_AddsBugRulesAfterTaskRulesAndQuick(bool isQuickMode)
    {
        var prompts = TestPrompts.Catalog;
        string bugRules = prompts.Get(PromptIds.BugPlanning);
        string task = DesignPhase.BuildDesignDirective(prompts, isQuickMode);
        string bug = DesignPhase.BuildDesignDirective(prompts, isQuickMode, extraRulesId: TaskPromptSet.Bug.DesignExtraId);
        string bugTerminal = DesignPhase.BuildDesignDirective(prompts, isQuickMode, isTerminalPass: true, extraRulesId: TaskPromptSet.Bug.DesignExtraId);

        Assert.DoesNotContain(bugRules, task);
        Assert.StartsWith(task, bug, StringComparison.Ordinal);
        Assert.EndsWith(bugRules, bug, StringComparison.Ordinal);
        // The terminal directive (no more file requests) stays last, so it wins over the Bug rules' missing_files advice.
        Assert.True(bugTerminal.IndexOf(bugRules, StringComparison.Ordinal) < bugTerminal.IndexOf(prompts.Get(PromptIds.TaskPlanningTerminal), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PromptLayoutComposer_SendJsonSchemaInPrompt_ControlsSchemaInT1Segment(bool sendJsonSchemaInPrompt)
    {
        var composed = PromptLayoutComposer.Compose(
            new LedgerSnapshot(L0_SystemInstruction: "System prompt", L1_WorkspaceKnowledge: string.Empty),
            new RunSegment(R0_BaseContext: string.Empty),
            new PhaseTail(UserPrompt: "Generate code", OutputSpec: OrchestrationToolSpecs.SubmitChangeSet(TestPrompts.Catalog)),
            supportsForcedTools: false,
            actualCachedTokens: 0,
            phaseId: "Phase 1",
            phaseName: "Architectural Planning",
            sendJsonSchemaInPrompt: sendJsonSchemaInPrompt);

        var t1Segment = composed.Composition.Segments.First(s => s.Id == "T1");
        // The planner schema's "notes" property only reaches T1 when the schema is sent in the prompt.
        Assert.Equal(sendJsonSchemaInPrompt, t1Segment.Content.Contains("\"notes\"", StringComparison.Ordinal));
    }

    private const string SampleSystem = "Invariant system instructions.";
    private const string SampleKnowledge = "Project guidelines and workspace rules.";
    private const string SampleActiveFile = "File: Controller.cs\nclass Controller {}";

    [Fact]
    public void TaskAndAsk_ShareIdentical_SessionPrefixHashAndBreakpoint()
    {
        var ledgerTracker = new PromptCacheLedger();

        var ledger = new LedgerSnapshot(
            L0_SystemInstruction: SampleSystem,
            L1_WorkspaceKnowledge: SampleKnowledge,
            HashTracker: ledgerTracker
        );

        var runSegment = new RunSegment(
            R0_BaseContext: SampleActiveFile,
            H0_ConversationJournal: null
        );

        // 1. Compose Task prompt
        var taskTail = new PhaseTail(
            UserPrompt: "Add validation logic to Controller",
            OutputSpec: OrchestrationToolSpecs.SubmitChangeSet(TestPrompts.Catalog)
        );

        var taskComposed = PromptLayoutComposer.Compose(
            ledger,
            runSegment,
            taskTail,
            supportsForcedTools: true,
            actualCachedTokens: 0,
            phaseId: "Phase 1",
            phaseName: "Task Planning"
        );

        // 2. Compose Ask prompt
        var askTail = new PhaseTail(
            UserPrompt: "Explain how validation works here",
            OutputSpec: null,
            OutputDirective: "MODE: Conversational Consultation & Technical Explanation (Ask)."
        );

        var askComposed = PromptLayoutComposer.Compose(
            ledger,
            runSegment,
            askTail,
            supportsForcedTools: true,
            actualCachedTokens: 0,
            phaseId: "Ask",
            phaseName: "Ask: Consultation"
        );

        // Assert: Session Prefix Hash and Bytes are byte-for-byte identical
        Assert.Equal(taskComposed.Proof.SessionPrefixHash, askComposed.Proof.SessionPrefixHash);
        Assert.Equal(taskComposed.Proof.SessionPrefixBytes, askComposed.Proof.SessionPrefixBytes);
        Assert.Equal(taskComposed.Composition.ExpectedCacheableTokens, askComposed.Composition.ExpectedCacheableTokens);

        // Assert: Message array lengths and cache breakpoints match exactly
        Assert.Equal(taskComposed.Messages.Count, askComposed.Messages.Count);
        Assert.True(taskComposed.Messages[1].IsCacheBreakpoint);
        Assert.True(askComposed.Messages[1].IsCacheBreakpoint);
        Assert.Equal(taskComposed.Messages[0].Content, askComposed.Messages[0].Content);
        Assert.Equal(taskComposed.Messages[1].Content, askComposed.Messages[1].Content);
    }

    [Fact]
    public void EvaluateCacheVerdict_RecognizesHit_AndCommitsHash()
    {
        var ledgerTracker = new PromptCacheLedger();
        string testHash = "E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855";

        // Pre-response evaluation (cache warming)
        var preResult = PromptLayoutComposer.EvaluateCacheVerdict(
            testHash,
            expectedCacheTokens: 2048,
            actualCachedTokens: 0,
            isResponseReceived: false,
            tracker: ledgerTracker
        );
        Assert.False(preResult.IsHit);
        Assert.Contains("CACHE WARMING", preResult.Verdict);

        // Post-response evaluation with positive cached tokens (cache hit)
        var postResult = PromptLayoutComposer.EvaluateCacheVerdict(
            testHash,
            expectedCacheTokens: 2048,
            actualCachedTokens: 2048,
            isResponseReceived: true,
            tracker: ledgerTracker
        );
        Assert.True(postResult.IsHit);
        Assert.Contains("ACTIVE CACHE HIT", postResult.Verdict);

        // Verify hash was committed to ledger
        Assert.True(ledgerTracker.HasCommitted(testHash));
    }
}
