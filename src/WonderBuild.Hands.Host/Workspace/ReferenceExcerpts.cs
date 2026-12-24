using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Editor;

namespace WonderBuild.Hands.Host.Workspace;

/// <summary>
/// Usages of symbols with lines around them (<c>workspace/findReferenceExcerpts</c>), as VS Code Hands builds them
/// (referenceExcerpts.ts): the editor's language service finds the references; overlapping windows are merged and
/// each excerpt names its enclosing member. Uses outside the workspace folders (library or decompiled sources) are left
/// out. INVARIANT: only usages the language service confirms are given, never lines found by name (1.1.0 item 4): a symbol
/// whose answer still names files that are gone, or that only the app's outline knows, is reported as not looked up.
/// </summary>
public sealed class ReferenceExcerpts
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly IEditorHost _editor;
    private readonly Action<string> _log;
    private readonly ReferenceExcerptTiming _timing;
    private readonly HostClock _clock;
    private readonly TimeSpan _activatedAt;
    private readonly SymbolMap? _outline;
    private readonly Func<bool>? _projectsMissing;

    /// <summary>
    /// Usages asked of the language service per symbol: past the excerpts asked for they are only counted by file. It
    /// finds them all whatever is asked, so 50 took as long as 8 (1.1.0 item 19).
    /// </summary>
    private const int MaxSites = 50;

    private readonly object _offLock = new();
    private TimeSpan? _slowSince; // the first request out of time since one that was not
    private bool _off;

    /// <param name="outline">The app's own outline, asked for a symbol the language service names no declaration for.</param>
    /// <param name="projectsMissing">Whether the editor has projects it has not loaded: running out of time then says
    /// nothing about the solution's size.</param>
    public ReferenceExcerpts(IEditorHost editor, Action<string> log, ReferenceExcerptTiming? timing = null, HostClock? clock = null, SymbolMap? outline = null, Func<bool>? projectsMissing = null)
    {
        _projectsMissing = projectsMissing;
        _editor = editor;
        _log = log;
        _outline = outline;
        _timing = timing ?? ReferenceExcerptTiming.Default;
        _clock = clock ?? HostClock.System;
        // The editor connected (VS Code Hands: the extension activated): its language service may still be loading.
        _activatedAt = _clock.Now;
    }

    public async Task<ReferenceExcerptsPayload> FindAsync(IReadOnlyList<string> symbols, int contextLines, int maxPerSymbol, CancellationToken ct)
    {
        var excerpts = new List<ReferenceExcerpt>();
        var unresolved = new List<string>();
        var notChecked = new List<string>();
        var startedAt = _clock.Now;
        lock (_offLock)
        {
            if (_off) return new ReferenceExcerptsPayload(excerpts, unresolved, NotCheckedSymbols: symbols, UsagesOff: true);
        }
        var more = new List<MoreUsages>();
        var capped = new HashSet<string>(StringComparer.Ordinal);
        var files = new FileCheck(_editor, _clock, startedAt + _timing.StaleMaxWait, startedAt + _timing.RequestMaxTime, _log);

        var (sitesBySymbol, staleDeclarations) = await FindAllSitesAsync(symbols, maxPerSymbol, capped, files, ct).ConfigureAwait(false);
        var skipped = new List<string>();
        foreach (string symbol in symbols)
        {
            if (!sitesBySymbol.TryGetValue(symbol, out var found))
            {
                // The language service names no declaration: it may still answer at the one the app's outline has (a file
                // moved since its index loaded).
                var outlined = files.OutOfTime ? null : await AtOutlineDeclarationAsync(symbol, maxPerSymbol, files, ct).ConfigureAwait(false);
                if (outlined == null)
                {
                    // Declared, but the language service does not know it: not looked up, which is not "no usages".
                    bool declared = DeclaredInOutline(symbol) && (files.OutOfTime || _outline is { HasOutline: true });
                    (declared ? notChecked : unresolved).Add(symbol);
                    continue;
                }
                found = outlined;
            }

            // The wait for the index to catch up is over: what it still names in files that are gone is not looked up.
            var gone = found.Take(maxPerSymbol).Select(s => s.FilePath).Where(p => !files.Exists(p))
                .Concat(staleDeclarations.GetValueOrDefault(symbol) ?? Array.Empty<string>()).ToList();
            if (gone.Count > 0)
            {
                notChecked.Add(symbol);
                skipped.AddRange(gone.Except(skipped, StringComparer.OrdinalIgnoreCase));
            }
            var existing = found.Where(s => files.Exists(s.FilePath)).ToList();

            // The rest is counted, not read: the time goes into the excerpts.
            var rest = existing.Skip(maxPerSymbol)
                .GroupBy(s => s.FilePath, StringComparer.OrdinalIgnoreCase)
                .Select(g => new UsageFile(g.Key, g.Count())).ToList();
            if (rest.Count > 0) more.Add(new MoreUsages(symbol, rest, capped.Contains(symbol)));

            excerpts.AddRange(await BuildAsync(symbol, existing.Take(maxPerSymbol).ToList(), contextLines, files, ct).ConfigureAwait(false));
        }

        _log($"Resolved {excerpts.Count} excerpt(s); unresolved: [{string.Join(", ", unresolved)}]"
            + (skipped.Count > 0 ? $"; named by the index but gone: [{string.Join(", ", skipped)}]" : "")
            + (notChecked.Count > 0 ? $"; not looked up{(files.OutOfTime ? $" in time ({(long)_timing.RequestMaxTime.TotalMilliseconds} ms)" : "")}: [{string.Join(", ", notChecked)}]" : "")
            + $" in {(long)(_clock.Now - startedAt).TotalMilliseconds} ms.");
        bool off = TurnedOffBy(files.OutOfTime);
        return new ReferenceExcerptsPayload(excerpts, unresolved, skipped, NotCheckedSymbols: notChecked.Count > 0 ? notChecked : null,
            MoreUsages: more.Count > 0 ? more : null, UsagesOff: off);
    }

    /// <summary>
    /// Whether lookups are off after this one. INVARIANT: one slow spell never turns them off (a task may ask three times
    /// within it): a request must run out of time again <see cref="ReferenceExcerptTiming.OffAfter"/> or more after the
    /// first, with none in time between; and not while the editor has just connected or still misses projects. Off lasts
    /// for this connection, so a solution too large for the language service costs a few waits, not one per task.
    /// </summary>
    private bool TurnedOffBy(bool outOfTime)
    {
        lock (_offLock)
        {
            if (_off) return true;
            var now = _clock.Now;
            if (!outOfTime) _slowSince = null;
            else if (now - _activatedAt < _timing.SettlingWindow || _projectsMissing?.Invoke() == true) return false;
            else if (_slowSince is not { } since) _slowSince = now;
            else if (now - since >= _timing.OffAfter)
            {
                _off = true;
                _log($"Usage lookups keep running out of time ({(long)_timing.RequestMaxTime.TotalMilliseconds} ms): off until the editor connects again.");
            }
            return _off;
        }
    }

    /// <summary>
    /// Every symbol's reference sites as the language service gives them; a symbol it does not know has none. Unknown
    /// symbols are asked again while the language service may still be settling, and symbols whose sites name missing
    /// files, or whose declaration the index names only in missing files, while it may still be catching up
    /// (findAllDeclarations and findReferences in VS Code Hands). The second result: the symbols whose declaration is
    /// still named only in missing files when the wait ends, with those files.
    /// </summary>
    private async Task<(Dictionary<string, IReadOnlyList<ReferenceSite>> Found, Dictionary<string, IReadOnlyList<string>> StaleDeclarations)> FindAllSitesAsync(
        IReadOnlyList<string> symbols, int maxPerSymbol, HashSet<string> capped, FileCheck files, CancellationToken ct)
    {
        int maxSites = Math.Max(maxPerSymbol, MaxSites);
        var found = new Dictionary<string, IReadOnlyList<ReferenceSite>>(StringComparer.Ordinal);
        var staleDeclarations = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var pending = symbols.Distinct(StringComparer.Ordinal).ToList();
        var startedAt = _clock.Now;
        var stalePause = _timing.StaleFirstPause;
        var wasUnknown = new HashSet<string>(StringComparer.Ordinal);
        for (int attempt = 1; ; attempt++)
        {
            var unknown = new List<string>();
            var stale = new List<string>();
            var resolvedNow = new List<string>();
            // Asked at once (the app sends at most five): each request of the C# extension takes half a second or more
            // whatever it finds, so five took 4.8 s one after another and 2.6 s together (1.1.0 item 19).
            var answers = await Task.WhenAll(pending.Select(symbol =>
                files.BeforeDeadlineAsync(t => _editor.FindReferencesAsync(symbol, maxSites, t), ct))).ConfigureAwait(false);
            foreach (var (symbol, answered) in pending.Zip(answers))
            {
                if (answered == null)
                {
                    unknown.Add(symbol);
                    continue;
                }
                var sites = await files.InWorkspaceAsync(symbol, answered, ct).ConfigureAwait(false);
                found[symbol] = sites;
                if (answered.Count >= maxSites) capped.Add(symbol);
                if (wasUnknown.Remove(symbol)) resolvedNow.Add(symbol);

                // No site in an existing file: the editor may have asked for references at a declaration the index
                // still names at its old path, which a language server answers with nothing.
                var missingDeclarations = sites.Any(s => files.Exists(s.FilePath))
                    ? Array.Empty<string>()
                    : await MissingDeclarationFilesAsync(symbol, files, ct).ConfigureAwait(false);
                if (missingDeclarations.Count > 0) staleDeclarations[symbol] = missingDeclarations;
                else staleDeclarations.Remove(symbol);

                // Only the usages shown are worth waiting for; a missing file among the rest is left out of the count.
                if (missingDeclarations.Count > 0 || sites.Take(maxPerSymbol).Any(s => !files.Exists(s.FilePath))) stale.Add(symbol);
            }
            wasUnknown.UnionWith(unknown);

            if (resolvedNow.Count > 0)
            {
                _log($"Resolved [{string.Join(", ", resolvedNow)}] after waiting {(long)(_clock.Now - startedAt).TotalMilliseconds} ms for the language server.");
            }

            var now = _clock.Now;
            // Waited for only while the language service may still be loading: it has known none of this request's
            // symbols yet, and the outline declares the symbol. A name the outline does not declare does not exist under
            // that name (a guess, or a symbol the task is about to create): waiting for it was the e2e's 20 s for nothing.
            var awaited = found.Count == 0 ? unknown.Where(DeclaredInOutline).ToList() : new List<string>();
            bool settling = awaited.Count > 0 && now - _activatedAt < _timing.SettlingWindow && now - startedAt < _timing.SettlingMaxWait
                && files.TimeLeft() > TimeSpan.Zero;
            bool catchingUp = stale.Count > 0 && files.StaleWaitLeft() > TimeSpan.Zero;
            if (!settling && !catchingUp) return (found, staleDeclarations);

            if (attempt == 1)
            {
                _log(stale.Count > 0
                    ? $"References or declarations of [{string.Join(", ", stale)}] name files that are no longer there; asking the language server again."
                    : $"No declaration yet for [{string.Join(", ", awaited)}], which the outline declares; it may still be loading, asking the language server again.");
            }

            // Asked again: the awaited symbols while settling, and those whose sites name missing files while catching up.
            pending = (settling ? awaited : new List<string>()).Concat(catchingUp ? stale : new List<string>()).ToList();
            var pause = Min(catchingUp ? Min(stalePause, files.StaleWaitLeft()) : _timing.SettlingPoll, files.TimeLeft());
            await Task.Delay(pause, ct).ConfigureAwait(false);
            if (catchingUp) stalePause = Min(TimeSpan.FromTicks(stalePause.Ticks * 2), _timing.StaleMaxPause);
        }
    }

    /// <summary>
    /// The files no longer there that the language service names for the member's declarations, when it names them only
    /// there; none when it names one in an existing file. For "Type.Member", only the files that declare the type too:
    /// the search takes a bare name, and an unrelated member of that name in a missing file must not make an unused
    /// Type.Member stale (VS Code Hands checked only the declarations whose container matched).
    /// </summary>
    private async Task<IReadOnlyList<string>> MissingDeclarationFilesAsync(string symbol, FileCheck files, CancellationToken ct)
    {
        string memberName = MemberName(symbol);
        if (memberName.Length == 0) return Array.Empty<string>();
        var declared = await files.BeforeDeadlineAsync(t => _editor.FindDeclarationFilesAsync(memberName, t), ct).ConfigureAwait(false);
        if (declared == null || declared.Count == 0) return Array.Empty<string>();

        IEnumerable<string> ofSymbol = declared;
        string head = symbol.Split('(')[0];
        int dot = head.LastIndexOf('.');
        string container = dot > 0 ? BaseIdentifier(head.Substring(0, dot)) : "";
        if (container.Length > 0)
        {
            var containerFiles = await files.BeforeDeadlineAsync(t => _editor.FindDeclarationFilesAsync(container, t), ct).ConfigureAwait(false);
            if (containerFiles == null || containerFiles.Count == 0) return Array.Empty<string>();
            var declaringContainer = new HashSet<string>(containerFiles, StringComparer.OrdinalIgnoreCase);
            ofSymbol = declared.Where(declaringContainer.Contains);
        }
        var candidates = ofSymbol.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (candidates.Any(files.Exists)) return Array.Empty<string>();
        return candidates;
    }

    /// <summary>
    /// The references the language service gives at the declaration the app's outline has
    /// (<see cref="SymbolMap.FilesDeclaring"/>), for a symbol it names no declaration for (a file moved since its index
    /// loaded): at most three declarations. Null when the outline declares it nowhere, or the language service gives none.
    /// </summary>
    private async Task<IReadOnlyList<ReferenceSite>?> AtOutlineDeclarationAsync(string symbol, int maxPerSymbol, FileCheck files, CancellationToken ct)
    {
        if (_outline == null) return null;
        var (memberId, containerId) = Identifiers(symbol);
        var result = new List<ReferenceSite>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int declarations = 0;
        foreach (string candidate in _outline.FilesDeclaring(memberId, containerId))
        {
            if (files.OutOfTime) break;
            string? text = (await _editor.GetOpenDocumentAsync(candidate, ct).ConfigureAwait(false))?.Text;
            if (text == null)
            {
                try { text = File.ReadAllText(candidate, Utf8); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            }
            var symbols = Flatten(await files.BeforeDeadlineAsync(t => SymbolMap.DocumentSymbolsAsync(_editor, candidate, text, t, waitForServer: false), ct).ConfigureAwait(false) ?? Array.Empty<DocumentSymbol>(), "");
            var match = symbols.FirstOrDefault(s =>
            {
                var segments = s.Path.Split('.');
                return BaseIdentifier(segments[segments.Length - 1]) == memberId
                    && (containerId.Length == 0 || (segments.Length > 1 && BaseIdentifier(segments[segments.Length - 2]) == containerId));
            });
            if (match.Symbol == null) continue;

            var path = match.Path.Split('.');
            string symbolPath = path.Length > 1 ? $"{path[path.Length - 2]}.{path[path.Length - 1]}" : path[0];
            var answered = await files.BeforeDeadlineAsync(t => _editor.FindReferencesInFileAsync(candidate, symbolPath, maxPerSymbol, t), ct).ConfigureAwait(false);
            var sites = answered == null ? null : await files.InWorkspaceAsync(symbol, answered, ct).ConfigureAwait(false);
            _log($"{symbol}: the language service names no declaration; the outline has it in {candidate}"
                + (sites == null ? ", which the language service does not know yet." : $" ({sites.Count} reference(s))."));
            if (sites == null) continue;
            foreach (var site in sites)
            {
                if (result.Count < maxPerSymbol && seen.Add($"{site.FilePath}:{site.Line}")) result.Add(site);
            }
            if (++declarations >= 3 || result.Count >= maxPerSymbol) break;
        }
        return result.Count > 0 ? result : null;
    }

    /// <summary>The member's and its container's identifiers: "Ns.Type.Member(int)" gives (Member, Type); "Run" gives (Run, "").</summary>
    private static (string Member, string Container) Identifiers(string symbol)
    {
        string head = symbol.Split('(')[0];
        int dot = head.LastIndexOf('.');
        return (BaseIdentifier(head.Substring(dot + 1)), dot > 0 ? BaseIdentifier(head.Substring(0, dot)) : "");
    }

    /// <summary>The member's name as written: "Type.Member(int)" gives Member; "Member&lt;T&gt;" gives Member.</summary>
    internal static string MemberName(string symbol)
    {
        string head = symbol.Split('(')[0];
        int dot = head.LastIndexOf('.');
        string member = (dot >= 0 ? head.Substring(dot + 1) : head).Trim();
        return member.Split('<')[0].Trim();
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    /// <summary>
    /// Whether the app's outline declares the symbol (<see cref="SymbolMap.FilesDeclaring"/>). Before any outline was
    /// built nothing can be ruled out, so every symbol counts as declared.
    /// </summary>
    private bool DeclaredInOutline(string symbol)
    {
        if (_outline is not { HasOutline: true }) return true;
        var (member, container) = Identifiers(symbol);
        return member.Length > 0 && _outline.FilesDeclaring(member, container).Count > 0;
    }

    private async Task<List<ReferenceExcerpt>> BuildAsync(string symbol, IReadOnlyList<ReferenceSite> sites, int contextLines, FileCheck files, CancellationToken ct)
    {
        var excerpts = new List<ReferenceExcerpt>();
        foreach (var file in sites.GroupBy(s => s.FilePath, StringComparer.OrdinalIgnoreCase))
        {
            string path = file.Key;
            string[] lines;
            List<(DocumentSymbol Symbol, string Path)> scoped;
            try
            {
                string? text = (await _editor.GetOpenDocumentAsync(path, ct).ConfigureAwait(false))?.Text;
                if (text == null)
                {
                    if (!File.Exists(path)) continue;
                    text = File.ReadAllText(path, Utf8);
                }
                lines = text.Replace("\r\n", "\n").Split('\n');
                // Asked once, as VS Code Hands did: the enclosing name is a nicety, and a plugin that answers "not ready" for
                // every empty list would otherwise hold each symbol-less file for ~20 s, past the app's 30 s limit.
                // Past the deadline the excerpt keeps its lines without the enclosing member's name.
                scoped = Flatten(await files.BeforeDeadlineAsync(t => SymbolMap.DocumentSymbolsAsync(_editor, path, text, t, waitForServer: false), ct).ConfigureAwait(false) ?? Array.Empty<DocumentSymbol>(), "");
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // One file the editor refuses (VS Code for a file outside its workspace) or that cannot be read costs
                // that file's excerpts, never the whole lookup: the Brain would cancel the task.
                _log($"{symbol}: {path} skipped, its text or symbols could not be read: {ex.Message}");
                continue;
            }

            foreach (var window in MergeWindows(file.Select(s => s.Line), contextLines, lines.Length - 1))
            {
                excerpts.Add(new ReferenceExcerpt(
                    symbol, path, window.Start + 1, window.End + 1,
                    EnclosingName(scoped, window.FirstReference),
                    string.Join("\n", lines.Skip(window.Start).Take(window.End - window.Start + 1))));
            }
        }
        return excerpts;
    }

    /// <summary>Context windows around reference lines (0-based), merged when they overlap or touch.</summary>
    public static List<(int Start, int End, int FirstReference)> MergeWindows(IEnumerable<int> referenceLines, int contextLines, int lastLine)
    {
        var windows = new List<(int Start, int End, int FirstReference)>();
        foreach (int line in referenceLines.OrderBy(l => l))
        {
            int start = Math.Max(0, line - contextLines);
            int end = Math.Min(lastLine, line + contextLines);
            if (windows.Count > 0 && start <= windows[windows.Count - 1].End + 1)
            {
                var previous = windows[windows.Count - 1];
                windows[windows.Count - 1] = (previous.Start, Math.Max(previous.End, end), previous.FirstReference);
            }
            else
            {
                windows.Add((start, end, line));
            }
        }
        return windows;
    }

    /// <summary>The identifier a symbol query names: "Type.Member(int)" gives Member; "List&lt;T&gt;" gives List.</summary>
    public static string BaseIdentifier(string raw) => Symbols.SymbolPathText.BaseIdentifier(raw);

    private static List<(DocumentSymbol Symbol, string Path)> Flatten(IEnumerable<DocumentSymbol> symbols, string parent)
    {
        var result = new List<(DocumentSymbol, string)>();
        foreach (var symbol in symbols)
        {
            string name = symbol.Name.Split('(')[0].Split(new[] { " : " }, StringSplitOptions.None)[0].Trim();
            string path = parent.Length > 0 ? $"{parent}.{name}" : name;
            result.Add((symbol, path));
            result.AddRange(Flatten(symbol.Children, path));
        }
        return result;
    }

    /// <summary>Dotted path of the innermost symbol containing the line (Flatten lists parents before children).</summary>
    private static string? EnclosingName(List<(DocumentSymbol Symbol, string Path)> symbols, int line) =>
        symbols.LastOrDefault(s => s.Symbol.Range.Start.Line <= line && line <= s.Symbol.Range.End.Line).Path;

    /// <summary>
    /// One request's view of the files: which exist, each looked at once; and the request's one budget for waiting on a stale index (FileCheck in VS Code Hands).
    /// </summary>
    private sealed class FileCheck
    {
        private readonly IEditorHost _editor;
        private readonly HostClock _clock;
        private readonly TimeSpan _staleDeadline;
        private readonly TimeSpan _requestDeadline;
        private readonly Action<string> _log;
        private readonly HashSet<string> _existing = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _droppedLogged = new(StringComparer.Ordinal);
        private IReadOnlyList<string>? _roots;
        private int _cutOff; // 1 once a call was cut off; set from calls running at once

        public FileCheck(IEditorHost editor, HostClock clock, TimeSpan staleDeadline, TimeSpan requestDeadline, Action<string> log)
        {
            _editor = editor;
            _clock = clock;
            _requestDeadline = requestDeadline;
            _staleDeadline = Min(staleDeadline, requestDeadline);
            _log = log;
        }

        /// <summary>
        /// The time this request may still wait for a stale index to catch up (zero once its budget is spent).
        /// INVARIANT: one budget for the whole request, shared by every symbol: waited per symbol, three stale ones
        /// outlasted the Brain's 30 s limit and the request lost every excerpt.
        /// </summary>
        /// <summary>
        /// The time left of the request's one deadline (<see cref="ReferenceExcerptTiming.RequestMaxTime"/>), which every
        /// wait and search is cut to. INVARIANT: the task waits on this lookup, so it ends well within the Brain's 30 s
        /// limit and returns what it found: a cancelled request lost every excerpt (scenario 08, 30.17 s).
        /// </summary>
        public TimeSpan TimeLeft()
        {
            var left = _requestDeadline - _clock.Now;
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }

        /// <summary>Whether the request's deadline has passed, or a language-service call was cut off at it.</summary>
        public bool OutOfTime => Volatile.Read(ref _cutOff) != 0 || TimeLeft() <= TimeSpan.Zero;

        /// <summary>
        /// A language-service call, cut off at the request's deadline: null when it was (or no time was left), as for a
        /// symbol the service does not know; the caller's cancellation still throws. INVARIANT: the deadline cuts the call
        /// itself, not only the waits between calls: right after a branch switch one references request of the C#
        /// server took 29 s (the 2026-12-19 e2e, scenario 08), 1 s short of the Brain's limit.
        /// </summary>
        public async Task<T?> BeforeDeadlineAsync<T>(Func<CancellationToken, Task<T?>> call, CancellationToken ct) where T : class
        {
            var left = TimeLeft();
            if (left <= TimeSpan.Zero) return null;
            using var deadline = _clock.CancelAfter(left);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
            try
            {
                return await call(limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                if (Interlocked.Exchange(ref _cutOff, 1) == 0) _log("A language-service call was still running at the request's deadline; cut off, the answer has what was found.");
                return null;
            }
        }

        public TimeSpan StaleWaitLeft()
        {
            var left = _staleDeadline - _clock.Now;
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }

        /// <summary>
        /// The sites in the workspace's folders: a use in library or decompiled sources (the C# extension's metadata
        /// files, outside the workspace) or at a path that is no file (a virtual document) cannot be edited, is not the
        /// user's code, and an editor may refuse to read it. Each symbol's drop is logged once. With no folder open there
        /// is no boundary to draw: only the paths that are no file are dropped.
        /// </summary>
        public async Task<IReadOnlyList<ReferenceSite>> InWorkspaceAsync(string symbol, IReadOnlyList<ReferenceSite> sites, CancellationToken ct)
        {
            if (sites.Count == 0) return sites;
            _roots ??= (await _editor.GetWorkspaceAsync(ct).ConfigureAwait(false)).Roots;
            var kept = sites.Where(s => IsWorkspaceFile(s.FilePath, _roots)).ToList();
            if (kept.Count == sites.Count) return sites;
            if (_droppedLogged.Add(symbol))
            {
                _log($"{symbol}: {sites.Count - kept.Count} reference(s) outside the workspace folders (library or decompiled sources) left out.");
            }
            return kept;
        }

        private static bool IsWorkspaceFile(string path, IReadOnlyList<string> roots)
        {
            // A URI or virtual document path ("csharp:/metadata/...", "file:///...") is not a fully qualified file path.
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return false;
            if (roots.Count == 0) return true;
            try
            {
                return WorkspaceFiles.IsInside(path, roots);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return false;
            }
        }

        /// <summary>Whether the file is there. Only "there" is kept: a file missing now may arrive while the request waits (a checkout).</summary>
        public bool Exists(string path)
        {
            if (_existing.Contains(path)) return true;
            if (!File.Exists(path)) return false;
            _existing.Add(path);
            return true;
        }
    }
}

/// <summary>
/// How long a reference-excerpt request waits for the editor's language service (declarationSettling and staleIndex in
/// VS Code Hands).
/// <para>
/// Settling: right after the editor connects, a language server answers document symbols well before its workspace
/// symbol search knows the solution (in Cursor a lookup 13 s after the solution loaded still found nothing). Within
/// <see cref="SettlingWindow"/> of the connection, symbols it does not know are looked up again every
/// <see cref="SettlingPoll"/> until they resolve, at most <see cref="SettlingMaxWait"/> per request (the Brain gives up
/// on the call after 30 s). Later, an unknown symbol is reported at once.
/// </para>
/// <para>
/// Stale index: after a branch switch or a file move the language server answers from its old picture of the code for
/// a while, naming files that are no longer there. While a reference names a missing file, or no reference is in an
/// existing file and the declaration search (<see cref="IEditorHost.FindDeclarationFilesAsync"/>) names a missing file,
/// the lookup is asked again after pauses growing from <see cref="StaleFirstPause"/> to <see cref="StaleMaxPause"/>,
/// within one <see cref="StaleMaxWait"/> budget per request. A symbol whose answer still names a missing file then keeps
/// its usages in existing files and is reported as not looked up, and the missing files go back in skippedFiles.
/// </para>
/// </summary>
public sealed record ReferenceExcerptTiming(
    TimeSpan SettlingWindow, TimeSpan SettlingMaxWait, TimeSpan SettlingPoll,
    TimeSpan StaleMaxWait, TimeSpan StaleFirstPause, TimeSpan StaleMaxPause)
{
    public static ReferenceExcerptTiming Default { get; } = new(
        TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(20), TimeSpan.FromMilliseconds(1500),
        TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(2));

    /// <summary>
    /// The one deadline of a request: every wait above is cut to it. The task waits on the lookup, so
    /// past it the excerpts found so far are returned and the symbols still open go back as not looked up
    /// (notCheckedSymbols), which the prompt states. Well within the Brain's 30 s limit.
    /// </summary>
    public TimeSpan RequestMaxTime { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>How long after a request ran out of time another one turns lookups off (none in time between).</summary>
    public TimeSpan OffAfter { get; init; } = TimeSpan.FromMinutes(2);
}
