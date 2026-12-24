using System.Diagnostics;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Workspace;

namespace WonderBuild.Hands.Host.Tests;

/// <summary>
/// Reference excerpts while the language service settles or answers from a stale index (referenceExcerpts.test.ts in
/// VS Code Hands).
/// </summary>
public sealed class ReferenceExcerptsTests : IDisposable
{
    /// <summary>Long after the editor connected: an unknown symbol is reported at once; a stale index is waited on briefly.</summary>
    private static readonly ReferenceExcerptTiming Settled = new(
        TimeSpan.Zero, TimeSpan.FromSeconds(20), TimeSpan.FromMilliseconds(1),
        TimeSpan.FromMilliseconds(30), TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(2));

    private static readonly ReferenceExcerptTiming JustConnected = Settled with { SettlingWindow = TimeSpan.FromSeconds(60) };

    /// <summary>A wait that must not be what ends a lookup: with it, an answer at all shows the other limit did.</summary>
    private static readonly TimeSpan Never = TimeSpan.FromHours(1);

    /// <summary>Only ends a test that would hang; a slow machine is well within it.</summary>
    private static readonly TimeSpan Hang = TimeSpan.FromSeconds(30);

    private readonly FakeEditorHost _editor = new();
    private readonly List<string> _log = new();
    private readonly string _caller;

    public ReferenceExcerptsTests()
    {
        var source = Enumerable.Range(1, 40).Select(i => $"        // line {i}").ToArray();
        source[0] = "public sealed class Coordinator";
        source[1] = "{";
        source[9] = "    private void Stage()";
        source[10] = "    {";
        source[11] = "        var code = Bridge.GetExcerpts(raw);";
        source[13] = "        var again = Bridge.GetExcerpts(other);";
        source[14] = "    }";
        source[30] = "        Log(Bridge.GetExcerpts(x));";
        source[39] = "}";
        _caller = _editor.Write("src/Staging/Coordinator.cs", string.Join("\n", source));
    }

    public void Dispose() => _editor.Dispose();

    private ReferenceExcerpts Excerpts(ReferenceExcerptTiming timing) => new(_editor, line => { lock (_log) _log.Add(line); }, timing);

    private static List<(string, int)> Places(ReferenceExcerptsPayload result) =>
        result.Excerpts.Select(e => (e.FilePath, e.StartLine)).ToList();

    [Fact]
    public void Context_windows_merge_when_they_overlap_or_touch_and_stay_in_the_file()
    {
        Assert.Equal(new[] { (9, 15, 11), (28, 32, 30) }, ReferenceExcerpts.MergeWindows(new[] { 13, 11, 30 }, 2, 39));
        Assert.Equal(new[] { (0, 2, 1) }, ReferenceExcerpts.MergeWindows(new[] { 1 }, 3, 2));
    }

    [Fact]
    public async Task An_unknown_symbol_is_reported_at_once_long_after_the_editor_connected()
    {
        int queries = 0;
        _editor.BeforeFindReferences = _ => queries++;

        var result = await Excerpts(Settled).FindAsync(new[] { "Missing.Member" }, 0, 5, default);

        Assert.Equal(1, queries);
        Assert.Equal(new[] { "Missing.Member" }, result.UnresolvedSymbols);
    }

    [Fact]
    public async Task A_symbol_is_looked_up_again_while_the_language_service_settles_and_resolves_once_it_knows_it()
    {
        int queries = 0;
        _editor.BeforeFindReferences = symbol =>
        {
            if (++queries == 3) _editor.References[symbol] = new() { new ReferenceSite(_caller, 11) };
        };

        var result = await Excerpts(JustConnected).FindAsync(new[] { "Bridge.GetExcerpts" }, 0, 5, default);

        Assert.Equal(3, queries);
        Assert.Empty(result.UnresolvedSymbols);
        Assert.Equal(new[] { (_caller, 12) }, Places(result));
    }

    [Fact]
    public async Task Settling_waits_at_most_its_budget_per_request()
    {
        var timing = JustConnected with { SettlingMaxWait = TimeSpan.FromMilliseconds(40), SettlingPoll = TimeSpan.FromMilliseconds(5), RequestMaxTime = Never };

        var watch = Stopwatch.StartNew();
        var result = await Excerpts(timing).FindAsync(new[] { "Missing.Member" }, 0, 5, default).WaitAsync(Hang);

        Assert.Equal(new[] { "Missing.Member" }, result.UnresolvedSymbols);
        Assert.True(watch.ElapsedMilliseconds >= 40, $"waited only {watch.Elapsed}");
    }

    [Fact]
    public async Task References_in_a_missing_file_are_asked_again_and_the_answer_is_used_once_the_index_caught_up()
    {
        string old = _editor.PathOf("src/Contracts/Uses.cs");
        int queries = 0;
        _editor.BeforeFindReferences = symbol =>
            _editor.References[symbol] = new() { new ReferenceSite(++queries < 3 ? old : _caller, 11) };

        var result = await Excerpts(Settled with { StaleMaxWait = TimeSpan.FromSeconds(5) }).FindAsync(new[] { "Bridge.GetExcerpts" }, 0, 5, default);

        Assert.Equal(3, queries);
        Assert.Equal(new[] { (_caller, 12) }, Places(result));
        Assert.Empty(result.SkippedFiles!);
    }

    [Fact]
    public async Task A_usage_still_named_in_a_file_that_is_gone_is_not_looked_up_by_text_and_the_others_are_kept()
    {
        string old = _editor.PathOf("src/Contracts/Uses.cs");
        _editor.Write("src/Core/Uses.cs", "class Uses\n{\n    void A() => bridge.GetExcerpts();\n}\n"); // the file moved here
        int queries = 0;
        _editor.BeforeFindReferences = _ => queries++;
        _editor.References["Bridge.GetExcerpts"] = new() { new ReferenceSite(old, 2), new ReferenceSite(_caller, 30) };

        var result = await Excerpts(Settled).FindAsync(new[] { "Bridge.GetExcerpts" }, 0, 5, default);

        Assert.True(queries > 1, "the language service is asked again before giving up");
        Assert.Equal(new[] { (_caller, 31) }, Places(result));
        Assert.Equal(new[] { "Bridge.GetExcerpts" }, result.NotCheckedSymbols); // "not looked up", never "no other usages"
        Assert.Equal(new[] { old }, result.SkippedFiles);
        Assert.Empty(result.UnresolvedSymbols);
    }

    [Fact]
    public async Task One_stale_index_budget_serves_the_whole_request_not_one_per_symbol()
    {
        // Three symbols whose references stay stale: waited per symbol, this took three budgets. The budget runs on a
        // clock that moves only with the lookups (100 ms each), so the machine's speed does not count.
        var timing = Settled with { StaleMaxWait = TimeSpan.FromMilliseconds(500), StaleFirstPause = TimeSpan.FromMilliseconds(1), StaleMaxPause = TimeSpan.FromMilliseconds(1) };
        var clock = new ManualClock();
        string old = _editor.PathOf("src/Old.cs");
        foreach (string symbol in new[] { "A.GetExcerpts", "B.GetExcerpts", "C.GetExcerpts" })
        {
            _editor.References[symbol] = new() { new ReferenceSite(old, 2) };
        }
        var lookups = new List<string>();
        _editor.BeforeFindReferences = symbol =>
        {
            lookups.Add(symbol);
            clock.Advance(TimeSpan.FromMilliseconds(100));
        };

        var excerpts = new ReferenceExcerpts(_editor, line => { lock (_log) _log.Add(line); }, timing, clock);
        var result = await excerpts.FindAsync(new[] { "A.GetExcerpts", "B.GetExcerpts", "C.GetExcerpts" }, 0, 5, default);

        // The first round takes 300 ms of the 500 ms budget, the second the rest: two rounds of three lookups, then no more
        // (a budget per symbol would have asked each symbol five times).
        Assert.Equal(new[] { "A.GetExcerpts", "B.GetExcerpts", "C.GetExcerpts", "A.GetExcerpts", "B.GetExcerpts", "C.GetExcerpts" }, lookups);
        Assert.Equal(new[] { old }, result.SkippedFiles);
    }

    // --- A declaration the index still names at its old path (the 2026-12-09 incident: IpcModels.cs moved by a checkout) ---

    private const string BridgeSource = "namespace App.Core.Ipc;\n\npublic class Bridge\n{\n    public string GetExcerpts() => \"\";\n}\n";

    [Fact]
    public async Task A_declaration_in_a_missing_file_is_asked_again_and_the_answer_is_used_once_the_index_caught_up()
    {
        string old = _editor.PathOf("src/Contracts/Ipc/IpcModels.cs");
        string moved = _editor.Write("src/Core/Ipc/IpcModels.cs", BridgeSource);
        int queries = 0;
        // A language server asked for references at a declaration in a file that is gone answers with nothing.
        _editor.BeforeFindReferences = symbol =>
        {
            bool caughtUp = ++queries >= 3;
            _editor.Declarations["GetExcerpts"] = new() { caughtUp ? moved : old };
            _editor.Declarations["Bridge"] = new() { caughtUp ? moved : old };
            _editor.References[symbol] = caughtUp ? new() { new ReferenceSite(_caller, 11) } : new();
        };

        var result = await Excerpts(Settled with { StaleMaxWait = TimeSpan.FromSeconds(5) }).FindAsync(new[] { "Bridge.GetExcerpts" }, 0, 5, default);

        Assert.Equal(3, queries);
        Assert.Empty(result.UnresolvedSymbols);
        Assert.Equal(new[] { (_caller, 12) }, Places(result));
        Assert.Empty(_editor.FileReferenceQueries); // nothing is looked up by name once the index caught up
        Assert.Empty(result.SkippedFiles!);
    }

    [Fact]
    public async Task A_symbol_declared_only_in_a_file_that_is_gone_is_reported_as_not_looked_up()
    {
        string old = _editor.PathOf("src/Contracts/Ipc/IpcModels.cs");
        _editor.Declarations["GetExcerpts"] = new() { old };
        _editor.Declarations["Bridge"] = new() { old };
        _editor.References["Bridge.GetExcerpts"] = new();

        var result = await Excerpts(Settled).FindAsync(new[] { "Bridge.GetExcerpts" }, 0, 5, default);

        Assert.Equal(new[] { "Bridge.GetExcerpts" }, result.NotCheckedSymbols);
        Assert.Empty(result.UnresolvedSymbols);
        Assert.Empty(result.Excerpts);
        Assert.Equal(new[] { old }, result.SkippedFiles);
    }

    [Fact]
    public async Task A_symbol_with_no_uses_whose_declaration_exists_is_not_waited_on()
    {
        string declared = _editor.Write("src/Core/Ipc/IpcModels.cs", BridgeSource);
        int queries = 0;
        _editor.BeforeFindReferences = _ => queries++;
        _editor.Declarations["GetExcerpts"] = new() { declared };
        _editor.References["Bridge.GetExcerpts"] = new();

        var result = await Excerpts(Settled with { StaleMaxWait = TimeSpan.FromSeconds(5) }).FindAsync(new[] { "Bridge.GetExcerpts" }, 0, 5, default);

        Assert.Equal(1, queries);
        Assert.Empty(result.UnresolvedSymbols);
        Assert.Empty(result.Excerpts);
        Assert.Empty(_editor.FileReferenceQueries);
    }

    [Fact]
    public async Task An_unused_member_is_not_made_stale_by_a_member_of_that_name_in_another_type()
    {
        // Foo.Run has no uses; an unrelated Run is still named in a file that is gone (Old.cs declares no Foo).
        string foo = _editor.Write("src/Foo.cs", "public class Foo\n{\n    public void Run() { }\n}\n");
        string old = _editor.PathOf("src/Old.cs");
        int queries = 0;
        _editor.BeforeFindReferences = _ => queries++;
        _editor.References["Foo.Run"] = new();
        _editor.Declarations["Run"] = new() { foo, old };
        _editor.Declarations["Foo"] = new() { foo };

        var result = await Excerpts(Settled with { StaleMaxWait = TimeSpan.FromSeconds(5) }).FindAsync(new[] { "Foo.Run" }, 0, 5, default);

        Assert.Equal(1, queries); // not waited on
        Assert.Empty(result.UnresolvedSymbols);
        Assert.Empty(result.Excerpts);
        Assert.Empty(result.SkippedFiles!);
        Assert.Empty(_editor.FileReferenceQueries);
    }

    [Fact]
    public async Task An_unused_member_whose_name_another_type_declares_only_in_a_missing_file_is_not_waited_on()
    {
        string old = _editor.PathOf("src/Old.cs");
        string foo = _editor.Write("src/Foo.cs", "public class Foo { }\n");
        int queries = 0;
        _editor.BeforeFindReferences = _ => queries++;
        _editor.References["Foo.Run"] = new();
        _editor.Declarations["Run"] = new() { old };   // another type's Run, in a file that is gone
        _editor.Declarations["Foo"] = new() { foo };

        var result = await Excerpts(Settled with { StaleMaxWait = TimeSpan.FromSeconds(5) }).FindAsync(new[] { "Foo.Run" }, 0, 5, default);

        Assert.Equal(1, queries);
        Assert.Empty(result.UnresolvedSymbols);
    }

    [Fact]
    public async Task A_file_missing_at_first_that_arrives_while_the_request_waits_is_used()
    {
        string arriving = _editor.PathOf("src/Core/Uses.cs");
        int queries = 0;
        _editor.BeforeFindReferences = _ =>
        {
            // A checkout writes the file between the first and the second lookup.
            if (++queries == 2) _editor.Write("src/Core/Uses.cs", "class Uses\n{\n    void A() => bridge.GetExcerpts();\n}\n");
        };
        _editor.References["Bridge.GetExcerpts"] = new() { new ReferenceSite(arriving, 2) };

        var result = await Excerpts(Settled with { StaleMaxWait = TimeSpan.FromSeconds(5) }).FindAsync(new[] { "Bridge.GetExcerpts" }, 0, 5, default);

        Assert.Equal(2, queries); // the second lookup found it there: no more waiting
        Assert.Equal(new[] { (arriving, 3) }, Places(result));
        Assert.Empty(result.SkippedFiles!);
    }

    // --- Uses outside the workspace, and one file the editor refuses (the 2026-12-19 e2e: a decompiled source cancelled the task) ---

    [Fact]
    public async Task Uses_in_decompiled_or_virtual_sources_outside_the_workspace_are_left_out_and_the_rest_excerpted()
    {
        string library = Path.Combine(Path.GetTempPath(), "wb-metadata-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(library);
        try
        {
            string decompiled = Path.Combine(library, "Bridge.cs");
            File.WriteAllText(decompiled, "public class Bridge\n{\n    public string GetExcerpts() => GetExcerpts();\n}\n");
            // Like VS Code for a file outside its workspace: asking for it fails.
            _editor.FailingSymbolFiles.Add(decompiled);
            int queries = 0;
            _editor.BeforeFindReferences = _ => queries++;
            _editor.References["Bridge.GetExcerpts"] = new()
            {
                new ReferenceSite(decompiled, 2),
                new ReferenceSite("csharp:/metadata/projects/App/assemblies/Lib/symbols/Bridge.cs", 2),
                new ReferenceSite(_caller, 11),
            };

            var result = await Excerpts(Settled with { StaleMaxWait = TimeSpan.FromSeconds(5) }).FindAsync(new[] { "Bridge.GetExcerpts" }, 0, 5, default);

            Assert.Equal(new[] { (_caller, 12) }, Places(result));
            Assert.Equal(1, queries); // a path that is no file is not taken for a stale one and waited on
            Assert.Empty(result.UnresolvedSymbols);
            Assert.Empty(result.SkippedFiles!);
            lock (_log) Assert.Contains(_log, l => l.Contains("2 reference(s) outside the workspace folders"));
        }
        finally
        {
            Directory.Delete(library, recursive: true);
        }
    }

    [Fact]
    public async Task A_file_the_editor_fails_to_read_is_skipped_without_failing_the_lookup()
    {
        string other = _editor.Write("src/Other/Caller.cs", "class Caller\n{\n    void A() => bridge.GetExcerpts();\n}\n");
        _editor.FailingSymbolFiles.Add(_caller);
        _editor.References["Bridge.GetExcerpts"] = new() { new ReferenceSite(_caller, 11), new ReferenceSite(other, 2) };

        var result = await Excerpts(Settled).FindAsync(new[] { "Bridge.GetExcerpts" }, 0, 5, default);

        Assert.Equal(new[] { (other, 3) }, Places(result));
        Assert.Empty(result.UnresolvedSymbols);
        lock (_log) Assert.Contains(_log, l => l.Contains(_caller) && l.Contains("skipped"));
    }

    [Fact]
    public async Task A_cancelled_lookup_is_still_cancelled()
    {
        _editor.References["Bridge.GetExcerpts"] = new() { new ReferenceSite(_caller, 11) };
        using var cancelled = new CancellationTokenSource();
        _editor.BeforeFindReferences = _ => cancelled.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Excerpts(Settled).FindAsync(new[] { "Bridge.GetExcerpts" }, 0, 5, cancelled.Token));
    }

    // --- No declaration named at all after a move (the 2026-12-19 e2e: a git mv, then a rename found no usages) ---

    private const string UsesWithBridge = "class Uses\n{\n    private readonly Bridge _bridge = new();\n    void A() => _bridge.GetExcerpts();\n}\n";

    /// <summary>The excerpts with the app's outline built from the workspace as it is now.</summary>
    private async Task<ReferenceExcerpts> WithOutlineAsync(ReferenceExcerptTiming timing, HostClock? clock = null)
    {
        var map = new SymbolMap(_editor, new WonderBuild.Hands.Host.Locator.CoreLocator(), _ => { });
        await map.BuildAsync(SymbolMap.DefaultMaxFiles, null, null, default);
        return new ReferenceExcerpts(_editor, line => { lock (_log) _log.Add(line); }, timing, clock, outline: map);
    }

    [Fact]
    public async Task A_declaration_the_language_service_does_not_name_is_found_in_the_outline_and_its_references_asked_there()
    {
        string moved = _editor.Write("src/Core/Ipc/IpcModels.cs", BridgeSource);
        _editor.SetFileReferences(moved, "Bridge.GetExcerpts", new ReferenceSite(_caller, 11));
        var excerpts = await WithOutlineAsync(Settled);

        var result = await excerpts.FindAsync(new[] { "Bridge.GetExcerpts" }, 0, 5, default);

        Assert.Equal(new[] { (moved, "Bridge.GetExcerpts") }, _editor.FileReferenceQueries);
        Assert.Equal(new[] { (_caller, 12) }, Places(result));
        Assert.Empty(result.UnresolvedSymbols);
        lock (_log) Assert.DoesNotContain(_log, l => l.Contains("by text"));
    }

    [Fact]
    public async Task Without_references_at_the_outlines_declaration_the_symbol_is_not_looked_up_and_nothing_is_read_by_text()
    {
        string moved = _editor.Write("src/Core/Ipc/IpcModels.cs", BridgeSource);
        _editor.Write("src/Uses.cs", UsesWithBridge);
        var excerpts = await WithOutlineAsync(Settled);

        var result = await excerpts.FindAsync(new[] { "Bridge.GetExcerpts", "Bridge.Renamed" }, 0, 10, default);

        Assert.Equal(new[] { (moved, "Bridge.GetExcerpts") }, _editor.FileReferenceQueries);
        Assert.Empty(result.Excerpts);
        Assert.Equal(new[] { "Bridge.GetExcerpts" }, result.NotCheckedSymbols);
        Assert.Equal(new[] { "Bridge.Renamed" }, result.UnresolvedSymbols); // nobody declares it
    }

    // --- Waiting only where it can help, within one deadline (the 2026-12-19 e2e: 20 s waits for names that do not exist) ---

    [Fact]
    public async Task Just_after_connecting_a_symbol_the_outline_does_not_declare_is_not_waited_for()
    {
        _editor.Write("src/Core/Ipc/IpcModels.cs", BridgeSource);
        int queries = 0;
        _editor.BeforeFindReferences = _ => queries++;
        var excerpts = await WithOutlineAsync(JustConnected);

        var result = await excerpts.FindAsync(new[] { "Bridge.Renamed" }, 0, 5, default);

        Assert.Equal(1, queries);
        Assert.Equal(new[] { "Bridge.Renamed" }, result.UnresolvedSymbols);
        Assert.Null(result.NotCheckedSymbols);
        lock (_log) Assert.DoesNotContain(_log, l => l.Contains("may still be loading"));
    }

    [Fact]
    public async Task Just_after_connecting_a_symbol_the_outline_declares_is_still_waited_for()
    {
        _editor.Write("src/Core/Ipc/IpcModels.cs", BridgeSource);
        int queries = 0;
        _editor.BeforeFindReferences = symbol =>
        {
            if (++queries == 3) _editor.References[symbol] = new() { new ReferenceSite(_caller, 11) };
        };
        var excerpts = await WithOutlineAsync(JustConnected);

        var result = await excerpts.FindAsync(new[] { "Bridge.GetExcerpts" }, 0, 5, default);

        Assert.Equal(3, queries);
        Assert.Equal(new[] { (_caller, 12) }, Places(result));
    }

    [Fact]
    public async Task Once_the_language_service_knows_one_symbol_the_others_are_not_waited_for()
    {
        _editor.References["Known.Member"] = new() { new ReferenceSite(_caller, 11) };
        var queries = new List<string>();
        _editor.BeforeFindReferences = symbol => { lock (queries) queries.Add(symbol); };

        var result = await Excerpts(JustConnected).FindAsync(new[] { "Known.Member", "Missing.Member" }, 0, 5, default);

        Assert.Equal(1, queries.Count(q => q == "Missing.Member"));
        Assert.Equal(new[] { "Missing.Member" }, result.UnresolvedSymbols);
        Assert.Equal(new[] { (_caller, 12) }, Places(result));
    }

    [Fact]
    public async Task The_deadline_ends_a_wait_for_a_loading_language_service_and_the_symbol_is_reported_not_looked_up()
    {
        _editor.Write("src/Core/Ipc/IpcModels.cs", BridgeSource);
        var timing = JustConnected with { SettlingWindow = Never, SettlingMaxWait = Never, SettlingPoll = TimeSpan.FromMilliseconds(5), RequestMaxTime = TimeSpan.FromMilliseconds(100) };
        var excerpts = await WithOutlineAsync(timing);

        var watch = Stopwatch.StartNew();
        var result = await excerpts.FindAsync(new[] { "Bridge.GetExcerpts", "Bridge.Renamed" }, 0, 5, default).WaitAsync(Hang);

        Assert.True(watch.ElapsedMilliseconds >= 100, $"waited only {watch.Elapsed}");
        Assert.Equal(new[] { "Bridge.GetExcerpts" }, result.NotCheckedSymbols);
        Assert.Equal(new[] { "Bridge.Renamed" }, result.UnresolvedSymbols);
        lock (_log) Assert.Contains(_log, l => l.Contains("not looked up in time (100 ms): [Bridge.GetExcerpts]"));
    }

    [Fact]
    public async Task The_deadline_keeps_the_usages_found_in_existing_files_and_reports_the_rest_not_looked_up()
    {
        string old = _editor.PathOf("src/Contracts/Uses.cs");
        _editor.References["Bridge.GetExcerpts"] = new() { new ReferenceSite(_caller, 11), new ReferenceSite(old, 3) };
        var timing = Settled with { StaleMaxWait = Never, StaleFirstPause = TimeSpan.FromMilliseconds(5), StaleMaxPause = TimeSpan.FromMilliseconds(5), RequestMaxTime = TimeSpan.FromMilliseconds(100) };

        var watch = Stopwatch.StartNew();
        var result = await Excerpts(timing).FindAsync(new[] { "Bridge.GetExcerpts" }, 0, 5, default).WaitAsync(Hang);

        Assert.True(watch.ElapsedMilliseconds >= 100, $"waited only {watch.Elapsed}");
        Assert.Equal(new[] { (_caller, 12) }, Places(result));
        Assert.Equal(new[] { "Bridge.GetExcerpts" }, result.NotCheckedSymbols);
        Assert.Empty(result.UnresolvedSymbols);
    }

    [Fact]
    public async Task The_deadline_cuts_a_language_service_call_still_running_and_keeps_what_was_found()
    {
        using var editor = new SlowReferencesEditor("Slow.Member");
        string caller = editor.Write("src/Caller.cs", "class Caller\n{\n    void A() { }\n}\n");
        editor.References["Known.Member"] = new() { new ReferenceSite(caller, 2) };
        var log = new List<string>();
        var timing = Settled with { RequestMaxTime = TimeSpan.FromMilliseconds(100) };

        var watch = Stopwatch.StartNew();
        var result = await new ReferenceExcerpts(editor, line => { lock (log) log.Add(line); }, timing).FindAsync(new[] { "Known.Member", "Slow.Member" }, 0, 5, default).WaitAsync(Hang);

        Assert.True(watch.ElapsedMilliseconds >= 90, $"waited only {watch.Elapsed}");
        Assert.Equal(new[] { caller }, result.Excerpts.Select(e => e.FilePath));
        Assert.Equal(new[] { "Slow.Member" }, result.NotCheckedSymbols);
        lock (log) Assert.Contains(log, l => l.Contains("still running at the request's deadline; cut off"));
    }

    [Fact]
    public async Task The_callers_cancellation_still_ends_a_lookup_with_a_cancellation()
    {
        using var editor = new SlowReferencesEditor("Slow.Member");
        using var cancelled = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new ReferenceExcerpts(editor, _ => { }, Settled).FindAsync(new[] { "Slow.Member" }, 0, 5, cancelled.Token));
    }

    [Fact]
    public async Task Every_symbol_is_asked_for_at_once_and_the_answer_keeps_the_requests_order()
    {
        string[] symbols = { "A.One", "B.Two", "C.Three" };
        using var editor = new AllAskedEditor(symbols.Length);
        foreach (string symbol in symbols)
        {
            editor.References[symbol] = new() { new ReferenceSite(editor.Write($"src/{symbol}.cs", $"uses {symbol}\n"), 0) };
        }

        var result = await new ReferenceExcerpts(editor, _ => { }, Settled with { RequestMaxTime = TimeSpan.FromSeconds(5) }).FindAsync(symbols, 0, 5, default);

        Assert.Null(result.NotCheckedSymbols);
        Assert.Equal(symbols, result.Excerpts.Select(e => e.Symbol));
    }

    [Fact]
    public async Task Usages_past_the_excerpts_are_counted_by_file_and_a_missing_file_among_them_is_not_waited_for()
    {
        string other = _editor.Write("src/Other.cs", "class Other { }\n");
        int queries = 0;
        _editor.BeforeFindReferences = _ => queries++;
        _editor.References["Bridge.GetExcerpts"] = new()
        {
            new ReferenceSite(_caller, 11), new ReferenceSite(_caller, 30),
            new ReferenceSite(other, 1), new ReferenceSite(_caller, 35), new ReferenceSite(other, 4), new ReferenceSite(_editor.PathOf("src/Gone.cs"), 2)
        };
        _editor.References["Few.Uses"] = new() { new ReferenceSite(_caller, 11) };

        var result = await Excerpts(Settled).FindAsync(new[] { "Bridge.GetExcerpts", "Few.Uses" }, 0, 2, default);

        Assert.Equal(2, queries); // one for each symbol: the missing file is not among the usages shown
        Assert.Equal(2, result.Excerpts.Count(e => e.Symbol == "Bridge.GetExcerpts"));
        var more = Assert.Single(result.MoreUsages!);
        Assert.Equal("Bridge.GetExcerpts", more.Symbol);
        Assert.Equal(new[] { (other, 2), (_caller, 1) }, more.Files.Select(f => (f.FilePath, f.Count)));
        Assert.False(more.AtLeast);
    }

    [Fact]
    public async Task As_many_usages_as_were_asked_for_are_reported_as_at_least_that_many()
    {
        _editor.References["Bridge.GetExcerpts"] = Enumerable.Range(0, 80).Select(i => new ReferenceSite(_caller, i)).ToList();

        var result = await Excerpts(Settled).FindAsync(new[] { "Bridge.GetExcerpts" }, 0, 8, default);

        var more = Assert.Single(result.MoreUsages!);
        Assert.Equal(42, more.Files.Sum(f => f.Count));
        Assert.True(more.AtLeast);
    }

    /// <summary>One lookup of a symbol the language service never answers: the clock runs to the request's limit.</summary>
    private static async Task<ReferenceExcerptsPayload> TimeOutAsync(ReferenceExcerpts excerpts, ManualClock clock)
    {
        var lookup = excerpts.FindAsync(new[] { "Slow.Member" }, 0, 5, default);
        clock.Advance(ReferenceExcerptTiming.Default.RequestMaxTime);
        return await lookup;
    }

    [Fact]
    public async Task Lookups_that_run_out_of_time_again_two_minutes_later_turn_usages_off_and_then_answer_at_once()
    {
        using var editor = new SlowReferencesEditor("Slow.Member");
        var clock = new ManualClock();
        var log = new List<string>();
        var excerpts = new ReferenceExcerpts(editor, line => { lock (log) log.Add(line); }, clock: clock);
        clock.Advance(TimeSpan.FromMinutes(5));

        Assert.False((await TimeOutAsync(excerpts, clock)).UsagesOff);
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.False((await TimeOutAsync(excerpts, clock)).UsagesOff); // the same slow spell: one task may ask three times
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.True((await TimeOutAsync(excerpts, clock)).UsagesOff);
        lock (log) Assert.Single(log, l => l.Contains("off until the editor connects again"));

        int asked = 0;
        editor.BeforeFindReferences = _ => asked++;
        var off = excerpts.FindAsync(new[] { "Known.Member", "Slow.Member" }, 0, 5, default);
        Assert.True(off.IsCompleted); // no wait: the clock did not move
        Assert.True((await off).UsagesOff);
        Assert.Equal(new[] { "Known.Member", "Slow.Member" }, (await off).NotCheckedSymbols); // "not looked up", never "no usages"
        Assert.Equal(0, asked);
    }

    [Fact]
    public async Task A_lookup_in_time_between_two_slow_ones_keeps_usages_on()
    {
        using var editor = new SlowReferencesEditor("Slow.Member");
        editor.References["Known.Member"] = new();
        var clock = new ManualClock();
        var excerpts = new ReferenceExcerpts(editor, _ => { }, clock: clock);
        clock.Advance(TimeSpan.FromMinutes(5));

        await TimeOutAsync(excerpts, clock);
        clock.Advance(TimeSpan.FromMinutes(3));
        Assert.False((await excerpts.FindAsync(new[] { "Known.Member" }, 0, 5, default)).UsagesOff);
        Assert.False((await TimeOutAsync(excerpts, clock)).UsagesOff);
    }

    [Fact]
    public async Task Slow_lookups_while_the_editor_has_just_connected_or_misses_projects_do_not_count()
    {
        using var editor = new SlowReferencesEditor("Slow.Member");
        var clock = new ManualClock();
        bool missing = false;
        var excerpts = new ReferenceExcerpts(editor, _ => { }, clock: clock, projectsMissing: () => missing);

        await TimeOutAsync(excerpts, clock); // 8 s after connecting
        clock.Advance(TimeSpan.FromMinutes(3));
        Assert.False((await TimeOutAsync(excerpts, clock)).UsagesOff); // the first that counts
        missing = true;
        clock.Advance(TimeSpan.FromMinutes(3));
        Assert.False((await TimeOutAsync(excerpts, clock)).UsagesOff);
        missing = false;
        Assert.True((await TimeOutAsync(excerpts, clock)).UsagesOff);
    }

    /// <summary>Answers no references request until as many as expected are waiting: asked one by one, none is ever answered.</summary>
    private sealed class AllAskedEditor(int expected) : FakeEditorHost, IEditorHost
    {
        private readonly TaskCompletionSource _allAsked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _asked;

        async Task<IReadOnlyList<ReferenceSite>?> IEditorHost.FindReferencesAsync(string symbol, int maxSites, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _asked) == expected) _allAsked.SetResult();
            await _allAsked.Task.WaitAsync(cancellationToken);
            return await FindReferencesAsync(symbol, maxSites, cancellationToken);
        }
    }

    /// <summary>An editor whose references request for one symbol answers only when cancelled (a re-indexing C# server).</summary>
    private sealed class SlowReferencesEditor : FakeEditorHost, IEditorHost
    {
        private readonly string _slow;

        public SlowReferencesEditor(string slow) => _slow = slow;

        async Task<IReadOnlyList<ReferenceSite>?> IEditorHost.FindReferencesAsync(string symbol, int maxSites, CancellationToken cancellationToken)
        {
            if (symbol == _slow) await Task.Delay(Timeout.Infinite, cancellationToken);
            return await FindReferencesAsync(symbol, maxSites, cancellationToken);
        }
    }

    [Fact]
    public async Task With_the_outline_a_symbol_the_language_service_answers_or_nobody_declares_behaves_as_before()
    {
        _editor.Write("src/Core/Ipc/IpcModels.cs", BridgeSource);
        _editor.Write("src/Uses.cs", UsesWithBridge);
        _editor.References["Bridge.GetExcerpts"] = new() { new ReferenceSite(_caller, 30) };
        var excerpts = await WithOutlineAsync(Settled);

        var result = await excerpts.FindAsync(new[] { "Bridge.GetExcerpts", "Missing.Member" }, 0, 5, default);

        Assert.Equal(new[] { (_caller, 31) }, Places(result));
        Assert.Equal(new[] { "Missing.Member" }, result.UnresolvedSymbols);
        Assert.Empty(_editor.FileReferenceQueries);
        lock (_log) Assert.DoesNotContain(_log, l => l.Contains("outline"));
    }

    [Fact]
    public async Task Excerpts_ask_a_files_symbols_once_even_from_an_editor_that_says_not_ready()
    {
        using var editor = new NotReadyEditor();
        var readiness = SymbolReadiness.For(editor);
        readiness.Timing = new SymbolReadinessTiming(new[] { 1, 1 }, new[] { 1, 1, 1 }, 200, 1);
        string seen = editor.Write("src/seen.ts", "export class S {}\n");
        var range = new TextRange(new TextPosition(0, 0), new TextPosition(0, 18));
        editor.Symbols[seen] = new[] { new DocumentSymbol("S", "", 5, range, range, Array.Empty<DocumentSymbol>()) };
        await SymbolMap.DocumentSymbolsAsync(editor, seen, "", default); // the kind has a provider: an empty answer means "loading"
        string caller = editor.Write("src/caller.ts", "bridge.getExcerpts();\n");
        editor.References["Bridge.getExcerpts"] = new() { new ReferenceSite(caller, 0) };
        int before = editor.SymbolRequests;

        var result = await new ReferenceExcerpts(editor, _ => { }, Settled).FindAsync(new[] { "Bridge.getExcerpts" }, 0, 5, default);

        Assert.Single(result.Excerpts);
        Assert.Equal(1, editor.SymbolRequests - before);
    }

    /// <summary>A plugin that answers "not ready" for every file without symbols (the VS Code plugin's rule).</summary>
    private sealed class NotReadyEditor : FakeEditorHost, IDocumentSymbolReadiness
    {
        public int SymbolRequests;

        public Task<DocumentSymbolsAnswer> GetDocumentSymbolsOrNotReadyAsync(string filePath, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref SymbolRequests);
            return Task.FromResult(Symbols.TryGetValue(filePath, out var symbols) && symbols.Count > 0
                ? new DocumentSymbolsAnswer(symbols, false)
                : DocumentSymbolsAnswer.NotReadyYet);
        }
    }

    [Theory]
    [InlineData("Bridge.GetExcerpts", "GetExcerpts")]
    [InlineData("Ns.Bridge.GetExcerpts(int, string)", "GetExcerpts")]
    [InlineData("List<T>", "List")]
    [InlineData("Run", "Run")]
    public void The_member_name_is_the_last_dotted_part_without_parameters_or_type_arguments(string symbol, string expected)
    {
        Assert.Equal(expected, ReferenceExcerpts.MemberName(symbol));
    }
}
