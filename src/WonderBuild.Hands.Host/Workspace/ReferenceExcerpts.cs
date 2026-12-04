using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
/// each excerpt names its enclosing member. A symbol the language service does not know is reported as unresolved;
/// nothing is guessed from text.
/// </summary>
public sealed class ReferenceExcerpts
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly IEditorHost _editor;
    private readonly Action<string> _log;

    public ReferenceExcerpts(IEditorHost editor, Action<string> log)
    {
        _editor = editor;
        _log = log;
    }

    public async Task<ReferenceExcerptsPayload> FindAsync(IReadOnlyList<string> symbols, int contextLines, int maxPerSymbol, CancellationToken ct)
    {
        var excerpts = new List<ReferenceExcerpt>();
        var unresolved = new List<string>();
        foreach (string symbol in symbols)
        {
            var sites = await _editor.FindReferencesAsync(symbol, maxPerSymbol, ct).ConfigureAwait(false);
            if (sites == null)
            {
                unresolved.Add(symbol);
                continue;
            }
            excerpts.AddRange(await BuildAsync(symbol, sites, contextLines, ct).ConfigureAwait(false));
        }
        _log($"Resolved {excerpts.Count} excerpt(s); unresolved: [{string.Join(", ", unresolved)}]");
        return new ReferenceExcerptsPayload(excerpts, unresolved);
    }

    private async Task<List<ReferenceExcerpt>> BuildAsync(string symbol, IReadOnlyList<ReferenceSite> sites, int contextLines, CancellationToken ct)
    {
        var excerpts = new List<ReferenceExcerpt>();
        foreach (var file in sites.GroupBy(s => s.FilePath, StringComparer.OrdinalIgnoreCase))
        {
            string path = file.Key;
            string? text = (await _editor.GetOpenDocumentAsync(path, ct).ConfigureAwait(false))?.Text;
            if (text == null)
            {
                if (!File.Exists(path)) continue;
                text = File.ReadAllText(path, Utf8);
            }
            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            var scoped = Flatten(await SymbolMap.DocumentSymbolsAsync(_editor, path, text, ct).ConfigureAwait(false) ?? Array.Empty<DocumentSymbol>(), "");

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
    public static string BaseIdentifier(string raw)
    {
        string cleaned = (raw ?? "").Split('\n')[0].Trim();
        int paren = cleaned.IndexOf('(');
        cleaned = paren >= 0 ? cleaned.Substring(0, paren) : cleaned.Split(',')[0];
        cleaned = Regex.Replace(cleaned, "<.*$", "").Trim();
        var last = Regex.Matches(cleaned, @"[A-Za-z_][A-Za-z0-9_]*").Cast<Match>().LastOrDefault();
        return last?.Value ?? "";
    }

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
}

/// <summary>A reference the language service found: the file and the 0-based line.</summary>
public readonly record struct ReferenceSite(string FilePath, int Line);
