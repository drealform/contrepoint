using WonderBuild.Architecture;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Architecture.Llm;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Level1;
using WonderBuild.Core.Prompts;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Architecture.Tests.Llm;

/// <summary>Level 1 extraction and patch ask for a JSON reply (never a tool), with a bounded retry and an outline budget.</summary>
public sealed partial class ArchLevel1StructuredOutputTests
{
    [Fact]
    public void ParseDraft_SkipsNullArrayEntries_InsteadOfThrowing()
    {
        const string reply = """
            {"steps":[null,{"id":"step:a","title":"Validate","behaviorSummary":"checks","kind":"Step",
                "anchors":[null,{"relativeFilePath":"src/A.cs","symbolPath":"A.Run"}]}],
             "edges":[null],
             "portals":[null]}
            """;

        var (draft, error) = ArchLevel1ExtractionService.ParseDraft(reply);

        Assert.Null(error);
        var step = Assert.Single(draft!.Steps!);
        Assert.Single(step.Anchors!);
        Assert.Empty(draft.Edges!);
    }

    private static readonly ModelProviderConfig ForcedToolProfile = new()
    {
        ProfileName = "ForcedTools",
        ProviderId = "openai",
        ModelName = "gpt-4o",
        ApiKey = "test-key",
        SupportsForcedToolChoice = true
    };

    private static readonly ModelProviderConfig JsonProfile = new()
    {
        ProfileName = "JsonOnly",
        ProviderId = "openai",
        ModelName = "gpt-4o",
        ApiKey = "test-key",
        SupportsForcedToolChoice = false,
        SendJsonSchemaInPrompt = true
    };

    private const string ValidFlow = """
        {"steps":[{"id":"step:run","title":"Run","behaviorSummary":"Runs the service.","kind":"Step",
          "anchors":[{"relativeFilePath":"src/Core/Service.cs","symbolPath":"Service.Run"}]}],"edges":[],"portals":[]}
        """;

    private sealed record Call(ModelProviderConfig Profile, IReadOnlyList<LlmChatMessage> Messages, StructuredOutputSpec Output);

    private static (ArchSubsystemNode Subsystem, WorkspaceSymbolMapPayload Map, ArchSubsystemMembership Membership) SmallSubsystem()
    {
        var run = new OutlineSymbol("Run()", "method", 3, 5);
        var map = new WorkspaceSymbolMapPayload(
            new[] { new FileSymbolOutline("src/Core/Service.cs", new[] { new OutlineSymbol("Service", "class", 1, 6, new[] { run }) }) },
            WorkspaceRoot: "C:/Fake");
        var subsystem = new ArchSubsystemNode("sub:core", "Core", "Core services", new[] { "src/Core/**" }, "src/Core");
        return (subsystem, map, ArchSubsystemMembership.Build(new[] { subsystem }, map));
    }

    private static ArchLevel1ExtractionService ServiceReplying(List<Call> calls, params string[] replies) =>
        new((profile, _, messages, output, _) =>
        {
            calls.Add(new Call(profile, messages, output));
            string reply = replies[Math.Min(calls.Count, replies.Length) - 1];
            return Task.FromResult<(string, TokenUsageInfo?)>((reply, new TokenUsageInfo(100, 10)));
        }, TestPrompts.Catalog);

    [Fact]
    public async Task A_malformed_answer_is_sent_back_once_with_the_error_and_the_second_answer_is_used()
    {
        var (subsystem, map, membership) = SmallSubsystem();
        var calls = new List<Call>();
        var service = ServiceReplying(calls, "Sure! Here is the flow: steps are Run then Stop.", ValidFlow);

        var result = await service.ExtractAsync(subsystem, map, membership, JsonProfile, reasoningEffort: null, fileTextProvider: _ => "x");

        Assert.Equal(2, calls.Count);
        string retryIntro = TestPrompts.Catalog.Format(PromptIds.AskArchitectureRetry, ("error", "\u0001")).Split('\u0001')[0];
        Assert.DoesNotContain(retryIntro, calls[0].Messages[1].Content);
        Assert.Contains(retryIntro, calls[1].Messages[1].Content);
        Assert.Contains("could not be read", calls[1].Messages[1].Content);
        Assert.StartsWith(calls[0].Messages[1].Content, calls[1].Messages[1].Content);

        var step = Assert.Single(result.Graph.Steps);
        Assert.Equal("step:sub:core:run", step.Id);
        Assert.Equal(200, result.Usage?.InputTokens);
    }

    [Fact]
    public async Task A_flow_without_steps_or_with_an_unknown_kind_is_retried_and_a_second_rejection_throws()
    {
        var (subsystem, map, membership) = SmallSubsystem();
        var calls = new List<Call>();
        var service = ServiceReplying(calls,
            """{"steps":[],"edges":[]}""",
            """{"steps":[{"id":"step:a","title":"A","behaviorSummary":"a","kind":"Teleport","anchors":[]}],"edges":[]}""");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ExtractAsync(subsystem, map, membership, JsonProfile, reasoningEffort: null));

        Assert.Equal(ArchLevel1ExtractionService.MaxAttempts, calls.Count);
        Assert.Contains("no step", calls[1].Messages[1].Content);
        Assert.Contains("could not be read", error.Message);
    }

    [Fact]
    public async Task Map_the_rest_takes_an_empty_step_list_as_an_answer_without_a_retry()
    {
        var (subsystem, map, _) = SmallSubsystem();
        var mapped = subsystem with
        {
            Level1Graph = new ArchLevel1Graph("sub:core", new[] { new ArchStepNode("step:start", "sub:core", "Start", "Starts.") },
                Array.Empty<ArchStepEdge>(), MappedFiles: new[] { "src/Core/Service.cs" })
        };
        var calls = new List<Call>();
        var service = ServiceReplying(calls, """{"steps":[],"edges":[],"portals":[]}""", ValidFlow);

        var result = await service.ExtendAsync(mapped, new[] { "src/Core/Service.cs" }, map, JsonProfile, null, fileTextProvider: _ => "x");

        Assert.Single(calls);
        Assert.Empty(result.Added.Steps);
        Assert.Equal(new[] { "src/Core/Service.cs" }, result.Added.MappedFiles);
        // Nothing to add: the flow stays the same instance, with no new flow.
        Assert.Same(mapped.Level1Graph, ArchPatchReconciler.AppendLevel1(mapped.Level1Graph, result.Added));
    }

    [Fact]
    public async Task An_empty_rest_answer_over_the_budget_remembers_only_the_files_the_model_saw()
    {
        var (subsystem, map, _, _) = LargeSubsystem();
        var mapped = subsystem with
        {
            Level1Graph = new ArchLevel1Graph("sub:big", new[] { new ArchStepNode("step:start", "sub:big", "Start", "Starts.") },
                Array.Empty<ArchStepEdge>())
        };
        var files = map.Outlines.Select(o => o.FilePath).ToList();
        var result = await ServiceReplying(new List<Call>(), """{"steps":[],"edges":[],"portals":[]}""")
            .ExtendAsync(mapped, files, map, JsonProfile, null, fileTextProvider: _ => "x");

        // The budget sent some files as paths only: the model never saw their code.
        var pathOnly = Assert.IsAssignableFrom<IReadOnlyList<string>>(result.PathOnlyFiles);
        Assert.NotEmpty(pathOnly);
        var sent = files.Select(f => new ArchCheckedFile(f, "h")).ToList();
        var seen = result.Seen(sent);
        Assert.Equal(files.Count - pathOnly.Count, seen.Count);
        Assert.DoesNotContain(seen, f => pathOnly.Contains(f.RelativeFilePath, StringComparer.OrdinalIgnoreCase));

        // Recorded as no-step files: only those the model saw.
        var answered = ArchPatchReconciler.AppendLevel1(mapped.Level1Graph!, result.Added, seen);
        Assert.Equal(seen.Count, answered.NoStepFiles!.Count);
    }

    [Fact]
    public async Task Map_the_rest_returns_only_the_new_steps_not_a_merged_flow()
    {
        var (subsystem, map, _) = SmallSubsystem();
        var mapped = subsystem with
        {
            Level1Graph = new ArchLevel1Graph("sub:core", new[] { new ArchStepNode("step:start", "sub:core", "Start", "Starts.") },
                Array.Empty<ArchStepEdge>(), MappedFiles: new[] { "src/Core/Service.cs" })
        };
        var calls = new List<Call>();

        var result = await ServiceReplying(calls, ValidFlow)
            .ExtendAsync(mapped, new[] { "src/Core/Service.cs" }, map, JsonProfile, null, fileTextProvider: _ => "x");

        Assert.Equal("step:sub:core:run", Assert.Single(result.Added.Steps).Id);
    }

    [Fact]
    public async Task Patch_retries_a_malformed_answer_too()
    {
        var (subsystem, map, membership) = SmallSubsystem();
        var calls = new List<Call>();
        var service = ServiceReplying(calls, "{\"steps\": [", ValidFlow);

        var result = await service.PatchAsync(subsystem, new[] { "src/Core/Service.cs" }, map, membership, JsonProfile, null, fileTextProvider: _ => "x");

        Assert.Equal(2, calls.Count);
        Assert.Single(result.Graph.Steps);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Map_and_update_drop_an_anchor_in_another_projects_file_and_keep_its_step(bool update)
    {
        var (subsystem, map, _) = SmallSubsystem();
        var other = new FileSymbolOutline("src/Other/Log.cs", new[] { new OutlineSymbol("Log", "class", 1, 6) });
        map = map with { Outlines = map.Outlines.Append(other).ToList() };
        var neighbor = new ArchSubsystemNode("sub:other", "Other", "Other services", new[] { "src/Other/**" }, "src/Other");
        var membership = ArchSubsystemMembership.Build(new[] { subsystem, neighbor }, map);
        var service = ServiceReplying(new List<Call>(), """
            {"steps":[
                {"id":"step:run","title":"Run","behaviorSummary":"r","kind":"Step","anchors":[
                    {"relativeFilePath":"src/Other/Log.cs","symbolPath":"Log"},{"relativeFilePath":"src/Core/Service.cs","symbolPath":"Service.Run"}]},
                {"id":"step:log","title":"Log","behaviorSummary":"l","kind":"Step","anchors":[{"relativeFilePath":"src/Other/Log.cs","symbolPath":"Log"}]}],
             "edges":[{"sourceStepId":"step:run","targetStepId":"step:log"}],"portals":[]}
            """);

        var result = update
            ? await service.PatchAsync(subsystem, new[] { "src/Core/Service.cs" }, map, membership, JsonProfile, null, fileTextProvider: _ => "x")
            : await service.ExtractAsync(subsystem, map, membership, JsonProfile, null, fileTextProvider: _ => "x");

        Assert.Equal(2, result.Graph.Steps.Count);
        Assert.Single(result.Graph.Edges);
        Assert.Equal("src/Core/Service.cs", Assert.Single(result.Graph.Steps[0].SafeAnchors).RelativeFilePath);
        Assert.Empty(result.Graph.Steps[1].SafeAnchors);
        Assert.Equal(2, result.RejectedAnchors.Count);
    }

    [Fact]
    public async Task An_update_shows_the_model_the_links_to_other_projects_so_an_unchanged_answer_keeps_them()
    {
        var (subsystem, map, membership) = SmallSubsystem();
        var mapped = subsystem with
        {
            Level1Graph = new ArchLevel1Graph("sub:core",
                new[] { new ArchStepNode("step:sub:core:run", "sub:core", "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Service.cs", "Service.Run", "method", string.Empty) }) },
                Array.Empty<ArchStepEdge>(),
                Portals: new[]
                {
                    new ArchExternalPortal("portal:sub:core:1", "sub:ui", "step:sub:ui:show", "UI \u25b8 Show", FromStepId: "step:sub:core:run"),
                    new ArchExternalPortal("portal:sub:core:2", "sub:cli", null, "CLI \u25b8 Start", IsIncoming: true)
                })
        };
        // A model that changes nothing: it returns the flow it was sent.
        string sent = string.Empty;
        var service = new ArchLevel1ExtractionService((_, _, messages, _, _) =>
        {
            sent = messages[1].Content.Split('\n').Single(l => l.StartsWith("{\"steps\"", StringComparison.Ordinal)).Trim();
            return Task.FromResult<(string, TokenUsageInfo?)>((sent, null));
        }, TestPrompts.Catalog);

        var result = await service.PatchAsync(mapped, new[] { "src/Core/Service.cs" }, map, membership, JsonProfile, null, fileTextProvider: _ => "x");

        Assert.Equal(mapped.Level1Graph!.Portals, ArchPatchReconciler.MergeLevel1(mapped.Level1Graph, result.Graph).Portals);
        Assert.Contains("\"fromStepId\":\"step:run\"", sent); // the short ids, as for the steps
    }

    [Fact]
    public async Task An_update_asks_for_every_step_that_still_holds()
    {
        var (subsystem, map, membership) = SmallSubsystem();
        var calls = new List<Call>();

        await ServiceReplying(calls, ValidFlow)
            .PatchAsync(subsystem, new[] { "src/Core/Service.cs" }, map, membership, JsonProfile, null, fileTextProvider: _ => "x");

        // The merge removes a step the answer leaves out (ArchPatchReconciler.MergeLevel1), so the model has to know.
        Assert.Contains("a step you leave out is removed", calls[0].Messages[1].Content);
    }

    [Fact]
    public async Task Every_profile_gets_the_json_instruction_with_the_schema_and_no_tool_call()
    {
        var (subsystem, map, membership) = SmallSubsystem();
        var calls = new List<Call>();
        var service = ServiceReplying(calls, ValidFlow);

        await service.ExtractAsync(subsystem, map, membership, ForcedToolProfile, reasoningEffort: null, fileTextProvider: _ => "x");
        await service.ExtractAsync(subsystem, map, membership, JsonProfile, reasoningEffort: null, fileTextProvider: _ => "x");

        var spec = calls[0].Output;
        Assert.Equal(typeof(ArchLevel1DraftSchema), spec.SchemaType);
        var stepSchema = spec.Schema.GetProperty("properties").GetProperty("steps").GetProperty("items").GetProperty("properties");
        Assert.Equal(TestPrompts.Catalog.Get(PromptIds.SchemaArchStepSummary), stepSchema.GetProperty("behaviorSummary").GetProperty("description").GetString());
        Assert.Equal(
            Enum.GetNames<ArchDraftStepKind>(),
            stepSchema.GetProperty("kind").GetProperty("enum").EnumerateArray().Select(e => e.GetString()).ToArray());

        // The service sends no output instruction itself; the transport adds the JSON one for the profile it is given.
        string system = calls[0].Messages[0].Content;
        Assert.Equal(TestPrompts.Catalog.Get(PromptIds.AskArchitectureExtract), system);
        Assert.DoesNotContain("\"steps\"", system);

        Assert.Equal(ForcedToolProfile.ProfileName, calls[0].Profile.ProfileName);
        foreach (var call in calls)
        {
            Assert.False(call.Profile.UsesForcedToolChoice(null));
            Assert.False(StructuredOutputInstructions.UsesToolCall(call.Profile, call.Output, null));
            string sent = StructuredOutputInstructions.AsSent(call.Messages, call.Profile, call.Output, null)[^1].Content;
            Assert.EndsWith(StructuredOutputInstructions.BuildJsonInstruction(call.Output, includeEscapingDirective: true), sent);
            Assert.Contains(call.Output.Schema.GetRawText(), sent);
            Assert.DoesNotContain(StructuredOutputInstructions.BuildToolInstruction(call.Output), sent);
        }
    }

    [Fact]
    public void The_feature_leaves_the_tool_manifest_and_the_system_prompts_unchanged()
    {
        string[] original = { "request_workspace_files", "submit_change_set", "stage_synthesized_code", "stage_batch_synthesized_code", "submit_task_plan" };

        var all = WonderBuild.Core.Orchestration.Schemas.OrchestrationToolSpecs.All(TestPrompts.Catalog);
        Assert.Equal(original, all.Select(s => s.ToolName).ToArray());
        Assert.DoesNotContain(all, s => s.SchemaType == typeof(ArchLevel1DraftSchema));

        WonderBuild.Core.Orchestration.Schemas.OrchestrationToolInitializer.Register(TestPrompts.Catalog);
        Assert.Equal(original, WonderBuild.Core.Llm.Schemas.UnifiedToolRegistry.AllSpecs.Select(s => s.ToolName).ToArray());
        string manifest = WonderBuild.Core.Llm.Schemas.UnifiedToolRegistry.ToolsManifestJson;
        Assert.DoesNotContain(ArchLevel1ExtractionService.OutputName, manifest);
        Assert.DoesNotContain("behaviorSummary", manifest);

        // L0 and the tool descriptions live in system.md; no prompt of this feature is there.
        Assert.DoesNotContain(PromptDefinitions.All, d => d.FileName == PromptDefinitions.SystemFile && d.Id.Contains("arch", StringComparison.Ordinal));
        Assert.DoesNotContain(TestPrompts.Catalog.Get(PromptIds.SystemInstruction), "architecture", StringComparison.OrdinalIgnoreCase);
    }

    private static readonly Lazy<(ArchSubsystemNode Subsystem, WorkspaceSymbolMapPayload Map, ArchSubsystemMembership Membership, ArchSubsystemEdge Edge)> CachedLargeSubsystem = new(() =>
    {
        var outlines = new List<FileSymbolOutline>();
        for (int i = 0; i < 300; i++)
        {
            var methods = Enumerable.Range(0, 25)
                .Select(j => new OutlineSymbol($"Handle{j}(string requestPayloadParameter{i}x{j}, CancellationToken cancellationToken)", "method", j + 2, j + 2))
                .ToList();
            outlines.Add(new FileSymbolOutline($"src/Big/Svc{i:D4}.cs", new[] { new OutlineSymbol($"Svc{i:D4}", "class", 1, 40, methods) }));
        }

        var map = new WorkspaceSymbolMapPayload(outlines, WorkspaceRoot: "C:/Fake");
        var subsystem = new ArchSubsystemNode("sub:big", "Big", "A large subsystem", new[] { "src/Big/**" }, "src/Big");
        var edge = new ArchSubsystemEdge("edge:big-other", "sub:big", "sub:other", ReferencedContracts: new[] { "Svc0299" });
        return (subsystem, map, ArchSubsystemMembership.Build(new[] { subsystem }, map), edge);
    });

    private static (ArchSubsystemNode Subsystem, WorkspaceSymbolMapPayload Map, ArchSubsystemMembership Membership, ArchSubsystemEdge Edge) LargeSubsystem() =>
        CachedLargeSubsystem.Value;

    [Fact]
    public async Task An_oversized_outline_is_cut_to_the_budget_and_the_estimate_is_the_sent_request()
    {
        var (subsystem, map, membership, edge) = LargeSubsystem();
        var neighbors = new[] { edge };
        string fullOutline = WorkspaceSymbolFormatter.FormatOutlines(map.Outlines, "=== SUBSYSTEM OUTLINE: Big ===", map.WorkspaceRoot, map.WorkspaceRoots, AstDetailLevel.Extended);
        Assert.True(TokenEstimator.EstimateTokens(fullOutline) > 3 * ArchMapTuning.MapTokenBudget);

        var calls = new List<Call>();
        var service = ServiceReplying(calls, ValidFlow);
        int jsonEstimate = service.EstimateExtractionTokens(subsystem, map, membership, neighbors, JsonProfile, null);
        int toolEstimate = service.EstimateExtractionTokens(subsystem, map, membership, neighbors, ForcedToolProfile, null);

        await service.ExtractAsync(subsystem, map, membership, JsonProfile, null, neighbors);
        await service.ExtractAsync(subsystem, map, membership, ForcedToolProfile, null, neighbors);

        Assert.Equal(TokenEstimator.EstimateTokens(StructuredOutputInstructions.AsSent(calls[0].Messages, calls[0].Profile, calls[0].Output, null)), jsonEstimate);
        Assert.Equal(TokenEstimator.EstimateTokens(StructuredOutputInstructions.AsSent(calls[1].Messages, calls[1].Profile, calls[1].Output, null)), toolEstimate);
        Assert.Equal(jsonEstimate, toolEstimate);

        string prompt = calls[0].Messages[1].Content;
        string outline = prompt[prompt.IndexOf("=== SUBSYSTEM OUTLINE", StringComparison.Ordinal)..];
        Assert.True(TokenEstimator.EstimateTokens(outline) <= ArchMapTuning.MapTokenBudget);
        Assert.True(TokenEstimator.EstimateTokens(prompt) < 2 * ArchMapTuning.MapTokenBudget);

        // The prompt says the outline is cut; the contract's file keeps its signatures; every file is still named.
        Assert.Contains($"{ArchMapTuning.MapTokenBudget}", prompt);
        Assert.Contains(ArchLevel1ExtractionService.NameOnlySectionHeader, prompt);
        Assert.Contains("requestPayloadParameter299x0", prompt);
        Assert.All(Enumerable.Range(0, 300), i => Assert.Contains($"Svc{i:D4}", prompt));

        // Deterministic: the same input gives the same request.
        Assert.Equal(calls[0].Messages[1].Content, calls[1].Messages[1].Content);
    }

    [Fact]
    public void A_budgeted_outline_has_extended_packed_and_path_only_files()
    {
        var (_, map, _, edge) = LargeSubsystem();

        var outline = ArchLevel1ExtractionService.FormatBudgetedOutline(
            map.Outlines, "=== SUBSYSTEM OUTLINE: Big ===", map, edge.ReferencedContracts!, ArchMapTuning.MapTokenBudget);

        Assert.True(outline.IsTrimmed);
        Assert.True(outline.ReducedFiles > 0);
        Assert.True(outline.NameOnlyFiles > 0);
        Assert.True(outline.ReducedFiles + outline.NameOnlyFiles < 300);
        Assert.Contains("Handle0()", outline.Text);
        Assert.Equal(outline.NameOnlyFiles, outline.PathOnlyFiles!.Count);
    }

    [Fact]
    public void A_cut_outline_keeps_the_signatures_of_behavior_files_before_files_of_records()
    {
        // Many files of records (many types each) and one orchestrator (one class, many methods) whose path sorts last.
        var outlines = new List<FileSymbolOutline>();
        for (int i = 0; i < 150; i++)
        {
            var records = Enumerable.Range(0, 8)
                .Select(j => new OutlineSymbol($"Dto{i:D3}x{j}", "record", j * 6 + 1, j * 6 + 5,
                    Enumerable.Range(0, 4).Select(k => new OutlineSymbol($"SomeLongPropertyName{k}", "property", j * 6 + 2 + k, j * 6 + 2 + k)).ToList()))
                .ToList();
            outlines.Add(new FileSymbolOutline($"src/Big/Models/Dtos{i:D3}.cs", records));
        }

        var methods = Enumerable.Range(0, 20)
            .Select(j => new OutlineSymbol($"Step{j}(string orchestratorParameter{j}, CancellationToken cancellationToken)", "method", j + 2, j + 2))
            .ToList();
        outlines.Add(new FileSymbolOutline("src/Big/Zz/RunCoordinator.cs", new[] { new OutlineSymbol("RunCoordinator", "class", 1, 40, methods) }));
        var map = new WorkspaceSymbolMapPayload(outlines, WorkspaceRoot: "C:/Fake");

        var outline = ArchLevel1ExtractionService.FormatBudgetedOutline(
            map.Outlines, "=== SUBSYSTEM OUTLINE: Big ===", map, Array.Empty<string>(), ArchMapTuning.MapTokenBudget);

        Assert.True(outline.IsTrimmed);
        Assert.Contains("orchestratorParameter19", outline.Text);
    }

    [Fact]
    public async Task A_large_subsystem_is_mapped_as_several_flows_and_a_small_one_as_one()
    {
        string flowsIntro = TestPrompts.Catalog.Format(PromptIds.AskArchitectureFlows, ("files", "\u0001")).Split('\u0001')[0];
        const string twoFlows = """
            {"steps":[
              {"id":"step:a","title":"Start","behaviorSummary":"s","kind":"Step","anchors":[],"flow":"Run pipeline"},
              {"id":"step:b","title":"Draft","behaviorSummary":"d","kind":"Step","anchors":[],"flow":"Plan drafting"},
              {"id":"step:c","title":"Finish","behaviorSummary":"f","kind":"Step","anchors":[],"flow":"run pipeline"}],
             "edges":[{"sourceStepId":"step:b","targetStepId":"step:a"}],"portals":[]}
            """;

        var (big, bigMap, bigMembership, _) = LargeSubsystem();
        var calls = new List<Call>();
        var result = await ServiceReplying(calls, twoFlows).ExtractAsync(big, bigMap, bigMembership, JsonProfile, null);
        Assert.Contains(flowsIntro, calls[0].Messages[1].Content);
        Assert.Contains("(300 files)", calls[0].Messages[1].Content);
        Assert.Equal(new[] { "Run pipeline", "Plan drafting" }, result.Graph.SafeFlows.Select(f => f.Title));
        var run = result.Graph.SafeFlows[0].Id;
        Assert.Equal(new[] { run, result.Graph.SafeFlows[1].Id, run }, result.Graph.Steps.Select(s => s.FlowId));

        var (small, smallMap, smallMembership) = SmallSubsystem();
        var smallCalls = new List<Call>();
        await ServiceReplying(smallCalls, ValidFlow).ExtractAsync(small, smallMap, smallMembership, JsonProfile, null, fileTextProvider: _ => "x");
        Assert.DoesNotContain(flowsIntro, smallCalls[0].Messages[1].Content);
    }

    [Fact]
    public void A_single_flow_title_leaves_the_graph_as_one_flow_and_an_update_keeps_each_steps_flow()
    {
        var one = ArchPatchReconciler.MergeLevel1(null, new ArchLevel1Graph("sub:core",
            new[] { new ArchStepNode("step:a", "sub:core", "A", "a", FlowId: "flow:x") }, Array.Empty<ArchStepEdge>(),
            Flows: new[] { new ArchLevel1Flow("flow:x", "X") }));
        Assert.Null(one.Flows);
        Assert.Null(one.Steps[0].FlowId);

        var flows = new[] { new ArchLevel1Flow("flow:run", "Run"), new ArchLevel1Flow("flow:plan", "Plan") };
        var existing = new ArchLevel1Graph("sub:core",
            new[]
            {
                new ArchStepNode("step:a", "sub:core", "A", "a", FlowId: "flow:run"),
                new ArchStepNode("step:b", "sub:core", "B", "b", FlowId: "flow:plan")
            },
            Array.Empty<ArchStepEdge>(), Flows: flows);
        // The update names no flow for A, moves B into a new flow, and adds C to Run.
        var incoming = new ArchLevel1Graph("sub:core",
            new[]
            {
                new ArchStepNode("step:a", "sub:core", "A", "a"),
                new ArchStepNode("step:b", "sub:core", "B", "b", FlowId: "flow:review"),
                new ArchStepNode("step:c", "sub:core", "C", "c", FlowId: "flow:run")
            },
            Array.Empty<ArchStepEdge>(), Flows: new[] { new ArchLevel1Flow("flow:review", "Review"), new ArchLevel1Flow("flow:run", "Run") });

        var merged = ArchPatchReconciler.MergeLevel1(existing, incoming);

        Assert.Equal(new[] { "flow:run", "flow:review", "flow:run" }, merged.Steps.Select(s => s.FlowId));
        Assert.Equal(new[] { "Run", "Review" }, merged.SafeFlows.Select(f => f.Title)); // Plan is no longer used
    }

    [Fact]
    public void A_small_outline_is_sent_whole_without_a_note()
    {
        var (subsystem, map, membership) = SmallSubsystem();

        var outline = ArchLevel1ExtractionService.FormatBudgetedOutline(
            map.Outlines, "=== SUBSYSTEM OUTLINE: Core ===", map, Array.Empty<string>(), ArchMapTuning.MapTokenBudget);

        Assert.False(outline.IsTrimmed);
        Assert.Equal(
            WorkspaceSymbolFormatter.FormatOutlines(map.Outlines, "=== SUBSYSTEM OUTLINE: Core ===", map.WorkspaceRoot, map.WorkspaceRoots, AstDetailLevel.Extended),
            outline.Text);
        Assert.True(new ArchLevel1ExtractionService((_, _, _, _, _) => throw new InvalidOperationException(), TestPrompts.Catalog)
            .EstimateExtractionTokens(subsystem, map, membership) > 50);
    }

    [Fact]
    public void RunsInParallel_IsParsed_KeptByValidator_AndMarkedInDisplayLabel()
    {
        const string reply = """
            {"steps":[
                {"id":"step:a","title":"Save","behaviorSummary":"saves","kind":"Step","anchors":[{"relativeFilePath":"src/A.cs","symbolPath":"A.Save"}]},
                {"id":"step:b","title":"Index","behaviorSummary":"indexes","kind":"Step","anchors":[{"relativeFilePath":"src/A.cs","symbolPath":"A.Index"}]},
                {"id":"step:c","title":"Report","behaviorSummary":"reports","kind":"Step","anchors":[{"relativeFilePath":"src/A.cs","symbolPath":"A.Report"}]}],
             "edges":[
                {"sourceStepId":"step:a","targetStepId":"step:b","conditionLabel":"fire-and-forget","runsInParallel":true},
                {"sourceStepId":"step:a","targetStepId":"step:c"}]}
            """;
        var (draft, error) = ArchLevel1ExtractionService.ParseDraft(reply);
        Assert.Null(error);

        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/A.cs", new[]
            {
                new OutlineSymbol("A", "class", 1, 12, new[]
                {
                    new OutlineSymbol("Save", "method", 2, 4), new OutlineSymbol("Index", "method", 5, 7), new OutlineSymbol("Report", "method", 8, 10)
                })
            })
        });
        var result = ArchAnchorValidator.ValidateAndBuild("sub:core", draft!, map, new[] { "src/A.cs" }, "abc1234", "main", _ => null);

        var parallel = Assert.Single(result.Graph.Edges, e => e.TargetStepId == "step:sub:core:b");
        Assert.True(parallel.IsParallel);
        Assert.Equal("fire-and-forget", parallel.ConditionLabel);
        Assert.False(Assert.Single(result.Graph.Edges, e => e.TargetStepId == "step:sub:core:c").IsParallel);

        Assert.Equal("on save", ArchStepEdge.DisplayLabelOf("on save", isParallel: false));
        Assert.Equal(string.Empty, ArchStepEdge.DisplayLabelOf(null, isParallel: false));
        Assert.Equal($"{ArchStepEdge.ParallelMark} on save", ArchStepEdge.DisplayLabelOf("on save", isParallel: true));
        Assert.Equal(ArchStepEdge.ParallelMark, ArchStepEdge.DisplayLabelOf(" ", isParallel: true));
    }
}
