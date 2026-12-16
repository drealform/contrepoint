using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

public sealed class DiagnosticLogParserTests
{
    // A saved Ask run as the app wrote it before dispatch blocks named their id, then two parallel Phase 2 calls.
    private const string Log = """
        [08:19:51] === PROMPT EXECUTION STARTED ===
        [08:19:51] Active Profile: Local Endpoint | Provider: openai | Model: local-model
        [08:19:51] Endpoint: http://127.0.0.1:8000/v1 | Context Limit: 1,000,000 tokens
        [08:19:51] Prompt: What did we do last ?
        [08:19:51.959] === API DISPATCH START ===
        Profile: Local Endpoint | Model: local-model | Endpoint: http://127.0.0.1:8000/v1
        Thinking: Medium | Schema: Standard | CachedContent: 78244F08
        Payload: ~17,434 tokens (64.6 KB across 4 messages)
        [08:19:58.621] [STREAM] First token received (TTFT: 6658ms). Receiving stream...
        [08:20:00.279] === API COMPLETED (ID: d68f892e) ===
        Elapsed: 8.32s | Chunks: 8 | Tokens: In=17,434, Out=129, Cached=0
        --- LOGIC SUMMARY ---
        In the last task we assigned concise ShortDescription values.
        ========================
        [08:20:00.296] [P2 CACHE] Phase 2 cannot reuse Phase 1's prompt cache: thinking differs.
        [08:20:01.000] === API DISPATCH START (ID: aaaa1111) ===
        Profile: Allegro | Model: local-model | Endpoint: http://127.0.0.1:8000/v1
        Thinking: Low | Schema: BatchMutationCodeResultSchema | CachedContent: None
        Proxy chat: continue 3fa2 (holds ~17,733 tokens of context, counted as cached)
        [08:20:01.010] === API DISPATCH START (ID: bbbb2222) ===
        Profile: Allegro | Model: local-model | Endpoint: http://127.0.0.1:8000/v1
        Thinking: Low | Schema: BatchMutationCodeResultSchema | CachedContent: None
        [08:20:03.500] === API COMPLETED (ID: bbbb2222) ===
        Elapsed: 2,50s | Chunks: 3 | Tokens: In=10 000, Out=90, Cached=0
        ========================
        [08:20:04.000] === API COMPLETED (ID: aaaa1111) ===
        Elapsed: 3.47s | Chunks: 5 | Tokens: In=18,488, Out=182, Cached=17,733
        ========================
        [08:20:04.100] [PHASE 2 ERROR] The answer held no code results.
        [08:20:05] === PROMPT EXECUTION COMPLETED (13691 ms) ===
        """;

    [Fact]
    public void Calls_are_folded_from_their_dispatch_and_completion_by_id_or_in_order()
    {
        var entries = DiagnosticLogParser.Parse(Log);
        var calls = entries.Where(e => e.Kind == DiagnosticEntryKind.Call).ToList();

        Assert.Equal(3, calls.Count);
        var ask = calls[0];
        Assert.Equal(("08:19:51.959", "d68f892e", "Local Endpoint · local-model · Medium"), (ask.Time, ask.CallId, ask.Summary));
        Assert.Equal((17_434, 129, 0, 6658), (ask.InputTokens, ask.OutputTokens, ask.CachedTokens, ask.TimeToFirstTokenMs));
        Assert.Equal(8.32, ask.ElapsedSeconds!.Value, 2);
        Assert.Contains("ShortDescription", ask.Details);

        // Parallel calls pair by id, whatever order they finish in; a culture's own number format is read too.
        Assert.Equal(("aaaa1111", 17_733, true), (calls[1].CallId, calls[1].CachedTokens, calls[1].CachedHeldByChat));
        Assert.Contains("~17,733 held by chat", calls[1].Metrics.Replace(' ', ','));
        Assert.Equal(("bbbb2222", 10_000), (calls[2].CallId, calls[2].InputTokens));
        Assert.Equal(2.5, calls[2].ElapsedSeconds!.Value, 2);
    }

    [Fact]
    public void Runs_tags_and_problems_get_their_own_kinds()
    {
        var entries = DiagnosticLogParser.Parse(Log);

        Assert.Equal("Run started · What did we do last ?", entries[0].Summary);
        Assert.Contains("Endpoint: http://127.0.0.1:8000/v1", entries[0].Details);
        Assert.Equal(DiagnosticEntryKind.Run, entries[^1].Kind);
        Assert.StartsWith("Run completed in 13", entries[^1].Summary);
        Assert.Equal(DiagnosticEntryKind.Cache, entries.Single(e => e.Tag == "P2 CACHE").Kind);
        Assert.Equal(DiagnosticEntryKind.Error, entries.Single(e => e.Tag == "PHASE 2 ERROR").Kind);
        // The first-token line went onto its call.
        Assert.DoesNotContain(entries, e => e.Tag == "STREAM");
    }

    [Fact]
    public void A_long_line_keeps_its_whole_text_under_the_row()
    {
        string message = new('x', 400);
        var entry = Assert.Single(DiagnosticLogParser.Parse($"[10:00:00.000] [PHASE 1] {message}"));

        Assert.EndsWith("…", entry.Summary);
        Assert.Equal(message, entry.Details);
    }

    [Fact]
    public void The_console_filters_searches_and_sums_up_the_last_run()
    {
        var console = new DiagnosticConsoleViewModel(new ImmediateUiDispatcher(), new DummyClipboardService());
        console.SetLog(Log);

        Assert.Equal(DiagnosticConsoleViewModel.SummarizeLastRun(DiagnosticLogParser.Parse(Log)), console.RunSummary);
        Assert.StartsWith("Last run  ·  3 calls  ·  13", console.RunSummary);
        Assert.EndsWith("1 problem", console.RunSummary);
        Assert.Equal("Calls 3", console.FilterChips.Single(c => c.Filter == DiagnosticLogFilter.Calls).Label);

        console.FilterChips.Single(c => c.Filter == DiagnosticLogFilter.Problems).IsSelected = true;
        Assert.Equal(DiagnosticLogFilter.Problems, console.Filter);
        Assert.Equal("PHASE 2 ERROR", Assert.Single(console.VisibleEntries).Tag);

        console.Filter = DiagnosticLogFilter.All;
        console.SearchText = "bbbb2222";
        Assert.Equal("bbbb2222", Assert.Single(console.VisibleEntries).CallId);

        console.SearchText = string.Empty;
        var call = console.VisibleEntries.First(r => r.CallId == "d68f892e");
        call.IsExpanded = true;
        console.SetLog(Log + "\n[08:20:06.000] [PHASE 2 START] More.");
        Assert.True(console.VisibleEntries.First(r => r.CallId == "d68f892e").IsExpanded);
    }

    [Fact]
    public void A_failed_or_cancelled_call_does_not_keep_later_calls_from_their_first_token_time()
    {
        const string log = """
            [09:00:00] === PROMPT EXECUTION STARTED ===
            [09:00:00.100] === API DISPATCH START (ID: fail0001) ===
            [09:00:02.000] [API ERROR] Gateway timeout (Elapsed: 1900ms)
            [09:00:02.100] === API DISPATCH START (ID: next0002) ===
            [09:00:03.000] [STREAM] First token received (TTFT: 900ms). Receiving stream...
            [09:00:04.000] === API COMPLETED (ID: next0002) ===
            [09:00:05] === PROMPT EXECUTION STARTED ===
            [09:00:05.100] === API DISPATCH START (ID: stop0003) ===
            [09:00:06] === PROMPT EXECUTION STARTED ===
            [09:00:06.100] === API DISPATCH START (ID: last0004) ===
            [09:00:06.600] [STREAM] First token received (TTFT: 500ms). Receiving stream...
            [09:00:07.000] === API COMPLETED (ID: last0004) ===
            """;

        var calls = DiagnosticLogParser.Parse(log).Where(e => e.Kind == DiagnosticEntryKind.Call).ToDictionary(c => c.CallId!);

        // The failed call ended at its error, the cancelled one with its run: neither holds the next call's first token.
        Assert.Equal(900, calls["next0002"].TimeToFirstTokenMs);
        Assert.Equal(500, calls["last0004"].TimeToFirstTokenMs);
        Assert.Null(calls["fail0001"].TimeToFirstTokenMs);
        Assert.Null(calls["stop0003"].TimeToFirstTokenMs);
    }
}
