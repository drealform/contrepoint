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
        var timing = JustConnected with { SettlingMaxWait = TimeSpan.FromMilliseconds(40), SettlingPoll = TimeSpan.FromMilliseconds(5) };

        var watch = Stopwatch.StartNew();
        var result = await Excerpts(timing).FindAsync(new[] { "Missing.Member" }, 0, 5, default);

        Assert.Equal(new[] { "Missing.Member" }, result.UnresolvedSymbols);
        Assert.InRange(watch.ElapsedMilliseconds, 40, 2_000);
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
    public async Task References_the_index_still_names_at_an_old_path_are_read_by_the_identifier_keeping_the_others()
    {
        string old = _editor.PathOf("src/Contracts/Uses.cs");
        string moved = _editor.Write("src/Core/Uses.cs", "class Uses\n{\n    void A() => bridge.GetExcerpts();\n    void B() { }\n    void C() => GetExcerptsCount();\n}\n");
        int queries = 0;
        _editor.BeforeFindReferences = _ => queries++;
        _editor.References["Bridge.GetExcerpts"] = new() { new ReferenceSite(_caller, 30), new ReferenceSite(old, 2) };

        var result = await Excerpts(Settled).FindAsync(new[] { "Bridge.GetExcerpts" }, 0, 5, default);

        Assert.True(queries > 1, "the language service is asked again before falling back to text");
        // The whole-word match finds GetExcerpts, not GetExcerptsCount.
        Assert.Equal(new[] { (_caller, 31), (moved, 3) }, Places(result));
        Assert.Empty(result.SkippedFiles!);
    }

    [Fact]
    public async Task Every_file_of_the_stale_name_is_read_so_no_caller_is_missed()
    {
        string first = _editor.Write("a/Uses.cs", "class A\n{\n    void Unrelated() { }\n}\n");
        string second = _editor.Write("b/Uses.cs", "class B\n{\n    void Call() => bridge.GetExcerpts();\n}\n");
        _editor.Write("bin/Uses.cs", "class Built { void Call() => bridge.GetExcerpts(); }");
        _editor.References["Bridge.GetExcerpts"] = new() { new ReferenceSite(_editor.PathOf("old/Uses.cs"), 2) };

        var result = await Excerpts(Settled).FindAsync(new[] { "Bridge.GetExcerpts" }, 0, 5, default);

        Assert.Equal(new[] { (second, 3) }, Places(result));
        Assert.DoesNotContain(first, result.Excerpts.Select(e => e.FilePath));
        Assert.Empty(result.SkippedFiles!);
    }

    [Fact]
    public async Task A_file_deleted_since_the_index_loaded_it_is_reported_in_skipped_files_without_failing_the_lookup()
    {
        string deleted = _editor.PathOf("src/Gone.cs");
        _editor.References["Bridge.GetExcerpts"] = new() { new ReferenceSite(_caller, 11), new ReferenceSite(deleted, 2) };

        var result = await Excerpts(Settled).FindAsync(new[] { "Bridge.GetExcerpts" }, 0, 5, default);

        Assert.Equal(new[] { (_caller, 12) }, Places(result));
        Assert.Empty(result.UnresolvedSymbols);
        Assert.Equal(new[] { deleted }, result.SkippedFiles);
        lock (_log) Assert.Contains(_log, l => l.Contains("not found anywhere"));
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
    public async Task A_declaration_the_index_still_names_at_its_old_path_is_found_in_the_file_of_that_name_and_its_references_asked_there()
    {
        string old = _editor.PathOf("src/Contracts/Ipc/IpcModels.cs");
        string moved = _editor.Write("src/Core/Ipc/IpcModels.cs", BridgeSource);
        // Another file of that name, declaring a GetExcerpts of another type: never taken for Bridge's.
        string other = _editor.Write("src/Other/IpcModels.cs", "public class Other\n{\n    public void GetExcerpts() { }\n}\n");
        _editor.SetFileReferences(other, "Other.GetExcerpts", new ReferenceSite(_caller, 30));
        int queries = 0;
        _editor.BeforeFindReferences = _ => queries++;
        _editor.Declarations["GetExcerpts"] = new() { old };
        _editor.Declarations["Bridge"] = new() { old };
        _editor.References["Bridge.GetExcerpts"] = new();
        _editor.SetFileReferences(moved, "Bridge.GetExcerpts", new ReferenceSite(_caller, 13));

        var result = await Excerpts(Settled).FindAsync(new[] { "Bridge.GetExcerpts" }, 0, 5, default);

        Assert.True(queries > 1, "the language service is asked again before the declaration is looked up by file name");
        Assert.Equal(new[] { (moved, "Bridge.GetExcerpts") }, _editor.FileReferenceQueries);
        Assert.Empty(result.UnresolvedSymbols);
        Assert.Equal(new[] { (_caller, 14) }, Places(result));
        Assert.Empty(result.SkippedFiles!);
    }

    [Fact]
    public async Task References_of_a_relocated_declaration_replace_the_stale_ones_and_their_stale_files_are_read_by_text()
    {
        string oldDeclaration = _editor.PathOf("src/Contracts/Ipc/IpcModels.cs");
        string moved = _editor.Write("src/Core/Ipc/IpcModels.cs", BridgeSource);
        string oldUses = _editor.PathOf("src/Contracts/Uses.cs");
        string movedUses = _editor.Write("src/Core/Uses.cs", "class Uses\n{\n    void A() => bridge.GetExcerpts();\n}\n");
        _editor.Declarations["GetExcerpts"] = new() { oldDeclaration };
        _editor.Declarations["Bridge"] = new() { oldDeclaration };
        // The stale answer: a use in a file that moved too, at a line that no longer holds it.
        _editor.References["Bridge.GetExcerpts"] = new() { new ReferenceSite(_editor.PathOf("src/Contracts/Gone.cs"), 7) };
        // At the relocated declaration: the caller, and a use the index still names at its old path.
        _editor.SetFileReferences(moved, "Bridge.GetExcerpts", new ReferenceSite(_caller, 30), new ReferenceSite(oldUses, 2));

        var result = await Excerpts(Settled).FindAsync(new[] { "Bridge.GetExcerpts" }, 0, 5, default);

        Assert.Equal(new[] { (_caller, 31), (movedUses, 3) }, Places(result));
        // Gone.cs came only from the stale answer, which the relocated declaration's references replaced.
        Assert.Empty(result.SkippedFiles!);
    }

    [Fact]
    public async Task A_relocated_declaration_the_language_service_does_not_know_yet_keeps_the_stale_answer_read_by_text()
    {
        string oldDeclaration = _editor.PathOf("src/Contracts/Ipc/IpcModels.cs");
        string moved = _editor.Write("src/Core/Ipc/IpcModels.cs", BridgeSource);
        string movedUses = _editor.Write("src/Core/Uses.cs", "class Uses\n{\n    void A() => bridge.GetExcerpts();\n}\n");
        _editor.Declarations["GetExcerpts"] = new() { oldDeclaration };
        _editor.Declarations["Bridge"] = new() { oldDeclaration };
        _editor.References["Bridge.GetExcerpts"] = new() { new ReferenceSite(_editor.PathOf("src/Contracts/Uses.cs"), 2) };
        // No SetFileReferences: like Visual Studio before its workspace picked up the moved file, the lookup answers null.

        var result = await Excerpts(Settled).FindAsync(new[] { "Bridge.GetExcerpts" }, 0, 5, default);

        Assert.Equal(new[] { (moved, "Bridge.GetExcerpts") }, _editor.FileReferenceQueries);
        Assert.Equal(new[] { (movedUses, 3) }, Places(result));
        Assert.Empty(result.UnresolvedSymbols);
    }

    [Fact]
    public async Task A_declaration_whose_file_was_deleted_and_found_nowhere_is_unresolved_and_its_file_skipped()
    {
        string deleted = _editor.PathOf("src/Contracts/Ipc/IpcModels.cs");
        _editor.Declarations["GetExcerpts"] = new() { deleted };
        _editor.Declarations["Bridge"] = new() { deleted };
        _editor.References["Bridge.GetExcerpts"] = new();

        var result = await Excerpts(Settled).FindAsync(new[] { "Bridge.GetExcerpts" }, 0, 5, default);

        Assert.Equal(new[] { "Bridge.GetExcerpts" }, result.UnresolvedSymbols);
        Assert.Empty(result.Excerpts);
        Assert.Equal(new[] { deleted }, result.SkippedFiles);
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
    public async Task Three_stale_declarations_share_one_budget_and_none_is_lost()
    {
        // A 2 s budget: one per symbol would take 6 s, so a slow runner's file reads (3 s on a Windows runner with a 500 ms
        // budget, 2026-12-19) still leave the two apart.
        var timing = Settled with { StaleMaxWait = TimeSpan.FromSeconds(2), StaleFirstPause = TimeSpan.FromMilliseconds(10), StaleMaxPause = TimeSpan.FromMilliseconds(20) };
        string old = _editor.PathOf("src/Contracts/Ipc/IpcModels.cs");
        string moved = _editor.Write("src/Core/Ipc/IpcModels.cs",
            "public class A\n{\n    public void GetExcerpts() { }\n}\npublic class B\n{\n    public void GetExcerpts() { }\n}\npublic class C\n{\n    public void GetExcerpts() { }\n}\n");
        _editor.Declarations["GetExcerpts"] = new() { old };
        var lines = new Dictionary<string, int> { ["A"] = 11, ["B"] = 13, ["C"] = 30 };
        foreach (var (type, line) in lines)
        {
            _editor.Declarations[type] = new() { old };
            _editor.References[$"{type}.GetExcerpts"] = new();
            _editor.SetFileReferences(moved, $"{type}.GetExcerpts", new ReferenceSite(_caller, line));
        }

        var watch = Stopwatch.StartNew();
        var result = await Excerpts(timing).FindAsync(new[] { "A.GetExcerpts", "B.GetExcerpts", "C.GetExcerpts" }, 0, 5, default);

        // One budget per symbol would take three (6 s); the margin up to that bound is for a slow machine.
        Assert.True(watch.ElapsedMilliseconds < 3 * 2000, $"the three lookups shared one 2 s budget (took {watch.ElapsedMilliseconds} ms)");
        Assert.Empty(result.UnresolvedSymbols);
        Assert.Equal(new[] { ("A.GetExcerpts", 12), ("B.GetExcerpts", 14), ("C.GetExcerpts", 31) },
            result.Excerpts.Select(e => (e.Symbol, e.StartLine)));
        Assert.Empty(result.SkippedFiles!);
    }

    [Fact]
    public async Task A_moved_file_whose_name_holds_glob_characters_is_found_by_its_exact_name()
    {
        string oldPage = _editor.PathOf("old/[id].tsx");
        string newPage = _editor.Write("app/[id].tsx", "export default function Page() {\n  return bridge.GetExcerpts();\n}\n");
        _editor.Write("app/xidy.tsx", "export default function Page() {\n  return bridge.GetExcerpts();\n}\n"); // looks alike to a glob
        _editor.References["Bridge.GetExcerpts"] = new() { new ReferenceSite(oldPage, 2) };

        var result = await Excerpts(Settled).FindAsync(new[] { "Bridge.GetExcerpts" }, 0, 5, default);

        Assert.Equal(new[] { (newPage, 2) }, Places(result));
        Assert.Empty(result.SkippedFiles!);
    }

    [Fact]
    public async Task Text_found_uses_stop_at_max_per_symbol()
    {
        _editor.Write("src/Core/Uses.cs", string.Join("\n\n", Enumerable.Range(0, 10).Select(i => $"var x{i} = bridge.GetExcerpts();")));
        _editor.References["Bridge.GetExcerpts"] = new() { new ReferenceSite(_editor.PathOf("src/Contracts/Uses.cs"), 2) };

        var result = await Excerpts(Settled).FindAsync(new[] { "Bridge.GetExcerpts" }, 0, 3, default);

        Assert.Equal(new[] { 1, 3, 5 }, result.Excerpts.Select(e => e.StartLine));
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
    private const string UsesWithoutBridge = "class Other\n{\n    void A() => thing.GetExcerpts();\n}\n";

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
    public async Task Without_references_at_the_outlines_declaration_uses_are_read_by_text_in_files_that_mention_the_type()
    {
        string moved = _editor.Write("src/Core/Ipc/IpcModels.cs", BridgeSource);
        string uses = _editor.Write("src/Uses.cs", UsesWithBridge);
        string other = _editor.Write("src/Other.cs", UsesWithoutBridge);
        var excerpts = await WithOutlineAsync(Settled with { StaleMaxWait = TimeSpan.FromSeconds(5) });
        // Unsaved typing moved the use two lines down: the open document's text is read, not the disk's.
        _editor.Open(uses, "class Uses\n{\n\n\n    private readonly Bridge _bridge = new();\n    void A() => _bridge.GetExcerpts();\n}\n");

        var result = await excerpts.FindAsync(new[] { "Bridge.GetExcerpts" }, 0, 10, default);

        Assert.Equal(new[] { (moved, "Bridge.GetExcerpts") }, _editor.FileReferenceQueries); // asked first; the service did not know it
        Assert.Equal(new[] { (moved, 5), (_caller, 12), (_caller, 14), (_caller, 31), (uses, 6) }.OrderBy(p => p.Item1).ThenBy(p => p.Item2),
            Places(result).OrderBy(p => p.Item1).ThenBy(p => p.Item2));
        // Other.cs calls a GetExcerpts too, but never names Bridge.
        Assert.DoesNotContain(other, result.Excerpts.Select(e => e.FilePath));
        Assert.Empty(result.UnresolvedSymbols);
        lock (_log) Assert.Single(_log, l => l.Contains("by text") && l.Contains("5 line(s) in 3 file(s)"));
    }

    [Fact]
    public async Task Uses_read_by_text_from_the_outline_stop_at_max_per_symbol()
    {
        _editor.Write("src/Core/Ipc/IpcModels.cs", BridgeSource);
        _editor.Write("src/Uses.cs", UsesWithBridge);
        var excerpts = await WithOutlineAsync(Settled with { StaleMaxWait = TimeSpan.FromSeconds(5) });

        var result = await excerpts.FindAsync(new[] { "Bridge.GetExcerpts" }, 0, 2, default);

        Assert.Equal(2, result.Excerpts.Count);
    }

    [Fact]
    public async Task Uses_are_read_by_text_even_when_the_requests_stale_index_budget_is_spent()
    {
        var clock = new ManualClock();
        string moved = _editor.Write("src/Core/Ipc/IpcModels.cs", BridgeSource);
        string uses = _editor.Write("src/Uses.cs", UsesWithBridge);
        // Waiting on the language service took the whole stale-index budget (30 ms) before the text search starts.
        _editor.BeforeFileReferences = (_, _, _) =>
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            return Task.CompletedTask;
        };
        var excerpts = await WithOutlineAsync(Settled, clock);

        var result = await excerpts.FindAsync(new[] { "Bridge.GetExcerpts" }, 0, 10, default);

        Assert.Equal(new[] { (moved, "Bridge.GetExcerpts") }, _editor.FileReferenceQueries);
        Assert.Contains((uses, 4), Places(result));
        Assert.Empty(result.UnresolvedSymbols);
    }

    [Fact]
    public async Task One_text_search_allowance_serves_the_whole_request_and_stops_the_search()
    {
        var clock = new ManualClock();
        _editor.Write("src/Core/Types.cs", "public class A\n{\n    public void Run() { }\n}\npublic class B\n{\n    public void Run() { }\n}\n");
        string uses = _editor.Write("src/Uses.cs", "class Uses\n{\n    A a; B b;\n    void X() { a.Run(); b.Run(); }\n}\n");
        // A's text search starts the 3 s allowance; B's lookup at its declaration then takes 10 s.
        _editor.BeforeFileReferences = (_, symbolPath, _) =>
        {
            if (symbolPath == "B.Run") clock.Advance(TimeSpan.FromSeconds(10));
            return Task.CompletedTask;
        };
        var excerpts = await WithOutlineAsync(Settled with { TextSearchMaxTime = TimeSpan.FromSeconds(3), RequestMaxTime = TimeSpan.FromSeconds(60) }, clock);

        var result = await excerpts.FindAsync(new[] { "A.Run", "B.Run" }, 0, 10, default);

        Assert.Contains(("A.Run", uses), result.Excerpts.Select(e => (e.Symbol, e.FilePath)));
        Assert.Equal(new[] { "B.Run" }, result.UnresolvedSymbols);
        lock (_log) Assert.Contains(_log, l => l.StartsWith("B.Run:") && l.Contains("searched 0 code file(s)") && l.Contains("allowance (3000 ms) is spent"));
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
        var timing = JustConnected with { SettlingPoll = TimeSpan.FromMilliseconds(5), RequestMaxTime = TimeSpan.FromMilliseconds(100) };
        var excerpts = await WithOutlineAsync(timing);

        var watch = Stopwatch.StartNew();
        var result = await excerpts.FindAsync(new[] { "Bridge.GetExcerpts", "Bridge.Renamed" }, 0, 5, default);

        Assert.InRange(watch.ElapsedMilliseconds, 100, 5_000);
        Assert.Equal(new[] { "Bridge.GetExcerpts" }, result.NotCheckedSymbols);
        Assert.Equal(new[] { "Bridge.Renamed" }, result.UnresolvedSymbols);
        lock (_log) Assert.Contains(_log, l => l.Contains("not looked up in time (100 ms): [Bridge.GetExcerpts]"));
    }

    [Fact]
    public async Task The_deadline_keeps_the_usages_found_in_existing_files_and_reports_the_rest_not_looked_up()
    {
        string old = _editor.PathOf("src/Contracts/Uses.cs");
        _editor.References["Bridge.GetExcerpts"] = new() { new ReferenceSite(_caller, 11), new ReferenceSite(old, 3) };
        var timing = Settled with { StaleMaxWait = TimeSpan.FromSeconds(20), StaleFirstPause = TimeSpan.FromMilliseconds(5), StaleMaxPause = TimeSpan.FromMilliseconds(5), RequestMaxTime = TimeSpan.FromMilliseconds(100) };

        var watch = Stopwatch.StartNew();
        var result = await Excerpts(timing).FindAsync(new[] { "Bridge.GetExcerpts" }, 0, 5, default);

        Assert.InRange(watch.ElapsedMilliseconds, 100, 5_000);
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
        var result = await new ReferenceExcerpts(editor, line => { lock (log) log.Add(line); }, timing).FindAsync(new[] { "Known.Member", "Slow.Member" }, 0, 5, default);

        Assert.InRange(watch.ElapsedMilliseconds, 90, 5_000);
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
    [InlineData("$store", "  const x = $store.value;", true)]
    [InlineData("$store", "  const x = my$store.value;", false)]
    [InlineData("~Dtor", "  ~Dtor() { }", true)]
    [InlineData("Run", "  RunAll();", false)]
    [InlineData("Run", "  x.Run();", true)]
    [InlineData("Run", "  _Run();", false)]
    public void A_name_read_by_text_matches_only_as_a_whole_identifier(string name, string line, bool expected)
    {
        Assert.Equal(expected, ReferenceExcerpts.WholeIdentifier(name).IsMatch(line));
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
