using WonderBuild.Architecture;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Architecture.Llm;
using WonderBuild.Core.Prompts;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Architecture.Tests.Llm;

/// <summary>Refine Subsystems: a JSON reply (never a tool), one retry, an exact estimate and a validated apply.</summary>
public sealed class ArchSubsystemRefineServiceTests
{
    private static readonly ModelProviderConfig JsonProfile = new()
    {
        ProfileName = "JsonOnly",
        ProviderId = "openai",
        ModelName = "gpt-4o",
        ApiKey = "test-key",
        SupportsForcedToolChoice = false,
        SendJsonSchemaInPrompt = true
    };

    private static readonly ModelProviderConfig ForcedToolProfile = JsonProfile with { ProfileName = "ForcedTools", SupportsForcedToolChoice = true };

    private sealed record Call(ModelProviderConfig Profile, IReadOnlyList<LlmChatMessage> Messages, StructuredOutputSpec Output);

    private static ArchSubsystemRefineService ServiceReplying(List<Call> calls, params string[] replies) =>
        new((profile, _, messages, output, _) =>
        {
            calls.Add(new Call(profile, messages, output));
            string reply = replies[Math.Min(calls.Count, replies.Length) - 1];
            return Task.FromResult<(string, TokenUsageInfo?)>((reply, new TokenUsageInfo(100, 10)));
        }, TestPrompts.Catalog);

    private static ArchSubsystemNode Sub(string name, ArchSubsystemTier tier = ArchSubsystemTier.Primary, bool pinned = false) =>
        new($"sub:src/{name.ToLowerInvariant()}", name, $"{name} summary", new[] { $"src/{name}/**" }, $"src/{name}", tier, FileCount: 3, IsUserPinned: pinned);

    private static (WorkspaceArchitectureRecord Record, WorkspaceSymbolMapPayload Map) Workspace()
    {
        var subs = new[]
        {
            Sub("Acme.Core"), Sub("Acme.Core.Billing"), Sub("Acme.Ui.Web"), Sub("Acme.Ui.Admin", pinned: true),
            Sub("Acme.Infra.Db"), Sub("Acme.Contracts", ArchSubsystemTier.SharedFoundation)
        };
        var edges = new[]
        {
            new ArchSubsystemEdge("e1", subs[2].Id, subs[0].Id, 7, new[] { "Invoice", "Customer" }),
            new ArchSubsystemEdge("e2", subs[3].Id, subs[0].Id, 3, new[] { "Invoice" })
        };
        var map = new WorkspaceSymbolMapPayload(
            new[]
            {
                new FileSymbolOutline("src/Acme.Core/Invoice.cs", new[] { new OutlineSymbol("Invoice", "class", 1, 9) }),
                new FileSymbolOutline("src/Acme.Core/Ledger.cs", new[] { new OutlineSymbol("Ledger : ILedger", "class", 1, 9) })
            },
            WorkspaceRoot: "C:/Fake");
        var record = WorkspaceArchitectureRecord.Empty("ws") with { Subsystems = subs, SubsystemEdges = edges };
        return (record, map);
    }

    private const string ValidAnswer = """
        {"groups":[
          {"title":"Domain","summary":"Billing domain","memberIds":["sub:src/acme.core","sub:src/acme.core.billing"]},
          {"title":"Front ends","summary":"User interfaces","memberIds":["sub:src/acme.ui.web","sub:src/acme.ui.admin"]}
        ],"renames":[{"id":"sub:src/acme.core","title":"Billing Core","summary":"Invoices and ledgers"}]}
        """;

    [Fact]
    public async Task The_prompt_lists_every_primary_subsystem_with_its_types_and_neighbours_and_the_answer_applies()
    {
        var (record, map) = Workspace();
        var calls = new List<Call>();
        var service = ServiceReplying(calls, ValidAnswer);

        var result = await service.RefineAsync(record, map, JsonProfile, null);

        var call = Assert.Single(calls);
        Assert.Equal(TestPrompts.Catalog.Get(PromptIds.AskArchitectureRefine), call.Messages[0].Content);
        string prompt = call.Messages[1].Content;
        Assert.Contains("id: sub:src/acme.core | title: Acme.Core", prompt);
        Assert.Contains("types: Invoice, Customer, Ledger", prompt);
        Assert.Contains("used by: Acme.Ui.Web (7), Acme.Ui.Admin (3)", prompt);
        Assert.Contains("Acme.Ui.Admin (named by the user)", prompt);
        Assert.DoesNotContain("Acme.Contracts", prompt);

        var outcome = result.ApplyTo(record);
        Assert.Equal(2, outcome.AppliedGroups);
        Assert.Equal(1, outcome.AppliedRenames);
        Assert.All(outcome.Record.SubsystemGroups!, g => Assert.Equal(ArchSubsystemGroup.LlmSource, g.Source));
        Assert.Equal("Billing Core", outcome.Record.Subsystems.Single(s => s.Id == "sub:src/acme.core").Title);
    }

    [Fact]
    public async Task The_estimate_is_the_request_sent_for_every_profile()
    {
        var (record, map) = Workspace();
        var calls = new List<Call>();
        var service = ServiceReplying(calls, ValidAnswer);

        int jsonEstimate = service.EstimateRefineTokens(record, map, JsonProfile, null);
        int toolEstimate = service.EstimateRefineTokens(record, map, ForcedToolProfile, null);
        await service.RefineAsync(record, map, JsonProfile, null);
        await service.RefineAsync(record, map, ForcedToolProfile, null);

        Assert.Equal(TokenEstimator.EstimateTokens(StructuredOutputInstructions.AsSent(calls[0].Messages, calls[0].Profile, calls[0].Output, null)), jsonEstimate);
        Assert.Equal(TokenEstimator.EstimateTokens(StructuredOutputInstructions.AsSent(calls[1].Messages, calls[1].Profile, calls[1].Output, null)), toolEstimate);
        foreach (var c in calls)
        {
            Assert.False(StructuredOutputInstructions.UsesToolCall(c.Profile, c.Output, null));
            Assert.Equal(typeof(ArchRefineDraftSchema), c.Output.SchemaType);
        }
        // Deterministic input.
        Assert.Equal(calls[0].Messages[1].Content, calls[1].Messages[1].Content);
    }

    [Fact]
    public async Task A_malformed_answer_is_sent_back_once_and_a_second_rejection_throws()
    {
        var (record, map) = Workspace();
        var calls = new List<Call>();
        var service = ServiceReplying(calls, "Group Core with Billing.", ValidAnswer);

        var result = await service.RefineAsync(record, map, JsonProfile, null);

        Assert.Equal(2, calls.Count);
        string retryIntro = TestPrompts.Catalog.Format(PromptIds.AskArchitectureRefineRetry, ("error", "\u0001")).Split('\u0001')[0];
        Assert.DoesNotContain(retryIntro, calls[0].Messages[1].Content);
        Assert.Contains(retryIntro, calls[1].Messages[1].Content);
        Assert.StartsWith(calls[0].Messages[1].Content, calls[1].Messages[1].Content);
        Assert.Equal(2, result.Groups.Count);
        Assert.Equal(200, result.Usage?.InputTokens);

        var failing = ServiceReplying(new List<Call>(), "nope", """{"renames":[]}""");
        await Assert.ThrowsAsync<InvalidOperationException>(() => failing.RefineAsync(record, map, JsonProfile, null));
    }

    [Fact]
    public async Task Validation_drops_unknown_duplicate_and_non_primary_ids_singletons_and_protects_user_work()
    {
        var (record, map) = Workspace();
        var userGroup = new ArchSubsystemGroup("grp:mine", "Mine", null, new[] { "sub:src/acme.infra.db", "sub:src/acme.core.billing" }, IsUserEdited: true);
        record = record with { SubsystemGroups = new[] { userGroup } };

        var service = ServiceReplying(new List<Call>(), """
            {"groups":[
              {"title":"Everything","memberIds":["sub:src/acme.core","sub:nope","sub:src/acme.contracts","sub:src/acme.core.billing","sub:src/acme.ui.web"]},
              {"title":"Lonely","memberIds":["sub:src/acme.ui.admin","sub:src/acme.ui.web"]},
              {"title":"Dup","memberIds":["sub:src/acme.core","sub:src/acme.ui.admin"]}
            ],"renames":[{"id":"sub:src/acme.ui.admin","title":"Hacked"},{"id":"sub:ghost","title":"Ghost"},{"id":"sub:src/acme.ui.web","title":"Web App"}]}
            """);

        var result = await service.RefineAsync(record, map, JsonProfile, null);
        var outcome = result.ApplyTo(record);
        var groups = outcome.Record.SubsystemGroups!;

        Assert.Contains(groups, g => g == userGroup);
        var everything = groups.Single(g => g.Title == "Everything");
        Assert.Equal(new[] { "sub:src/acme.core", "sub:src/acme.ui.web" }, everything.MemberIds);
        Assert.DoesNotContain(groups, g => g.Title == "Lonely");      // web is taken: a singleton is dropped
        Assert.DoesNotContain(groups, g => g.Title == "Dup");         // core is taken: a singleton is dropped
        Assert.Equal(2, groups.Count);

        Assert.Equal("Acme.Ui.Admin", outcome.Record.Subsystems.Single(s => s.Id == "sub:src/acme.ui.admin").Title);
        Assert.Equal("Web App", outcome.Record.Subsystems.Single(s => s.Id == "sub:src/acme.ui.web").Title);
        Assert.Contains(outcome.Dropped, d => d.Contains("sub:nope"));
        Assert.Contains(outcome.Dropped, d => d.Contains("not a Primary"));
        Assert.Contains(outcome.Dropped, d => d.Contains("user-pinned"));

        // The fixed group is in the prompt.
        Assert.Contains("Fixed groups", ArchSubsystemRefineService.BuildUserPrompt(record, map));
    }

    [Fact]
    public void The_feature_leaves_the_tool_manifest_unchanged()
    {
        string[] original = { "request_workspace_files", "submit_change_set", "stage_synthesized_code", "stage_batch_synthesized_code", "submit_task_plan" };
        var all = WonderBuild.Core.Orchestration.Schemas.OrchestrationToolSpecs.All(TestPrompts.Catalog);
        Assert.Equal(original, all.Select(s => s.ToolName).ToArray());
        Assert.DoesNotContain(all, s => s.SchemaType == typeof(ArchRefineDraftSchema));

        WonderBuild.Core.Orchestration.Schemas.OrchestrationToolInitializer.Register(TestPrompts.Catalog);
        string manifest = WonderBuild.Core.Llm.Schemas.UnifiedToolRegistry.ToolsManifestJson;
        Assert.DoesNotContain(ArchSubsystemRefineService.OutputName, manifest);
        Assert.DoesNotContain("memberIds", manifest);
    }
}
