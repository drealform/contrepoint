using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Rpc;

namespace WonderBuild.Hands.Host.Workspace;

/// <summary>
/// Waits for an editor's language servers, for editors whose symbol
/// provider can say it is not ready (<see cref="IDocumentSymbolReadiness"/>, the plugin's <c>{ notReady: true }</c>).
/// An answer that is a list or null is final, so an editor that never says "not ready" is asked once, as before.
/// One per editor (<see cref="For"/>): what it learns lasts the session.
/// </summary>
public sealed class SymbolReadiness
{
    private static readonly ConditionalWeakTable<IEditorHost, SymbolReadiness> PerEditor = new();

    /// <summary>
    /// The language servers the symbol map probes, by the extensions each answers for (PROBED_LANGUAGES). A not-ready
    /// file of these kinds is outlined as final only once its server has answered with symbols this session; files of
    /// other kinds have no probe, and theirs is final once a file of the same extension has answered with symbols
    /// (<see cref="EmptyOutlineIsFinal"/>).
    /// </summary>
    private static readonly Dictionary<string, string> ProbedLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        [".cs"] = "C#",
        [".ts"] = "TypeScript", [".tsx"] = "TypeScript", [".mts"] = "TypeScript", [".cts"] = "TypeScript",
        [".js"] = "TypeScript", [".jsx"] = "TypeScript", [".mjs"] = "TypeScript", [".cjs"] = "TypeScript",
    };

    /// <summary>The languages probed: each asks about files of any of its extensions in <see cref="ProbedLanguages"/>.</summary>
    private static readonly string[] Probes = ProbedLanguages.Values.Distinct(StringComparer.Ordinal).ToArray();

    /// <summary>A few files per probe, since any one of them may have no symbols.</summary>
    private const int FilesPerProbe = 3;

    private readonly ConcurrentDictionary<string, byte> _kindsWithSymbols = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>When each kind first answered "not ready" (on <see cref="Clock"/>), for kinds that are not probed.</summary>
    private readonly ConcurrentDictionary<string, TimeSpan> _firstNotReady = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _readyLanguages = new(StringComparer.Ordinal);
    private readonly object _probeLock = new();

    /// <summary>
    /// Each language's probe, started once it had files to ask about: a first map scoped to TypeScript files does not
    /// settle C# for the session, and a later map with C# files probes it then.
    /// </summary>
    private readonly Dictionary<string, Task> _languageReady = new(StringComparer.Ordinal);

    /// <summary>The readiness of this editor's language servers, kept for the editor's lifetime.</summary>
    public static SymbolReadiness For(IEditorHost editor) => PerEditor.GetValue(editor, _ => new SymbolReadiness());

    /// <summary>The waits; tests shorten them.</summary>
    public SymbolReadinessTiming Timing { get; set; } = SymbolReadinessTiming.Default;

    /// <summary>The clock <see cref="EmptyOutlineIsFinal"/> measures a kind's wait on; a test passes its own.</summary>
    public HostClock Clock { get; set; } = HostClock.System;

    /// <summary>
    /// The file returned symbols: its kind has a provider (an empty answer for it later means "still loading"), and a
    /// probed language's server is ready.
    /// </summary>
    public void RecordSymbolsReturned(string filePath, int symbolCount)
    {
        if (symbolCount <= 0) return;
        string kind = KindOf(filePath);
        if (kind.Length == 0) return;
        _kindsWithSymbols[kind] = 0;
        if (ProbedLanguages.TryGetValue(kind, out string? language)) _readyLanguages[language] = 0;
    }

    /// <summary>Files of this kind have returned symbols this session (hasKnownSymbolProvider).</summary>
    public bool HasKnownSymbolProvider(string filePath) => _kindsWithSymbols.ContainsKey(KindOf(filePath));

    /// <summary>
    /// A not-ready answer for this file can be outlined (and cached) as final (emptyOutlineIsFinal): its language server
    /// is known to be up, as it has answered with symbols this session: a probed language for any of its extensions, any
    /// other kind for a file of the same extension. A kind that is not probed and has never answered with symbols is
    /// final too once <see cref="SymbolReadinessTiming.ReadinessCapMs"/> have passed since its first "not ready" answer
    /// (the probes' own wait): by then it most likely has no server at all. Until then the empty outline is not cached
    /// and the file is asked again on the next map.
    /// </summary>
    /// <remarks>
    /// INVARIANT: an empty answer given while the editor said "not ready" is never final for a kind no server has
    /// answered for, within the wait. VS Code says "not ready" for every empty answer, and only C# and TypeScript are
    /// probed: before, a Python or Rust file outlined while its server loaded stayed empty in the cache until the file
    /// changed. The wait bounds the cost for a kind with no extension for it: its files are asked again on each map for
    /// that long only.
    /// </remarks>
    public bool EmptyOutlineIsFinal(string filePath)
    {
        string kind = KindOf(filePath);
        if (ProbedLanguages.TryGetValue(kind, out string? language)) return _readyLanguages.ContainsKey(language);
        if (_kindsWithSymbols.ContainsKey(kind)) return true;
        return _firstNotReady.TryGetValue(kind, out var since) && (Clock.Now - since).TotalMilliseconds >= Timing.ReadinessCapMs;
    }

    /// <summary>The file's kind answered "not ready": the first such answer starts its wait (<see cref="EmptyOutlineIsFinal"/>).</summary>
    private void RecordNotReady(string filePath)
    {
        string kind = KindOf(filePath);
        if (kind.Length > 0 && !ProbedLanguages.ContainsKey(kind)) _firstNotReady.TryAdd(kind, Clock.Now);
    }

    /// <summary>
    /// The file's symbols from the editor. A not-ready answer is asked again: after short pauses
    /// (<see cref="SymbolReadinessTiming.RetryDelaysMs"/>), then, for a kind that has returned symbols before, over about
    /// 20 s (<see cref="SymbolReadinessTiming.ServerWaitDelaysMs"/>), as a server still loading a project answers.
    /// Without <paramref name="waitForServer"/>, asked once. Still not ready after that: <see cref="DocumentSymbolsAnswer.NotReady"/>.
    /// </summary>
    public async Task<DocumentSymbolsAnswer> GetAsync(IEditorHost editor, string filePath, bool waitForServer, CancellationToken ct, Action<string>? log = null)
    {
        if (editor is not IDocumentSymbolReadiness readiness)
        {
            var symbols = await editor.GetDocumentSymbolsAsync(filePath, ct).ConfigureAwait(false);
            RecordSymbolsReturned(filePath, symbols?.Count ?? 0);
            return new DocumentSymbolsAnswer(symbols, NotReady: false);
        }

        var timing = Timing;
        for (int attempt = 0; ; attempt++)
        {
            var answer = await readiness.GetDocumentSymbolsOrNotReadyAsync(filePath, ct).ConfigureAwait(false);
            if (!answer.NotReady) return Recorded(filePath, answer);
            RecordNotReady(filePath);
            if (!waitForServer || attempt >= timing.RetryDelaysMs.Count) break;
            await Task.Delay(timing.RetryDelaysMs[attempt], ct).ConfigureAwait(false);
        }
        if (!waitForServer || !HasKnownSymbolProvider(filePath)) return DocumentSymbolsAnswer.NotReadyYet;

        int waitedMs = 0;
        foreach (int delayMs in timing.ServerWaitDelaysMs)
        {
            await Task.Delay(delayMs, ct).ConfigureAwait(false);
            waitedMs += delayMs;
            var answer = await readiness.GetDocumentSymbolsOrNotReadyAsync(filePath, ct).ConfigureAwait(false);
            if (!answer.NotReady)
            {
                log?.Invoke($"Language server answered for {filePath} after {waitedMs} ms.");
                return Recorded(filePath, answer);
            }
        }
        log?.Invoke($"The language server returned no symbols for {filePath} after {waitedMs} ms, although it has returned symbols for " +
                    $"other '{KindOf(filePath)}' files this session; it is likely still loading.");
        return DocumentSymbolsAnswer.NotReadyYet;
    }

    /// <summary>
    /// Resolves once each probed language with files among <paramref name="candidates"/> has answered (with symbols, or
    /// with a final list or null), or after <see cref="SymbolReadinessTiming.ReadinessCapMs"/>. Each language's probe
    /// runs once per editor, the first time it has candidates, and is shared by every later call: on a window that just
    /// opened, the symbol map waits for the language servers instead of outlining hundreds of files as empty. Nothing to
    /// wait for from an editor that cannot say "not ready".
    /// </summary>
    public Task WhenLanguageServersReadyAsync(IEditorHost editor, IEnumerable<string> candidates, Action<string> log, CancellationToken ct)
    {
        if (editor is not IDocumentSymbolReadiness readiness) return Task.CompletedTask;
        var waits = new List<Task>();
        lock (_probeLock)
        {
            List<string>? files = null;
            foreach (string language in Probes)
            {
                if (!_languageReady.TryGetValue(language, out var ready))
                {
                    files ??= candidates.ToList();
                    var probed = files.Where(f => ProbedLanguages.TryGetValue(KindOf(f), out string? l) && l == language).Take(FilesPerProbe).ToList();
                    if (probed.Count == 0) continue;
                    ready = ProbeUntilReadyAsync(readiness, probed, language, DateTime.UtcNow, Timing, log);
                    _languageReady[language] = ready;
                }
                waits.Add(ready);
            }
        }
        return waits.Count == 0 ? Task.CompletedTask : WaitAsync(Task.WhenAll(waits), ct);
    }

    private async Task ProbeUntilReadyAsync(IDocumentSymbolReadiness editor, IReadOnlyList<string> files, string language, DateTime startedAt, SymbolReadinessTiming timing, Action<string> log)
    {
        if (files.Count == 0) return;
        try
        {
            for (int attempt = 1; ; attempt++)
            {
                foreach (string file in files)
                {
                    DocumentSymbolsAnswer answer;
                    try
                    {
                        answer = await editor.GetDocumentSymbolsOrNotReadyAsync(file, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is TimeoutException or RpcException)
                    {
                        log($"{language} probe error: {ex.Message}");
                        continue;
                    }
                    // A final answer (even an empty list or no provider) is all there is to wait for.
                    if (!answer.NotReady)
                    {
                        Recorded(file, answer);
                        if (attempt > 1) log($"{language} language server ready after {(int)(DateTime.UtcNow - startedAt).TotalMilliseconds} ms.");
                        return;
                    }
                }
                if ((DateTime.UtcNow - startedAt).TotalMilliseconds >= timing.ReadinessCapMs)
                {
                    log($"{language} language server returned no symbols within {timing.ReadinessCapMs} ms; outlining anyway.");
                    return;
                }
                if (attempt == 1) log($"{language} language server not ready; waiting up to {timing.ReadinessCapMs / 1000} s.");
                await Task.Delay(timing.ReadinessPollMs).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // The editor is gone: nothing to wait for. Never let a failed probe fail every later request.
            log($"{language} readiness check ended: {ex.Message}");
        }
    }

    private DocumentSymbolsAnswer Recorded(string filePath, DocumentSymbolsAnswer answer)
    {
        RecordSymbolsReturned(filePath, answer.Symbols?.Count ?? 0);
        return answer;
    }

    /// <summary>The shared task, given up by this caller alone when <paramref name="ct"/> is cancelled.</summary>
    private static async Task WaitAsync(Task task, CancellationToken ct)
    {
        if (!ct.CanBeCanceled || task.IsCompleted)
        {
            await task.ConfigureAwait(false);
            return;
        }
        var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using (ct.Register(() => cancelled.TrySetResult(true)))
        {
            if (await Task.WhenAny(task, cancelled.Task).ConfigureAwait(false) != task) ct.ThrowIfCancellationRequested();
        }
        await task.ConfigureAwait(false);
    }

    private static string KindOf(string filePath)
    {
        try
        {
            return Path.GetExtension(filePath) ?? string.Empty;
        }
        catch (ArgumentException)
        {
            return string.Empty;
        }
    }
}

/// <summary>
/// The waits of <see cref="SymbolReadiness"/>: pauses between quick retries (150 and 300 ms), the wait for a server
/// still loading (~20 s in all), and the symbol map's readiness probe (polled every second, for up to 60 s, well
/// under the app's 120 s symbol-map timeout).
/// </summary>
public sealed record SymbolReadinessTiming(IReadOnlyList<int> RetryDelaysMs, IReadOnlyList<int> ServerWaitDelaysMs, int ReadinessCapMs, int ReadinessPollMs)
{
    public static SymbolReadinessTiming Default { get; } = new(new[] { 150, 300 }, new[] { 1000, 2000, 4000, 6000, 7000 }, 60_000, 1_000);
}
