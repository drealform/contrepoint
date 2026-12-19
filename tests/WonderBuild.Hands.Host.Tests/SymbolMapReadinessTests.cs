using System.Collections.Concurrent;
using System.Text.Json;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Locator;
using WonderBuild.Hands.Host.Workspace;

namespace WonderBuild.Hands.Host.Tests;

/// <summary>
/// The symbol map with an editor that says "not ready" for every empty answer (VS Code's rule): an empty outline given
/// then is cached only once the kind's server is known to be up, whatever the language; and one file the editor does
/// not answer for in time is skipped, not the whole map.
/// </summary>
public sealed class SymbolMapReadinessTests : IDisposable
{
    private static readonly CoreLocator Locator = new();
    private static readonly SymbolReadinessTiming Quick = new(new[] { 1, 1 }, new[] { 1, 1, 1 }, ReadinessCapMs: 200, ReadinessPollMs: 1);

    private readonly ReadinessEditor _editor = new();
    private readonly ManualClock _clock = new();

    public SymbolMapReadinessTests()
    {
        SymbolReadiness.For(_editor).Timing = Quick;
        SymbolReadiness.For(_editor).Clock = _clock;
    }

    public void Dispose() => _editor.Dispose();

    private static DocumentSymbol Function(string name)
    {
        var range = new TextRange(new TextPosition(0, 0), new TextPosition(0, 10));
        return new DocumentSymbol(name, "", 12, range, range, Array.Empty<DocumentSymbol>());
    }

    private async Task<JsonElement> MapAsync() =>
        JsonSerializer.SerializeToElement(await new SymbolMap(_editor, Locator, _ => { }).BuildAsync(50, null, null, default));

    [Fact]
    public async Task An_empty_outline_given_while_not_ready_is_not_cached_until_the_kind_has_answered_with_symbols()
    {
        // Python is not probed: before, its empty "not ready" outline was cached until the file changed.
        string empty = _editor.Write("src/a.py", "x = 1\n");
        string full = _editor.Write("src/z.py", "def run():\n    pass\n");
        _editor.Symbols[full] = new[] { Function("run") };
        var map = new SymbolMap(_editor, Locator, _ => { });
        Assert.False(SymbolReadiness.For(_editor).EmptyOutlineIsFinal(empty));

        await map.BuildAsync(50, null, null, default); // a.py asked before any Python file answered: not cached
        Assert.True(SymbolReadiness.For(_editor).EmptyOutlineIsFinal(empty));
        await map.BuildAsync(50, null, null, default); // asked again, and now final: cached
        await map.BuildAsync(50, null, null, default); // from the cache

        Assert.Equal(2, _editor.Requests.Count(p => p == empty));
        Assert.Equal(1, _editor.Requests.Count(p => p == full));
    }

    [Fact]
    public async Task A_kind_that_never_answers_with_symbols_is_asked_again_only_until_the_probes_wait_has_passed()
    {
        string path = _editor.Write("src/a.rs", "fn main() {}\n");
        var map = new SymbolMap(_editor, Locator, _ => { });

        await map.BuildAsync(50, null, null, default);
        await map.BuildAsync(50, null, null, default);
        Assert.Equal(2, _editor.Requests.Count(p => p == path)); // within the wait: not cached

        _clock.Advance(TimeSpan.FromMilliseconds(Quick.ReadinessCapMs));
        Assert.True(SymbolReadiness.For(_editor).EmptyOutlineIsFinal(path));
        await map.BuildAsync(50, null, null, default); // asked once more, now final: cached
        await map.BuildAsync(50, null, null, default);

        Assert.Equal(3, _editor.Requests.Count(p => p == path));
    }

    [Fact]
    public async Task A_file_the_editor_does_not_answer_for_in_time_is_skipped_and_the_rest_are_outlined()
    {
        string ok = _editor.Write("src/a.py", "def run():\n    pass\n");
        _editor.Symbols[ok] = new[] { Function("run") };
        for (int i = 0; i < SymbolMap.MaxSkippedTimeouts; i++) _editor.TimingOut.Add(_editor.Write($"src/slow{i}.py", "x = 1\n"));

        var outlines = (await MapAsync()).GetProperty("outlines").EnumerateArray().ToList();

        Assert.Equal(new[] { ok }, outlines.Select(o => o.GetProperty("filePath").GetString()));
        Assert.Equal(1, outlines[0].GetProperty("symbols").GetArrayLength());
    }

    [Fact]
    public async Task An_editor_that_keeps_timing_out_ends_the_map_as_before()
    {
        for (int i = 0; i <= SymbolMap.MaxSkippedTimeouts; i++) _editor.TimingOut.Add(_editor.Write($"src/slow{i}.py", "x = 1\n"));

        await Assert.ThrowsAsync<TimeoutException>(MapAsync);
    }

    [Fact]
    public async Task Only_a_file_with_unsaved_edits_is_asked_for_its_buffer()
    {
        string clean = _editor.Write("src/clean.py", "def saved():\n    pass\n");
        string edited = _editor.Write("src/edited.py", "def saved():\n    pass\n");
        _editor.Symbols[clean] = new[] { Function("saved") };
        _editor.Symbols[edited] = new[] { Function("unsaved") };
        _editor.Open(clean, "def stale():\n    pass\n", dirty: false); // a clean buffer: the disk is what counts
        _editor.Open(edited, "def unsaved():\n    pass\n", dirty: true);

        var outlines = (await MapAsync()).GetProperty("outlines").EnumerateArray().ToList();

        var asked = _editor.OpenDocumentRequests.ToList();
        Assert.DoesNotContain(asked, p => string.Equals(Path.GetFullPath(p), clean, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(asked, p => string.Equals(Path.GetFullPath(p), edited, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, outlines.Count);
    }

    /// <summary>Answers "not ready" for every file without symbols, and times out for the files in <see cref="TimingOut"/>.</summary>
    private sealed class ReadinessEditor : FakeEditorHost, IDocumentSymbolReadiness
    {
        public ConcurrentQueue<string> Requests { get; } = new();
        public HashSet<string> TimingOut { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<DocumentSymbolsAnswer> GetDocumentSymbolsOrNotReadyAsync(string filePath, CancellationToken cancellationToken)
        {
            Requests.Enqueue(filePath);
            if (TimingOut.Contains(filePath)) return Task.FromException<DocumentSymbolsAnswer>(new TimeoutException($"No answer for {filePath}."));
            return Task.FromResult(Symbols.TryGetValue(filePath, out var symbols) && symbols.Count > 0
                ? new DocumentSymbolsAnswer(symbols, false)
                : DocumentSymbolsAnswer.NotReadyYet);
        }
    }
}
