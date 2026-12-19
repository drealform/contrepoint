using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Editor;

namespace WonderBuild.Hands.Host.Workspace;

/// <summary>
/// Usages of symbols with lines around them (<c>workspace/findReferenceExcerpts</c>), as VS Code Hands builds them
/// (referenceExcerpts.ts): the editor's language service finds the references; overlapping windows are merged and
/// each excerpt names its enclosing member. Uses outside the workspace folders (library or decompiled sources) are left
/// out. A symbol neither the language service nor the app's outline knows is reported as unresolved; nothing is guessed
/// from text, except where its index names a file that is no longer there (see <see cref="ReferenceExcerptTiming"/>), or
/// names no declaration the outline has (<see cref="SymbolMap.FilesDeclaring"/>).
/// </summary>
public sealed class ReferenceExcerpts
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Folders never searched for a moved file (RELOCATE_EXCLUDE in VS Code Hands).</summary>
    private static readonly HashSet<string> RelocateSkippedFolders = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", "node_modules", ".git" };

    /// <summary>Files of one name read in place of a stale one: more is a common name (index.ts), searched in the first ones only.</summary>
    private const int RelocateMaxFiles = 10;

    private readonly IEditorHost _editor;
    private readonly Action<string> _log;
    private readonly ReferenceExcerptTiming _timing;
    private readonly HostClock _clock;
    private readonly TimeSpan _activatedAt;
    private readonly SymbolMap? _outline;

    /// <param name="outline">The app's own outline, asked for a symbol the language service names no declaration for.</param>
    public ReferenceExcerpts(IEditorHost editor, Action<string> log, ReferenceExcerptTiming? timing = null, HostClock? clock = null, SymbolMap? outline = null)
    {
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
        var files = new FileCheck(_editor, _clock, startedAt + _timing.StaleMaxWait, startedAt + _timing.RequestMaxTime, _log);

        var (sitesBySymbol, staleDeclarations) = await FindAllSitesAsync(symbols, maxPerSymbol, files, ct).ConfigureAwait(false);
        var relocatedBySymbol = new Dictionary<string, IReadOnlyList<ReferenceSite>?>(StringComparer.Ordinal);
        foreach (string symbol in symbols)
        {
            if (!sitesBySymbol.TryGetValue(symbol, out var found))
            {
                // The language service names no declaration: the app's outline may still know the file (one moved since
                // its index loaded).
                var outlined = files.OutOfTime ? null : await FromOutlineAsync(symbol, maxPerSymbol, files, ct).ConfigureAwait(false);
                if (outlined == null)
                {
                    // Out of time with a symbol the outline declares: not looked up, which is not "no usages".
                    (files.OutOfTime && DeclaredInOutline(symbol) ? notChecked : unresolved).Add(symbol);
                    continue;
                }
                found = outlined;
            }

            // The index still names the declaration only in a file that is no longer there: its references are asked
            // at the declaration found again in the existing files of that name (relocateDeclarations in VS Code Hands).
            bool declarationGone = false;
            if (staleDeclarations.TryGetValue(symbol, out var missingDeclarations) && files.OutOfTime)
            {
                // No time left to find the declaration again: its references in existing files, if any, are all it has.
                notChecked.Add(symbol);
                found = found.Where(s => files.Exists(s.FilePath)).ToList();
            }
            else if (missingDeclarations != null)
            {
                if (!relocatedBySymbol.TryGetValue(symbol, out var relocated))
                {
                    relocated = await RelocateDeclarationAsync(symbol, missingDeclarations, maxPerSymbol, files, ct).ConfigureAwait(false);
                    relocatedBySymbol[symbol] = relocated;
                }
                if (relocated != null) found = relocated;
                else declarationGone = true;
            }

            var (sites, stopped) = await RelocateStaleSitesAsync(symbol, found, maxPerSymbol, files, ct).ConfigureAwait(false);
            if (stopped && !notChecked.Contains(symbol)) notChecked.Add(symbol);
            if (declarationGone && sites.Count == 0)
            {
                // Declared only in a file that is gone, and found nowhere else: as VS Code Hands, the symbol is unresolved.
                unresolved.Add(symbol);
                continue;
            }
            excerpts.AddRange(await BuildAsync(symbol, sites, contextLines, files, ct).ConfigureAwait(false));
        }

        var skipped = files.Skipped();
        _log($"Resolved {excerpts.Count} excerpt(s); unresolved: [{string.Join(", ", unresolved)}]"
            + (skipped.Count > 0 ? $"; not found anywhere: [{string.Join(", ", skipped)}]" : "")
            + (notChecked.Count > 0 ? $"; not looked up in time ({(long)_timing.RequestMaxTime.TotalMilliseconds} ms): [{string.Join(", ", notChecked)}]" : "")
            + $" in {(long)(_clock.Now - startedAt).TotalMilliseconds} ms.");
        return new ReferenceExcerptsPayload(excerpts, unresolved, skipped, NotCheckedSymbols: notChecked.Count > 0 ? notChecked : null);
    }

    /// <summary>
    /// Every symbol's reference sites as the language service gives them; a symbol it does not know has none. Unknown
    /// symbols are asked again while the language service may still be settling, and symbols whose sites name missing
    /// files, or whose declaration the index names only in missing files, while it may still be catching up
    /// (findAllDeclarations and findReferences in VS Code Hands). The second result: the symbols whose declaration is
    /// still named only in missing files when the wait ends, with those files.
    /// </summary>
    private async Task<(Dictionary<string, IReadOnlyList<ReferenceSite>> Found, Dictionary<string, IReadOnlyList<string>> StaleDeclarations)> FindAllSitesAsync(
        IReadOnlyList<string> symbols, int maxPerSymbol, FileCheck files, CancellationToken ct)
    {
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
            foreach (string symbol in pending)
            {
                var answered = await files.BeforeDeadlineAsync(t => _editor.FindReferencesAsync(symbol, maxPerSymbol, t), ct).ConfigureAwait(false);
                if (answered == null)
                {
                    unknown.Add(symbol);
                    continue;
                }
                var sites = await files.InWorkspaceAsync(symbol, answered, ct).ConfigureAwait(false);
                found[symbol] = sites;
                if (wasUnknown.Remove(symbol)) resolvedNow.Add(symbol);

                // No site in an existing file: the editor may have asked for references at a declaration the index
                // still names at its old path, which a language server answers with nothing.
                var missingDeclarations = sites.Any(s => files.Exists(s.FilePath))
                    ? Array.Empty<string>()
                    : await MissingDeclarationFilesAsync(symbol, files, ct).ConfigureAwait(false);
                if (missingDeclarations.Count > 0) staleDeclarations[symbol] = missingDeclarations;
                else staleDeclarations.Remove(symbol);

                if (missingDeclarations.Count > 0 || sites.Any(s => !files.Exists(s.FilePath))) stale.Add(symbol);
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
    /// The symbol's sites in existing files, then its uses in the existing files of each stale file's name (the lines
    /// where the member's name appears as a word), at most <paramref name="maxPerSymbol"/>. A file of no existing name
    /// was deleted: its sites are dropped and it is reported in skippedFiles.
    /// </summary>
    private async Task<(IReadOnlyList<ReferenceSite> Sites, bool Stopped)> RelocateStaleSitesAsync(string symbol, IReadOnlyList<ReferenceSite> sites, int maxPerSymbol, FileCheck files, CancellationToken ct)
    {
        if (sites.All(s => files.Exists(s.FilePath))) return (sites, false);

        var result = new List<ReferenceSite>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool Add(ReferenceSite site)
        {
            if (seen.Add($"{site.FilePath}:{site.Line}")) result.Add(site);
            return result.Count >= maxPerSymbol;
        }

        foreach (var site in sites.Where(s => files.Exists(s.FilePath)))
        {
            if (Add(site)) return (result, false);
        }

        string memberName = MemberName(symbol);
        if (memberName.Length == 0) return (result, false);
        var word = WholeIdentifier(memberName);
        foreach (string staleFile in sites.Select(s => s.FilePath).Where(p => !files.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            // Out of time: the uses in the moved files are not read, and the symbol is reported as not looked up.
            if (files.OutOfTime) return (result, true);
            foreach (string candidate in await files.RelocateAsync(staleFile, ct).ConfigureAwait(false))
            {
                string? text = (await _editor.GetOpenDocumentAsync(candidate, ct).ConfigureAwait(false))?.Text;
                if (text == null)
                {
                    try { text = File.ReadAllText(candidate, Utf8); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                }
                string[] lines = text.Replace("\r\n", "\n").Split('\n');
                int before = result.Count;
                bool full = false;
                for (int line = 0; line < lines.Length && !full; line++)
                {
                    if (word.IsMatch(lines[line])) full = Add(new ReferenceSite(candidate, line));
                }
                _log($"{memberName}: references in {staleFile}, which is no longer there, read by text from {candidate} ({result.Count - before} line(s)).");
                if (full) return (result, false);
            }
        }
        return (result, false);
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
    /// The references of a declaration the index still names only at its old path, asked at the declaration found again
    /// in the existing files of that name (by the editor's symbols, in the named type when given as "Type.Member"). Null
    /// when no existing file declares it, or the language service does not know the file it was found in.
    /// </summary>
    private Task<IReadOnlyList<ReferenceSite>?> RelocateDeclarationAsync(string symbol, IReadOnlyList<string> missingFiles, int maxPerSymbol, FileCheck files, CancellationToken ct) =>
        ReferencesAtDeclarationsAsync(symbol, RelocatedCandidatesAsync(missingFiles, files, ct), maxPerSymbol, files, ct);

    /// <summary>The existing files of each missing file's name, each with how it was found; looked up only as far as read.</summary>
    private static async IAsyncEnumerable<(string File, string Found)> RelocatedCandidatesAsync(IReadOnlyList<string> missingFiles, FileCheck files, [EnumeratorCancellation] CancellationToken ct)
    {
        foreach (string missing in missingFiles)
        {
            foreach (string candidate in await files.RelocateAsync(missing, ct).ConfigureAwait(false))
            {
                yield return (candidate, $"the index still names {missing}; found it in {candidate} instead");
            }
        }
    }

    /// <summary>
    /// The references asked at the symbol's declaration in each candidate file (found by the editor's symbols, in the
    /// named type when given as "Type.Member"), at most three declarations. Null when no candidate declares it, or the
    /// language service does not know the files it was found in.
    /// </summary>
    private async Task<IReadOnlyList<ReferenceSite>?> ReferencesAtDeclarationsAsync(string symbol, IAsyncEnumerable<(string File, string Found)> candidates, int maxPerSymbol, FileCheck files, CancellationToken ct)
    {
        var (memberId, containerId) = Identifiers(symbol);
        if (memberId.Length == 0) return null;

        List<ReferenceSite>? result = null;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int declarations = 0;
        await foreach (var (candidate, found) in candidates.ConfigureAwait(false))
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
            _log($"{symbol}: {found}"
                + (sites == null ? ", which the language service does not know yet." : $" ({sites.Count} reference(s))."));
            if (sites == null) continue;
            result ??= new List<ReferenceSite>();
            foreach (var site in sites)
            {
                if (result.Count < maxPerSymbol && seen.Add($"{site.FilePath}:{site.Line}")) result.Add(site);
            }
            // As VS Code Hands: at most three declarations of one symbol.
            if (++declarations >= 3 || result.Count >= maxPerSymbol) return result;
        }
        return result;
    }

    /// <summary>
    /// The uses of a symbol the language service names no declaration for (a file moved since its index loaded, the
    /// 2026-12-19 e2e), found from the declaring files the app's own outline names (<see cref="SymbolMap.FilesDeclaring"/>):
    /// first the references the language service gives at that declaration; when it gives none, the lines of the
    /// outline's code files where the member's name appears as a word (for "Type.Member", only in the declaring files and
    /// the files that mention Type), at most <paramref name="maxPerSymbol"/>, within the request's text-search allowance.
    /// Null when the outline does not declare it either, or nothing is found: the symbol stays unresolved.
    /// </summary>
    private async Task<IReadOnlyList<ReferenceSite>?> FromOutlineAsync(string symbol, int maxPerSymbol, FileCheck files, CancellationToken ct)
    {
        if (_outline == null) return null;
        var (memberId, containerId) = Identifiers(symbol);
        if (memberId.Length == 0) return null;
        var declaring = _outline.FilesDeclaring(memberId, containerId).Where(files.Exists).ToList();
        if (declaring.Count == 0) return null;

        var atDeclaration = await ReferencesAtDeclarationsAsync(symbol, ToAsync(declaring.Select(f => (f, $"the language service names no declaration; the outline has it in {f}"))), maxPerSymbol, files, ct).ConfigureAwait(false);
        if (atDeclaration is { Count: > 0 }) return atDeclaration;

        var byText = await SearchOutlineByTextAsync(symbol, containerId, declaring, maxPerSymbol, files, ct).ConfigureAwait(false);
        return byText.Count > 0 ? byText : null;
    }

    /// <summary>
    /// The lines of the outline's code files (the declaring files first) where the member's name appears as a word, read
    /// as the editor holds them (unsaved edits included), else from disk; for "Type.Member" only in the declaring files
    /// and the files that mention Type as a word. Stops at <paramref name="maxPerSymbol"/> lines, or when the request's
    /// text-search allowance (<see cref="ReferenceExcerptTiming.TextSearchMaxTime"/>) is spent. INVARIANT: not the
    /// stale-index budget, which waiting on the language service has mostly spent by now (the 2026-12-19 e2e).
    /// </summary>
    private async Task<IReadOnlyList<ReferenceSite>> SearchOutlineByTextAsync(string symbol, string containerId, IReadOnlyList<string> declaring, int maxPerSymbol, FileCheck files, CancellationToken ct)
    {
        string memberName = MemberName(symbol);
        var result = new List<ReferenceSite>();
        if (memberName.Length == 0) return result;
        var word = WholeIdentifier(memberName);
        var type = containerId.Length > 0 ? WholeIdentifier(containerId) : null;
        var declaringSet = new HashSet<string>(declaring, StringComparer.OrdinalIgnoreCase);
        int searched = 0, withUses = 0;
        bool outOfTime = false;
        foreach (string file in declaring.Concat(_outline!.CodeFiles().Where(f => !declaringSet.Contains(f))))
        {
            if (result.Count >= maxPerSymbol) break;
            if (files.TextSearchLeft(_timing.TextSearchMaxTime) <= TimeSpan.Zero)
            {
                outOfTime = true;
                break;
            }
            ct.ThrowIfCancellationRequested();
            string? text = (await _editor.GetOpenDocumentAsync(file, ct).ConfigureAwait(false))?.Text;
            if (text == null)
            {
                try { text = File.ReadAllText(file, Utf8); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            }
            searched++;
            if (type != null && !declaringSet.Contains(file) && !type.IsMatch(text)) continue;

            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            int before = result.Count;
            for (int line = 0; line < lines.Length && result.Count < maxPerSymbol; line++)
            {
                if (word.IsMatch(lines[line])) result.Add(new ReferenceSite(file, line));
            }
            if (result.Count > before) withUses++;
        }
        _log($"{symbol}: the language service gives no references at the outline's declaration; searched {searched} code file(s) by text for {memberName}"
            + (type != null ? $" (in files that mention {containerId})" : "")
            + $": {result.Count} line(s) in {withUses} file(s)"
            + (outOfTime ? $"; stopped, the request's text-search allowance ({(long)_timing.TextSearchMaxTime.TotalMilliseconds} ms) is spent." : "."));
        return result;
    }

    private static async IAsyncEnumerable<T> ToAsync<T>(IEnumerable<T> items)
    {
        foreach (var item in items) yield return item;
        await Task.CompletedTask.ConfigureAwait(false);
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

    /// <summary>
    /// The name as a whole identifier: not part of a longer one on either side. Identifier characters are letters, digits,
    /// '_' and '$' (as the locator's brace scanner reads them), so "$store" and "~Dtor" are found where \b would miss them.
    /// </summary>
    internal static Regex WholeIdentifier(string name) =>
        new($@"(?<![\p{{L}}\p{{N}}_$]){Regex.Escape(name)}(?![\p{{L}}\p{{N}}_$])", RegexOptions.CultureInvariant);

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
    /// One request's view of the files: existence and relocation, each file looked at once; the files found nowhere; and
    /// the request's one budget for waiting on a stale index (FileCheck in VS Code Hands).
    /// </summary>
    private sealed class FileCheck
    {
        private readonly IEditorHost _editor;
        private readonly HostClock _clock;
        private readonly TimeSpan _staleDeadline;
        private readonly TimeSpan _requestDeadline;
        private readonly Action<string> _log;
        private readonly HashSet<string> _existing = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, IReadOnlyList<string>> _moved = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _notFound = new();
        private readonly HashSet<string> _droppedLogged = new(StringComparer.Ordinal);
        private IReadOnlyList<string>? _roots;
        private TimeSpan? _textSearchDeadline;
        private bool _cutOff;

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
        public bool OutOfTime => _cutOff || TimeLeft() <= TimeSpan.Zero;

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
                if (!_cutOff) _log("A language-service call was still running at the request's deadline; cut off, the answer has what was found.");
                _cutOff = true;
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

        /// <summary>
        /// The time this request's text search of the outline may still take: one allowance for the whole request,
        /// counted from the first search, shared by every symbol (zero once spent).
        /// </summary>
        public TimeSpan TextSearchLeft(TimeSpan allowance)
        {
            _textSearchDeadline ??= Min(_clock.Now + allowance, _requestDeadline);
            var left = _textSearchDeadline.Value - _clock.Now;
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }

        /// <summary>The stale paths no file of that name could replace: deleted files, whose uses are gone with them.</summary>
        public IReadOnlyList<string> Skipped() => _notFound.ToList();

        /// <summary>Whether the file is there. Only "there" is kept: a file missing now may arrive while the request waits (a checkout).</summary>
        public bool Exists(string path)
        {
            if (_existing.Contains(path)) return true;
            if (!File.Exists(path)) return false;
            _existing.Add(path);
            return true;
        }

        /// <summary>The existing files with the stale file's name (at most <see cref="RelocateMaxFiles"/>); none for a deleted file.</summary>
        public async Task<IReadOnlyList<string>> RelocateAsync(string stale, CancellationToken ct)
        {
            if (_moved.TryGetValue(stale, out var known)) return known;
            string name = Path.GetFileName(stale);
            var candidates = new List<string>();
            if (name.Length > 0)
            {
                var workspace = await _editor.GetWorkspaceAsync(ct).ConfigureAwait(false);
                foreach (string file in workspace.Roots.SelectMany(root => FilesNamed(root, name)))
                {
                    ct.ThrowIfCancellationRequested();
                    if (!File.Exists(file) || candidates.Contains(file, StringComparer.OrdinalIgnoreCase)) continue;
                    candidates.Add(file);
                    if (candidates.Count >= RelocateMaxFiles) break;
                }
            }
            if (candidates.Count == 0)
            {
                _notFound.Add(stale);
                _log($"{stale} is no longer there and no file of that name exists; its locations are skipped.");
            }
            _moved[stale] = candidates;
            return candidates;
        }

        /// <summary>
        /// The files of exactly this name under the workspace folder: git's list in a git workspace (untracked files
        /// included), else the disk; dependencies and build output left out.
        /// </summary>
        private static IEnumerable<string> FilesNamed(string root, string name)
        {
            string rootFull = WorkspaceFiles.Normalize(root).TrimEnd('\\', '/');
            if (GitFileList.For(rootFull) is { } listed)
            {
                foreach (string relative in listed)
                {
                    string[] parts = relative.Split('/');
                    if (parts[parts.Length - 1] != name || parts.Take(parts.Length - 1).Any(RelocateSkippedFolders.Contains)) continue;
                    yield return Path.Combine(rootFull, relative.Replace('/', Path.DirectorySeparatorChar));
                }
                yield break;
            }

            var pending = new Stack<string>();
            pending.Push(rootFull);
            while (pending.Count > 0)
            {
                string folder = pending.Pop();
                string[] files, folders;
                try
                {
                    files = Directory.GetFiles(folder);
                    folders = Directory.GetDirectories(folder);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                foreach (string file in files)
                {
                    if (Path.GetFileName(file) == name) yield return file;
                }
                Array.Sort(folders, StringComparer.OrdinalIgnoreCase);
                for (int i = folders.Length - 1; i >= 0; i--)
                {
                    if (!RelocateSkippedFolders.Contains(Path.GetFileName(folders[i]))) pending.Push(folders[i]);
                }
            }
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
/// within one <see cref="StaleMaxWait"/> budget per request. A declaration still named only in a missing file is then
/// found again in the existing files of that name by their symbols, and its references are asked there
/// (<see cref="IEditorHost.FindReferencesInFileAsync"/>); if none declares it and no use is found, the symbol is
/// unresolved. A reference file still missing is read again in every existing file of that name, by the member's name as
/// a word; a file of no existing name was deleted and is reported in skippedFiles.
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
    /// How long one request may read the outline's code files by text for symbols the language service names no
    /// declaration for, counted from the first such search and shared by every symbol. Its own allowance: the stale-index
    /// budget is mostly spent waiting on the language service by then.
    /// </summary>
    public TimeSpan TextSearchMaxTime { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// The one deadline of a request: every wait above and every search is cut to it. The task waits on the lookup, so
    /// past it the excerpts found so far are returned and the symbols still open go back as not looked up
    /// (notCheckedSymbols), which the prompt states. Well within the Brain's 30 s limit.
    /// </summary>
    public TimeSpan RequestMaxTime { get; init; } = TimeSpan.FromSeconds(8);
}
