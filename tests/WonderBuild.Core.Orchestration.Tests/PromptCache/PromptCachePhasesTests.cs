using System;
using System.Linq;
using System.Text.Json;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Llm.Providers;
using WonderBuild.Core.Orchestration.PromptCache;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Pipelines.Stages;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Core.Orchestration.Tests.PromptCache;

/// <summary>Prompt cache across phases: Cache A (outline chunks), Cache B (run context parts), the Claude client.</summary>
public class PromptCachePhasesTests
{
    private const string Outline =
        "=== WORKSPACE SYMBOL OUTLINE (PHASE 0 LEAN) ===\n" +
        "Legend: [path] then the file's symbols.\n" +
        "[src/A.cs]\n  class A\n    Run()\n" +
        "[src/B.cs]\n  class B\n    Stop()\n" +
        "[src/C.cs]\n  class C\n    Go()\n" +
        "================================================";

    private static readonly LedgerSnapshot Ledger = new(
        L0_SystemInstruction: "System instruction.",
        L1_WorkspaceKnowledge: "Workspace knowledge.");

    private static PhaseTail Tail() =>
        new(UserPrompt: "Do the work", OutputSpec: OrchestrationToolSpecs.SubmitChangeSet(TestPrompts.Catalog));

    // --- Settings off: the layout of today ---

    [Fact]
    public void Without_chunks_or_parts_the_layout_is_unchanged()
    {
        var run = new RunSegment(R0_BaseContext: "RUN CONTEXT", H0_ConversationJournal: "JOURNAL");

        var composed = PromptLayoutComposer.Compose(Ledger, run, Tail());

        Assert.Equal(4, composed.Messages.Count);
        Assert.Equal(new LlmChatMessage(LlmRole.System, "System instruction."), composed.Messages[0]);
        Assert.Equal(new LlmChatMessage(LlmRole.User, "Workspace knowledge.", IsCacheBreakpoint: true), composed.Messages[1]);
        Assert.Equal(new LlmChatMessage(LlmRole.Assistant, "Workspace baseline loaded. Ready for task context."), composed.Messages[2]);
        Assert.StartsWith("RUN CONTEXT\n\nJOURNAL\n\nRequest: Do the work", composed.Messages[3].Content);
        Assert.False(composed.Messages[3].IsCacheBreakpoint);
        Assert.DoesNotContain(composed.Messages, m => m.LongCacheLifetime);
    }

    // --- Cache A: outline chunks ---

    [Fact]
    public void Chunks_are_cut_only_before_entries_and_join_back_to_the_outline()
    {
        var chunks = DiscoveryOutlineChunker.Chunk(Outline, chunkTokens: 12);

        Assert.True(chunks.Count > 1);
        Assert.Equal(Outline, string.Join("\n", chunks));
        Assert.StartsWith("=== WORKSPACE SYMBOL OUTLINE", chunks[0]);
        Assert.All(chunks.Skip(1).SkipLast(1), c => Assert.StartsWith("[", c));
        Assert.Matches("^=+$", chunks[^1]);
    }

    private const string Header = "=== WORKSPACE SYMBOL OUTLINE (PHASE 0 LEAN) ===\nLegend: [path] then the file's symbols.";
    private const string Closing = "================================================";

    private static string OutlineOf(params string[] files) =>
        Header + "\n" + string.Join("\n", files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .Select(f => $"[{f}]\n  class {System.IO.Path.GetFileNameWithoutExtension(f)}\n    Run()")) + "\n" + Closing;

    // 60 files: the updates header alone is ~5% of them, so a few updates stay under the 20% reset.
    private static readonly string[] Files = Enumerable.Range(0, 60).Select(i => $"src/F{i:00}.cs").ToArray();

    private static ArrangedOutline Next(string outline, ArrangedOutline previous, int minutes = 5) =>
        DiscoveryOutlineChunker.Arrange(outline, previous.Order, previous.Order.At.AddMinutes(minutes), chunkTokens: 30);

    private static ArrangedOutline First() => DiscoveryOutlineChunker.Arrange(OutlineOf(Files), null, DateTimeOffset.UtcNow, chunkTokens: 30);

    /// <summary>Every entry chunk the previous outline sent comes back unchanged, in front.</summary>
    private static void AssertGrowsOnlyAtTheEnd(ArrangedOutline before, ArrangedOutline after)
    {
        var sent = before.Chunks.Chunks.SkipLast(1).ToList();   // the closing rule always comes last
        Assert.Equal(sent, after.Chunks.Chunks.Take(sent.Count));
        Assert.Equal(Closing, after.Chunks.Chunks[^1]);
    }

    [Fact]
    public void A_new_file_is_appended_under_the_updates_header_and_every_earlier_chunk_stays()
    {
        var first = First();
        var second = Next(OutlineOf(Files.Append("src/A00.cs").ToArray()), first);

        AssertGrowsOnlyAtTheEnd(first, second);
        string appended = string.Join("\n", second.Chunks.Chunks.Skip(first.Chunks.Chunks.Count - 1).SkipLast(1));
        Assert.Equal(DiscoveryOutlineChunker.UpdatesHeader + "\n[src/A00.cs]\n  class A00\n    Run()", appended);
        Assert.Equal((60, 1, false), (second.KeptEntries, second.MovedEntries, second.Sorted));
    }

    [Fact]
    public void A_changed_file_is_appended_again_and_its_old_entry_stays_in_place()
    {
        var first = First();
        string changed = OutlineOf(Files).Replace("class F05\n    Run()", "class F05\n    Run()\n    Stop()");
        var second = Next(changed, first);

        AssertGrowsOnlyAtTheEnd(first, second);
        string joined = string.Join("\n", second.Chunks.Chunks);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(joined, @"\[src/F05\.cs\]").Count);
        Assert.True(joined.IndexOf(DiscoveryOutlineChunker.UpdatesHeader, StringComparison.Ordinal) < joined.LastIndexOf("Stop()", StringComparison.Ordinal));
    }

    [Fact]
    public void Later_updates_append_after_earlier_ones_with_one_header_and_a_note_for_a_removed_file()
    {
        var first = First();
        var second = Next(OutlineOf(Files).Replace("class F05\n    Run()", "class F05\n    Run()\n    Stop()"), first);
        var third = Next(OutlineOf(Files.Where(f => f != "src/F07.cs").ToArray())
            .Replace("class F05\n    Run()", "class F05\n    Run()\n    Pause()"), second);

        AssertGrowsOnlyAtTheEnd(second, third);
        string joined = string.Join("\n", third.Chunks.Chunks);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(joined, "UPDATED SINCE"));
        Assert.Contains("[src/F07.cs] (removed", joined);
        Assert.True(joined.LastIndexOf("Stop()", StringComparison.Ordinal) < joined.LastIndexOf("Pause()", StringComparison.Ordinal));
        Assert.Equal(2, third.MovedEntries);   // F05 again, F07 removed

        var same = Next(OutlineOf(Files.Where(f => f != "src/F07.cs").ToArray())
            .Replace("class F05\n    Run()", "class F05\n    Run()\n    Pause()"), third);
        Assert.Equal(third.Chunks.Chunks, same.Chunks.Chunks);   // nothing changed: the same outline again
        Assert.Equal(0, same.MovedEntries);
    }

    private static string OutlineWithListed(string[] files, string listedLines) =>
        OutlineOf(files)[..^Closing.Length] + WonderBuild.Core.Ipc.WorkspaceSymbolFormatter.ListedFilesHeading + "\n" + listedLines + "\n" + Closing;

    [Fact]
    public void The_listed_section_is_an_entry_of_its_own_so_each_change_resends_only_what_changed()
    {
        var first = DiscoveryOutlineChunker.Arrange(OutlineWithListed(Files, "docs: a.md, b.md"), null, DateTimeOffset.UtcNow, chunkTokens: 30);

        // The last outlined file changed: only its entry is re-sent, not the listed section after it.
        string lastChanged = OutlineWithListed(Files, "docs: a.md, b.md").Replace("class F59\n    Run()", "class F59\n    Run()\n    Stop()");
        var second = Next(lastChanged, first);
        AssertGrowsOnlyAtTheEnd(first, second);
        string appended = string.Join("\n", second.Chunks.Chunks.Skip(first.Chunks.Chunks.Count - 1).SkipLast(1));
        Assert.Equal(DiscoveryOutlineChunker.UpdatesHeader + "\n[src/F59.cs]\n  class F59\n    Run()\n    Stop()", appended);
        Assert.Equal(1, second.MovedEntries);

        // The listed section changed: only the section is re-sent.
        var third = Next(lastChanged.Replace("docs: a.md, b.md", "docs: a.md, b.md, c.md"), second);
        AssertGrowsOnlyAtTheEnd(second, third);
        Assert.Equal(1, third.MovedEntries);
        Assert.Equal(WonderBuild.Core.Ipc.WorkspaceSymbolFormatter.ListedFilesHeading + "\ndocs: a.md, b.md, c.md", third.Order.Entries[^1]);

        // Nothing changed: the same outline again, with no item re-sent.
        var same = Next(lastChanged.Replace("docs: a.md, b.md", "docs: a.md, b.md, c.md"), third);
        Assert.Equal(0, same.MovedEntries);
        Assert.Equal(third.Chunks.Chunks, same.Chunks.Chunks);
    }

    [Fact]
    public void A_listed_section_with_folder_lines_starting_with_a_bracket_stays_one_entry()
    {
        string outline = OutlineWithListed(Files.Take(2).ToArray(), "[x]: a.md\ndocs: b.md");

        var chunks = DiscoveryOutlineChunker.Chunk(outline, chunkTokens: 5);

        Assert.Equal(outline, string.Join("\n", chunks));
        Assert.Contains(chunks, c => c == WonderBuild.Core.Ipc.WorkspaceSymbolFormatter.ListedFilesHeading + "\n[x]: a.md\ndocs: b.md");
    }

    [Fact]
    public void Markers_go_on_the_first_chunk_the_last_kept_chunk_and_the_last_entry_chunk_only()
    {
        var first = First();
        var second = Next(OutlineOf(Files.Append("src/A00.cs").ToArray()), first);

        var marked = second.Chunks.Marked!;
        int keptEnd = first.Chunks.Chunks.Count - 2;
        Assert.True(marked[0]);
        Assert.True(marked[keptEnd]);
        Assert.True(marked[^2]);
        Assert.False(marked[^1]);
        Assert.True(marked.Count(m => m) <= 3);
    }

    [Fact]
    public void The_outline_goes_back_to_sorted_when_updates_pass_a_fifth_of_it_or_the_order_is_old()
    {
        var first = First();
        var many = Files.Concat(Enumerable.Range(0, 12).Select(i => $"src/A{i:00}.cs")).ToArray();

        var overgrown = Next(OutlineOf(many), first);
        var old = Next(OutlineOf(Files.Append("src/A00.cs").ToArray()), first, minutes: 120);

        Assert.True(overgrown.Sorted);
        Assert.Equal(OutlineOf(many), string.Join("\n", overgrown.Chunks.Chunks));
        Assert.True(old.Sorted);
        Assert.Equal(OutlineOf(Files.Append("src/A00.cs").ToArray()), string.Join("\n", old.Chunks.Chunks));
    }

    [Fact]
    public void Phase_0_is_padded_to_the_last_phase_0s_size_in_the_providers_tokens()
    {
        var tracker = new DiscoveryOutlineCacheTracker();
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(0, tracker.PaddingFor("Hydrogen", 7900, now));                  // no Phase 0 yet

        tracker.RecordPrompt("Hydrogen", realTokens: 10000, estimatedTokens: 8000, now);   // ratio 1.25

        Assert.Equal(10000 + DiscoveryOutlineCacheTracker.PaddingMargin - 9875, tracker.PaddingFor("Hydrogen", 7900, now.AddMinutes(2)));
        Assert.Equal(0, tracker.PaddingFor("Hydrogen", 8200, now.AddMinutes(2)));     // long enough already
        Assert.Equal(0, tracker.PaddingFor("Hydrogen", 7900, now.AddMinutes(20)));    // the last one is likely gone
        Assert.Equal(0, tracker.PaddingFor("Hydrogen", 5000, now.AddMinutes(2)));     // gap past MaxPadding
        Assert.Equal(0, tracker.PaddingFor("Other", 100, now));
    }

    [Fact]
    public void The_tracker_keeps_one_outline_per_profile_and_workspace()
    {
        string here = DiscoveryOutlineCacheTracker.KeyFor("Hydrogen", "C:/Work/Big");
        Assert.Equal(here, DiscoveryOutlineCacheTracker.KeyFor("Hydrogen", "C:/Work/Big/"));
        Assert.NotEqual(here, DiscoveryOutlineCacheTracker.KeyFor("Hydrogen", "C:/Work/Small"));
        Assert.NotEqual(here, DiscoveryOutlineCacheTracker.KeyFor("Helium", "C:/Work/Big"));

        var tracker = new DiscoveryOutlineCacheTracker();
        var now = DateTimeOffset.UtcNow;
        tracker.RecordPrompt(here, realTokens: 10000, estimatedTokens: 8000, now);
        Assert.True(tracker.PaddingFor(here, 7900, now.AddMinutes(2)) > 0);
        Assert.Equal(0, tracker.PaddingFor(DiscoveryOutlineCacheTracker.KeyFor("Hydrogen", "C:/Work/Small"), 7900, now.AddMinutes(2)));
    }

    [Fact]
    public void The_filler_is_marked_and_worth_at_least_the_padding()
    {
        string filler = DiscoveryOutlineCacheTracker.Filler(200, ratio: 1.25);

        Assert.True(TokenEstimator.EstimateTokens(filler) * 1.25 >= 200);
        Assert.All(filler.TrimEnd('\n').Split('\n'), line => Assert.Equal("(prompt cache alignment, ignore this line)", line));
        Assert.True(PromptCacheShape.CachesOnlyForLongerRequests(new ModelProviderConfig { ProviderId = "gemini" }));
        Assert.True(PromptCacheShape.CachesOnlyForLongerRequests(new ModelProviderConfig { ProviderId = "gemini-openai" }));
        Assert.False(PromptCacheShape.CachesOnlyForLongerRequests(new ModelProviderConfig { ProviderId = "anthropic" }));
    }

    [Fact]
    public void An_edit_in_one_file_keeps_every_earlier_chunk()
    {
        var before = DiscoveryOutlineChunker.Chunk(Outline, chunkTokens: 12);
        var after = DiscoveryOutlineChunker.Chunk(Outline.Replace("    Go()", "    Go()\n    GoFaster()"), chunkTokens: 12);

        int changed = Enumerable.Range(0, before.Count).First(i => i >= after.Count || before[i] != after[i]);
        Assert.Contains("[src/C.cs]", before[changed]);
        Assert.Equal(before.Take(changed), after.Take(changed));
    }

    [Fact]
    public void Composed_chunks_are_marked_messages_left_out_of_the_dynamic_one()
    {
        var chunks = DiscoveryOutlineChunker.Chunk(Outline, chunkTokens: 12);
        var run = new RunSegment(R0_BaseContext: Outline);

        var composed = PromptLayoutComposer.Compose(Ledger, run, Tail(), contextChunks: new ContextChunks(chunks, LongLived: true));

        Assert.Equal(3 + chunks.Count + 1, composed.Messages.Count);
        Assert.True(composed.Messages[1].LongCacheLifetime);
        for (int i = 0; i < chunks.Count; i++)
        {
            var message = composed.Messages[3 + i];
            Assert.Equal((LlmRole.User, chunks[i], true, true), (message.Role, message.Content, message.IsCacheBreakpoint, message.LongCacheLifetime));
        }
        Assert.DoesNotContain("[src/A.cs]", composed.Messages[^1].Content);
        Assert.StartsWith("Request: Do the work", composed.Messages[^1].Content);
    }

    [Fact]
    public void The_tracker_expects_the_unchanged_leading_chunks()
    {
        var tracker = new DiscoveryOutlineCacheTracker();
        var now = DateTimeOffset.UtcNow;
        ComposedPrompt Compose(string outline) => PromptLayoutComposer.Compose(Ledger, new RunSegment(outline), Tail(),
            contextChunks: new ContextChunks(DiscoveryOutlineChunker.Chunk(outline, chunkTokens: 12), LongLived: true));

        var first = tracker.Track("P", Compose(Outline).Messages, now);
        var same = tracker.Track("P", Compose(Outline).Messages, now.AddMinutes(5));
        var edited = tracker.Track("P", Compose(Outline.Replace("    Go()", "    GoNow()")).Messages, now.AddMinutes(10));
        var late = tracker.Track("P", Compose(Outline).Messages, now.AddHours(2));

        Assert.Equal(0, first.UnchangedChunks);
        Assert.Equal(same.Chunks, same.UnchangedChunks);
        Assert.InRange(edited.UnchangedChunks, 1, edited.Chunks - 1);
        Assert.True(same.ExpectedCachedTokens > edited.ExpectedCachedTokens);
        Assert.Equal(0, late.ExpectedCachedTokens);
        Assert.Contains("HIT", same.Describe(1200));
    }

    // --- Cache B: run context parts ---

    [Fact]
    public void Run_context_parts_go_out_as_marked_messages_that_later_calls_repeat()
    {
        var planning = new RunSegment(R0_BaseContext: "OUTLINE AND FILES", CacheParts: new[] { "OUTLINE AND FILES" });
        var synthesis = planning with
        {
            R0_BaseContext = "OUTLINE AND FILES\n\nMORE FILES",
            CacheParts = new[] { "OUTLINE AND FILES", "MORE FILES" },
        };

        var p1 = PromptLayoutComposer.Compose(Ledger, planning, Tail());
        var p2 = PromptLayoutComposer.Compose(Ledger, synthesis, Tail());

        Assert.Equal(p1.Messages[3], p2.Messages[3]);
        Assert.Equal(new LlmChatMessage(LlmRole.User, "MORE FILES", IsCacheBreakpoint: true), p2.Messages[4]);
        Assert.False(p2.Messages[3].LongCacheLifetime);
        Assert.DoesNotContain("OUTLINE AND FILES", p2.Messages[^1].Content);
        Assert.Equal(p1.Proof.SessionPrefixHash, p2.Proof.SessionPrefixHash);
    }

    // --- Claude client ---

    [Fact]
    public void Claude_keeps_at_most_four_markers_first_and_last_included()
    {
        var conversation = Enumerable.Range(0, 7)
            .Select(i => new LlmChatMessage(LlmRole.User, $"m{i}", IsCacheBreakpoint: true, LongCacheLifetime: true))
            .ToList();

        var markers = ClaudeClient.CacheMarkers(conversation);

        Assert.Equal(4, markers.Count);
        Assert.Contains(0, markers.Keys);
        Assert.Contains(6, markers.Keys);
        Assert.All(markers.Values, Assert.True);
    }

    [Fact]
    public void Claude_sends_a_long_marker_after_a_short_one_as_short()
    {
        var conversation = new[]
        {
            new LlmChatMessage(LlmRole.User, "a", IsCacheBreakpoint: true),
            new LlmChatMessage(LlmRole.User, "b", IsCacheBreakpoint: true, LongCacheLifetime: true),
        };

        var markers = ClaudeClient.CacheMarkers(conversation);

        Assert.False(markers[0]);
        Assert.False(markers[1]);
    }

    [Theory]
    [InlineData("claude-haiku-5-5", "disabled")]
    [InlineData("claude-sonnet-5", "disabled")]
    [InlineData("claude-sonnet-5-20260115", "disabled")]
    [InlineData("claude-opus-5", "disabled")]
    [InlineData("claude-sonnet-5-5", "between_tools")]
    [InlineData("us.anthropic.claude-sonnet-5-5-v1:0", "between_tools")]
    [InlineData("claude-opus-5-5", null)]
    [InlineData("claude-fable-5-2", null)]
    [InlineData("claude-haiku-4-5-20251001", null)]
    [InlineData("claude-haiku-6", null)]
    [InlineData("my-proxy-model", null)]
    public void Claude_reasoning_none_turns_thinking_off_where_the_model_allows_it(string model, string? thinking)
    {
        var client = new ClaudeClient(new ModelProviderConfig { ProviderId = "anthropic", ModelName = model, ApiKey = "test" });

        var root = ClaudeBody(client, "None");
        Assert.Equal("low", root.GetProperty("output_config").GetProperty("effort").GetString());
        if (thinking == null) Assert.False(root.TryGetProperty("thinking", out _));
        else Assert.Equal(thinking, root.GetProperty("thinking").GetProperty("type").GetString());

        Assert.Equal("adaptive", ClaudeBody(client, "Low").GetProperty("thinking").GetProperty("type").GetString());
    }

    private static JsonElement ClaudeBody(ClaudeClient client, string effort)
    {
        var request = new LlmRequest(new[] { new LlmChatMessage(LlmRole.User, "Request") }, ReasoningEffort: effort, UseToolCall: false);
        return JsonDocument.Parse(JsonSerializer.Serialize(client.BuildParams(request).RawBodyData)).RootElement.Clone();
    }

    [Fact]
    public void Claude_request_has_system_markers_effort_and_no_temperature()
    {
        var client = new ClaudeClient(new ModelProviderConfig { ProviderId = "anthropic", ModelName = "claude-opus-5-5", ApiKey = "test" });
        var request = new LlmRequest(
            new[]
            {
                new LlmChatMessage(LlmRole.System, "System instruction."),
                new LlmChatMessage(LlmRole.User, "Workspace knowledge.", IsCacheBreakpoint: true, LongCacheLifetime: true),
                new LlmChatMessage(LlmRole.Assistant, "Ready."),
                new LlmChatMessage(LlmRole.User, "chunk", IsCacheBreakpoint: true, LongCacheLifetime: true),
                new LlmChatMessage(LlmRole.User, "Request"),
            },
            ReasoningEffort: "High",
            UseToolCall: false);

        string json = JsonSerializer.Serialize(client.BuildParams(request).RawBodyData);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal("System instruction.", root.GetProperty("system")[0].GetProperty("text").GetString());
        Assert.False(root.TryGetProperty("temperature", out _));
        Assert.Equal("high", root.GetProperty("output_config").GetProperty("effort").GetString());
        Assert.Equal("adaptive", root.GetProperty("thinking").GetProperty("type").GetString());

        var messages = root.GetProperty("messages");
        Assert.Equal(3, messages.GetArrayLength());
        var lastTurn = messages[2].GetProperty("content");
        Assert.Equal(2, lastTurn.GetArrayLength());
        Assert.Equal("1h", lastTurn[0].GetProperty("cache_control").GetProperty("ttl").GetString());
        Assert.False(lastTurn[1].TryGetProperty("cache_control", out _));
    }

    [Fact]
    public void Claude_asks_for_a_tool_with_auto_choice_and_the_same_tool_list()
    {
        OrchestrationToolInitializer.Register(TestPrompts.Catalog);
        var client = new ClaudeClient(new ModelProviderConfig { ProviderId = "anthropic", ModelName = "claude-opus-5-5", ApiKey = "test" });
        var output = OrchestrationToolSpecs.SubmitChangeSet(TestPrompts.Catalog);
        var request = new LlmRequest(new[] { new LlmChatMessage(LlmRole.User, "Plan it") }, Output: output, UseToolCall: true);

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(client.BuildParams(request).RawBodyData));
        var root = doc.RootElement;

        Assert.Equal("auto", root.GetProperty("tool_choice").GetProperty("type").GetString());
        var tools = root.GetProperty("tools").EnumerateArray().ToList();
        Assert.Equal(UnifiedToolRegistryNames(), tools.Select(t => t.GetProperty("name").GetString()).ToList());
        Assert.Equal("object", tools[0].GetProperty("input_schema").GetProperty("type").GetString());
        Assert.True(tools[0].GetProperty("input_schema").TryGetProperty("properties", out _));
    }

    [Fact]
    public void Claude_asks_again_for_a_missing_tool_after_the_cached_prefix_with_the_same_tool_choice()
    {
        OrchestrationToolInitializer.Register(TestPrompts.Catalog);
        var client = new ClaudeClient(new ModelProviderConfig { ProviderId = "anthropic", ModelName = "claude-opus-5-5", ApiKey = "test" });
        var output = OrchestrationToolSpecs.SubmitChangeSet(TestPrompts.Catalog);
        var request = new LlmRequest(
            new[]
            {
                new LlmChatMessage(LlmRole.User, "Run context", IsCacheBreakpoint: true),
                new LlmChatMessage(LlmRole.User, "Plan it"),
            },
            Output: output, UseToolCall: true);

        string first = JsonSerializer.Serialize(client.BuildParams(request).RawBodyData);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(client.BuildParams(ClaudeClient.WithToolReminder(request, output.ToolName)).RawBodyData));
        var root = doc.RootElement;

        Assert.Equal("auto", root.GetProperty("tool_choice").GetProperty("type").GetString());
        var turn = Assert.Single(root.GetProperty("messages").EnumerateArray()).GetProperty("content");
        Assert.Equal(3, turn.GetArrayLength());
        Assert.True(turn[0].TryGetProperty("cache_control", out _));
        Assert.Contains($"`{output.ToolName}`", turn[2].GetProperty("text").GetString());
        Assert.DoesNotContain("Do not answer in text", first);

        Assert.True(ClaudeClient.RetriesForMissingTool("end_turn"));
        Assert.True(ClaudeClient.RetriesForMissingTool("tool_use"));
        Assert.False(ClaudeClient.RetriesForMissingTool("max_tokens"));
    }

    private static System.Collections.Generic.List<string?> UnifiedToolRegistryNames() =>
        WonderBuild.Core.Llm.Schemas.UnifiedToolRegistry.AllSpecs.Select(s => (string?)s.ToolName).ToList();

    [Fact]
    public void Claude_usage_counts_cache_reads_and_writes_as_input()
    {
        var usage = ClaudeClient.MapUsage(input: 100, cacheRead: 5000, cacheWrite: 300, output: 40);

        Assert.Equal(5400, usage.InputTokens);
        Assert.Equal(5000, usage.CachedTokens);
        Assert.Equal(5440, usage.TotalTokens);
    }

    // --- Phase 2: reuse Phase 1's run context cache, cache its own, or none ---

    private static readonly ModelProviderConfig Haiku = new()
    {
        ProfileName = "Haiku", ProviderId = "anthropic", CacheRunContext = true,
    };

    private static PipelineRun Phase2Run(string[]? parts, string effort = "low") => new(
        Ledger,
        new RunSegment(R0_BaseContext: parts == null ? "base context" : string.Join("\n\n", parts)) { CacheParts = parts },
        "Do the work",
        attachments: null,
        WonderBuild.Core.Models.AttachmentPhases.Default,
        reasoningEffort: effort,
        scopePatterns: null,
        isQuickMode: false,
        precomputedPhase0Ast: null,
        new WonderBuild.Core.Configuration.RunSettings(new[] { Haiku }, Haiku.ProfileName,
            WonderBuild.Core.Configuration.MutationSynthesisMode.Batch))
    {
        Phase1 = Plan(Haiku), // Phase 2 narrows the outline to what the plan touches
    };

    private static Phase1Result Plan(ModelProviderConfig ranOn) =>
        new(new TaskOutlineSchema(), Array.Empty<TargetChangeItem>(), null!, ranOn, IsFallback: false, TimeSpan.Zero);

    private static SynthesisStage.RunContextCacheMode Decide(
        PipelineRun run, ModelProviderConfig phase1, ModelProviderConfig phase2, string effort = "low") =>
        SynthesisStage.DecideRunContextCache(run, Plan(phase1), new SynthesisModel(phase2, null!, effort, false)).Mode;

    [Fact]
    public void Phase_2_reuses_phase_1s_parts_on_the_same_profile_and_settings()
    {
        var run = Phase2Run(new[] { "R0", "loaded" });

        Assert.Equal(SynthesisStage.RunContextCacheMode.Reuse, Decide(run, Haiku, Haiku));
        var cache = SynthesisStage.DecideRunContextCache(run, Plan(Haiku), new SynthesisModel(Haiku, null!, "low", false));
        Assert.Same(run.RunSegment, SynthesisStage.Phase2Segment(run, cache, Array.Empty<string>()).Segment);
    }

    [Fact]
    public void Phase_2_on_another_caching_profile_starts_parts_of_its_own()
    {
        var other = Haiku with { ProfileName = "Sonnet" };
        var run = Phase2Run(new[] { "R0", "loaded" });

        var cache = SynthesisStage.DecideRunContextCache(run, Plan(Haiku), new SynthesisModel(other, null!, "low", false));
        var segment = SynthesisStage.Phase2Segment(run, cache, Array.Empty<string>()).Segment;

        Assert.Equal(SynthesisStage.RunContextCacheMode.Own, cache.Mode);
        Assert.Contains("another profile (Sonnet)", cache.Log);
        Assert.Equal(new[] { "R0", "loaded" }, segment.CacheParts);
        Assert.Equal("R0\n\nloaded", segment.R0_BaseContext);
    }

    [Fact]
    public void Phase_2_on_a_profile_without_the_cache_sends_no_parts()
    {
        var plain = Haiku with { ProfileName = "Plain", CacheRunContext = false };
        var run = Phase2Run(new[] { "R0", "loaded" });

        var cache = SynthesisStage.DecideRunContextCache(run, Plan(Haiku), new SynthesisModel(plain, null!, "low", false));
        var segment = SynthesisStage.Phase2Segment(run, cache, Array.Empty<string>()).Segment;

        Assert.Equal(SynthesisStage.RunContextCacheMode.None, cache.Mode);
        Assert.Null(segment.CacheParts);
        Assert.Equal("R0\n\nloaded", segment.R0_BaseContext);
    }

    [Fact]
    public void A_phase_1_fallback_counts_as_another_profile()
    {
        var fallback = Haiku with { ProfileName = "Fallback" };

        Assert.Equal(SynthesisStage.RunContextCacheMode.Own, Decide(Phase2Run(new[] { "R0" }), fallback, Haiku));
    }

    [Fact]
    public void Phase_2_caches_its_own_calls_when_only_its_profile_caches()
    {
        var plain = Haiku with { ProfileName = "Plain", CacheRunContext = false };

        Assert.Equal(SynthesisStage.RunContextCacheMode.Own, Decide(Phase2Run(parts: null), plain, Haiku));
        Assert.Equal(SynthesisStage.RunContextCacheMode.None, Decide(Phase2Run(parts: null), plain, plain));
    }

    [Fact]
    public void Gemini_continues_in_tool_mode_strict_json_and_compat_tools_count_as_no_reuse()
    {
        var gemini = new ModelProviderConfig { ProfileName = "Hydrogen", ProviderId = "gemini", CacheRunContext = true };
        var lunaJson = new ModelProviderConfig
        {
            ProfileName = "Luna", ProviderId = "openai", CacheRunContext = true, ForcedToolChoiceOnlyWithoutReasoning = true,
        };
        var run = Phase2Run(new[] { "R0" });

        Assert.Equal(SynthesisStage.RunContextCacheMode.Reuse, Decide(run, gemini, gemini));   // continues Phase 1 (RunChat.OverApi)
        Assert.Equal(SynthesisStage.RunContextCacheMode.Own, Decide(run, gemini with { ProviderId = "gemini-openai" }, gemini with { ProviderId = "gemini-openai" }));
        Assert.Equal(SynthesisStage.RunContextCacheMode.Own, Decide(run, gemini with { SupportsForcedToolChoice = false }, gemini with { SupportsForcedToolChoice = false }));
        Assert.Equal(SynthesisStage.RunContextCacheMode.Reuse, Decide(run, lunaJson, lunaJson, "low"));   // Responses: tools with thinking
        var lunaChat = lunaJson with { BaseUrl = "https://openai-gateway.example/v1" };
        Assert.Equal(SynthesisStage.RunContextCacheMode.Own, Decide(run, lunaChat, lunaChat, "low"));       // chat completions: JSON
        Assert.Equal(SynthesisStage.RunContextCacheMode.Reuse, Decide(Phase2Run(new[] { "R0" }, "none"), lunaJson, lunaJson, "none"));
    }
}
