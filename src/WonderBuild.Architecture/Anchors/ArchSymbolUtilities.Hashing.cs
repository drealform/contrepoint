using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Architecture.Anchors;

public static partial class ArchSymbolUtilities
{
    /// <summary>
    /// Signature hash of one symbol, or of the whole file outline when <paramref name="symbol"/> is null. See
    /// <see cref="ComputeAnchorSignatureHash"/>.
    /// </summary>
    public static string ComputeSignatureHash(FileSymbolOutline outline, OutlineSymbol? symbol, string? fileText = null) =>
        ComputeAnchorSignatureHash(outline, symbol == null ? Array.Empty<OutlineSymbol>() : new[] { symbol }, fileText);

    /// <summary>
    /// Computes a deterministic SHA-256 signature hash for the symbols an anchor resolves to (one symbol or an overload
    /// group, combined in declaration order), or for the entire file outline when <paramref name="symbols"/> is empty.
    /// Each symbol contributes its kind and its declaration header read from <paramref name="fileText"/> (see
    /// <see cref="ExtractDeclarationHeader"/>); types also contribute their direct members' headers. When no text is
    /// available a symbol contributes kind and outline name only.
    /// <para>The hash never uses <see cref="OutlineSymbol.Signature"/>: each editor host fills it differently (LSP
    /// <c>detail</c> in VS Code, empty in Visual Studio), so the same code would hash differently per host. Line numbers
    /// are excluded too, so moving code without changing signatures does not trigger Drift.</para>
    /// </summary>
    public static string ComputeAnchorSignatureHash(FileSymbolOutline outline, IReadOnlyList<OutlineSymbol> symbols, string? fileText)
    {
        ArgumentNullException.ThrowIfNull(outline);
        ArgumentNullException.ThrowIfNull(symbols);
        string[]? lines = SplitLines(fileText);
        var sb = new StringBuilder(256);

        if (symbols.Count > 0)
        {
            foreach (var symbol in symbols)
            {
                AppendSymbolSignature(sb, symbol, lines, includeChildren: IsTypeKind(symbol.Kind));
            }
        }
        else if (outline.Symbols != null)
        {
            foreach (var sym in outline.Symbols)
            {
                AppendSymbolSignature(sb, sym, lines, includeChildren: true);
            }
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash);
    }

    private static void AppendSymbolSignature(StringBuilder sb, OutlineSymbol sym, string[]? lines, bool includeChildren)
    {
        AppendSignatureLine(sb, sym, lines);

        if (includeChildren && sym.Children is { Count: > 0 })
        {
            foreach (var child in sym.Children)
            {
                sb.Append("  ");
                AppendSignatureLine(sb, child, lines);
            }
        }
    }

    private static void AppendSignatureLine(StringBuilder sb, OutlineSymbol sym, string[]? lines)
    {
        string? header = lines != null ? ExtractDeclarationHeader(lines, sym.StartLine, sym.EndLine) : null;
        sb.Append(sym.Kind.Trim().ToLowerInvariant())
          .Append('|')
          .Append(header ?? NormalizeWhitespace(sym.Name))
          .Append('\n');
    }

    private static string[]? SplitLines(string? fileText) =>
        string.IsNullOrEmpty(fileText) ? null : fileText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

    /// <summary>
    /// Host-independent, language-agnostic declaration header of the symbol starting at 1-based
    /// <paramref name="startLine"/>: the text up to the first <c>{</c>, <c>=&gt;</c> or <c>;</c> outside parentheses and
    /// brackets, bounded by <paramref name="endLine"/> and <see cref="MaxHeaderLines"/>. A line ending in <c>:</c> ends
    /// the header only for an indentation-language declaration (see <see cref="IsIndentLanguageHeader"/>), so a C# base
    /// list, a C++ member-initializer list or a TypeScript/Kotlin return type on the next line stays in the header.
    /// <para>Skipped: comments; preprocessor/comment lines starting with <c>#</c>; and, only at the start of a line
    /// outside any parameter list, attribute lists (<c>[...]</c>, <c>[[...]]</c>, Rust <c>#[...]</c>) and annotations or
    /// decorators (<c>@Name</c> with its <c>(...)</c> arguments). Attributes and annotations inside a parameter list are
    /// kept, as are leading <c>[...]</c> that are names (index signatures, computed members). Double-quoted strings are
    /// kept whole; a <c>'</c> starts a literal only when it closes nearby and is not a lifetime or label
    /// (<c>'a</c>). Whitespace is collapsed. Null when the line is out of range or the header is empty.</para>
    /// </summary>
    public static string? ExtractDeclarationHeader(IReadOnlyList<string> lines, int startLine, int endLine)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (startLine <= 0 || startLine > lines.Count) return null;

        int lastLine = Math.Min(lines.Count, startLine + MaxHeaderLines - 1);
        if (endLine >= startLine) lastLine = Math.Min(lastLine, endLine);

        var sb = new StringBuilder();
        int depth = 0;           // parentheses and brackets of the header itself
        int attributeDepth = 0;  // inside a skipped [...] attribute list
        int decoratorDepth = 0;  // inside the (...) arguments of a skipped @annotation
        bool inBlockComment = false;
        bool done = false;

        for (int li = startLine - 1; li < lastLine && !done; li++)
        {
            string line = lines[li];
            if (!inBlockComment && attributeDepth == 0 && decoratorDepth == 0)
            {
                string trimmed = line.TrimStart();
                if (trimmed.StartsWith('#') && !(depth == 0 && IsHashAttribute(trimmed, 0))) continue;
            }

            // True while only whitespace and skipped attributes/annotations precede the cursor on this line.
            bool lineStart = true;

            for (int i = 0; i < line.Length && !done; i++)
            {
                char c = line[i];
                char next = i + 1 < line.Length ? line[i + 1] : '\0';

                if (inBlockComment)
                {
                    if (c == '*' && next == '/') { inBlockComment = false; i++; }
                    continue;
                }
                if (c == '/' && next == '/') break;
                if (c == '/' && next == '*') { inBlockComment = true; i++; continue; }

                if (attributeDepth > 0 || decoratorDepth > 0)
                {
                    if (c == '"') { i = SkipDoubleQuoted(line, i); continue; }
                    if (attributeDepth > 0)
                    {
                        if (c == '[') attributeDepth++;
                        else if (c == ']') attributeDepth--;
                    }
                    else
                    {
                        if (c == '(') decoratorDepth++;
                        else if (c == ')') decoratorDepth--;
                    }
                    continue;
                }

                if (char.IsWhiteSpace(c))
                {
                    sb.Append(c);
                    continue;
                }

                if (lineStart && depth == 0)
                {
                    if (c == '#' && IsHashAttribute(line, i))
                    {
                        i = line.IndexOf('[', i); // "#[" or "#!["
                        attributeDepth = 1;
                        continue;
                    }
                    if (c == '[' && IsLeadingAttribute(line, i))
                    {
                        attributeDepth = 1;
                        continue;
                    }
                    if (c == '@' && TrySkipAnnotationName(line, ref i, out bool hasArguments))
                    {
                        if (hasArguments) decoratorDepth = 1;
                        continue;
                    }
                }
                lineStart = false;

                if (c == '"')
                {
                    int end = SkipDoubleQuoted(line, i);
                    sb.Append(line, i, end - i + 1);
                    i = end;
                    continue;
                }

                if (c == '\'' && TryGetQuotedLiteralEnd(line, i, out int literalEnd))
                {
                    sb.Append(line, i, literalEnd - i + 1);
                    i = literalEnd;
                    continue;
                }

                if (c is '(' or '[') depth++;
                else if (c is ')' or ']') depth = Math.Max(0, depth - 1);
                else if (depth == 0 && (c is '{' or ';' || (c == '=' && next == '>')))
                {
                    done = true;
                    continue;
                }

                sb.Append(c);
            }

            if (!done && depth == 0 && attributeDepth == 0 && decoratorDepth == 0 && !inBlockComment)
            {
                string soFar = NormalizeWhitespace(sb.ToString());
                if (soFar.EndsWith(':') && IsIndentLanguageHeader(soFar))
                {
                    done = true; // "def f(x):" style header
                }
            }
            sb.Append(' ');
        }

        string header = NormalizeWhitespace(sb.ToString());
        return header.Length > 0 ? header : null;
    }

    private static readonly System.Text.RegularExpressions.Regex IndentFunctionHeader = new(
        @"^(?:(?:async|static)\s+)*(?:def|func|fn|cdef|cpdef)\s",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static readonly System.Text.RegularExpressions.Regex IndentClassHeader = new(
        @"^class\s+[A-Za-z_][\w.]*\s*(?:\[[^\]]*\])?\s*(?:\(.*\))?:$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// True when a header ending in <c>:</c> is a complete indentation-language declaration: a function introduced by
    /// <c>def</c>, <c>async def</c>, <c>func</c>, <c>static func</c>, <c>fn</c>, <c>cdef</c> or <c>cpdef</c> (Python,
    /// GDScript, Mojo, Cython), or a bare <c>class Name:</c> / <c>class Name(Bases):</c> with no space before the colon.
    /// A <c>class Foo :</c> (C#, C++, Kotlin base list continued on the next line) or any other header keeps scanning.
    /// </summary>
    private static bool IsIndentLanguageHeader(string header) =>
        IndentFunctionHeader.IsMatch(header) ||
        (!header.EndsWith(" :", StringComparison.Ordinal) && IndentClassHeader.IsMatch(header));

    /// <summary>A Rust outer or inner attribute (<c>#[</c> or <c>#![</c>) starts at <paramref name="index"/>.</summary>
    private static bool IsHashAttribute(string text, int index) =>
        index + 1 < text.Length && text[index] == '#' &&
        (text[index + 1] == '[' || (text[index + 1] == '!' && index + 2 < text.Length && text[index + 2] == '['));

    /// <summary>
    /// A <c>[</c> at the start of a header line is an attribute list (C# <c>[Obsolete]</c>, C++ <c>[[nodiscard]]</c>)
    /// unless it is a name: its closing <c>]</c> on the same line is directly followed by <c>(</c> (a computed member
    /// <c>[Symbol.iterator]()</c>) or, after whitespace, by <c>:</c>, <c>?</c> or <c>=</c> (an index signature
    /// <c>[key: string]: number</c>). An attribute list continued on the next line is an attribute.
    /// </summary>
    private static bool IsLeadingAttribute(string line, int open)
    {
        int depth = 0;
        for (int i = open; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"') { i = SkipDoubleQuoted(line, i); continue; }
            if (c == '[') depth++;
            else if (c == ']' && --depth == 0)
            {
                int k = i + 1;
                if (k < line.Length && line[k] == '(') return false;
                while (k < line.Length && char.IsWhiteSpace(line[k])) k++;
                return k >= line.Length || line[k] is not (':' or '?' or '=');
            }
        }
        return true;
    }

    /// <summary>
    /// Skips an annotation or decorator name at <paramref name="i"/> (<c>@Override</c>, <c>@app.route</c>,
    /// <c>@get:Rule</c>), leaving <paramref name="i"/> on its last character, or on an adjacent <c>(</c> that opens its
    /// arguments (<paramref name="hasArguments"/>). False for a bare <c>@</c>.
    /// </summary>
    private static bool TrySkipAnnotationName(string line, ref int i, out bool hasArguments)
    {
        hasArguments = false;
        int k = i + 1;
        while (k < line.Length && (char.IsLetterOrDigit(line[k]) || line[k] is '_' or '.' or ':' or '$')) k++;
        if (k == i + 1) return false;

        if (k < line.Length && line[k] == '(')
        {
            hasArguments = true;
            i = k;
        }
        else
        {
            i = k - 1;
        }
        return true;
    }

    /// <summary>Index of the closing quote of the double-quoted string at <paramref name="open"/> (or the line's end).</summary>
    private static int SkipDoubleQuoted(string line, int open)
    {
        int close = open + 1;
        while (close < line.Length && line[close] != '"')
        {
            if (line[close] == '\\') close++;
            close++;
        }
        return Math.Min(close, line.Length - 1);
    }

    /// <summary>Most characters between the quotes of a <c>'</c> literal that does not start with an identifier.</summary>
    private const int MaxQuotedLiteralLength = 12;

    /// <summary>
    /// A <c>'</c> at <paramref name="open"/> starts a quoted literal (<c>'x'</c>, <c>'\n'</c>, <c>'{'</c>,
    /// <c>'world'</c>, <c>', '</c>) only when its closing <c>'</c> follows on the same line. An identifier after the
    /// quote that is not directly closed is a lifetime, label or type variable (<c>'a</c>, <c>'static</c>), and a quote
    /// before a non-identifier closes within <see cref="MaxQuotedLiteralLength"/> characters or not at all.
    /// </summary>
    private static bool TryGetQuotedLiteralEnd(string line, int open, out int end)
    {
        end = -1;
        int k = open + 1;
        if (k >= line.Length) return false;

        if (char.IsLetterOrDigit(line[k]) || line[k] == '_')
        {
            while (k < line.Length && (char.IsLetterOrDigit(line[k]) || line[k] == '_')) k++;
            if (k < line.Length && line[k] == '\'')
            {
                end = k;
                return true;
            }
            return false;
        }

        int limit = Math.Min(line.Length - 1, open + 1 + MaxQuotedLiteralLength);
        for (; k <= limit; k++)
        {
            if (line[k] == '\\') { k++; continue; }
            if (line[k] == '\'')
            {
                end = k;
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Body hash of the symbols an anchor resolves to: one symbol hashes exactly as <see cref="ComputeSymbolBodyHash"/>;
    /// an overload group hashes the concatenation of its members' bodies in declaration order. Null when any body is
    /// unavailable.
    /// </summary>
    public static string? ComputeAnchorBodyHash(string? fileText, IReadOnlyList<OutlineSymbol> symbols)
    {
        ArgumentNullException.ThrowIfNull(symbols);
        if (symbols.Count == 0 || string.IsNullOrEmpty(fileText)) return null;
        var lines = SplitNormalizedLines(fileText);
        if (symbols.Count == 1)
        {
            string? single = GetSymbolBodyText(lines, symbols[0].StartLine, symbols[0].EndLine);
            return single == null ? null : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(single)));
        }

        var sb = new StringBuilder();
        foreach (var symbol in symbols)
        {
            string? body = GetSymbolBodyText(lines, symbol.StartLine, symbol.EndLine);
            if (body == null) return null;
            sb.Append(body).Append("\n\u0000\n");
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    /// <summary>
    /// Computes a deterministic SHA-256 hash over a symbol's own source lines (1-based inclusive), normalizing line
    /// endings and trailing whitespace so shifting a symbol up or down in a file produces the exact same hash.
    /// </summary>
    public static string? ComputeSymbolBodyHash(string? fileText, int startLine, int endLine)
    {
        if (string.IsNullOrEmpty(fileText)) return null;
        string? body = GetSymbolBodyText(SplitNormalizedLines(fileText), startLine, endLine);
        return body == null ? null : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
    }

    private static string[] SplitNormalizedLines(string fileText) =>
        fileText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

    private static string? GetSymbolBodyText(string[] lines, int startLine, int endLine)
    {
        if (lines.Length == 0 || startLine <= 0 || endLine < startLine)
        {
            return null;
        }

        int startIdx = startLine - 1;
        int endIdx = Math.Min(endLine - 1, lines.Length - 1);
        if (startIdx >= lines.Length || endIdx < startIdx)
        {
            return null;
        }

        var sb = new StringBuilder();
        for (int i = startIdx; i <= endIdx; i++)
        {
            if (i > startIdx) sb.Append('\n');
            sb.Append(lines[i].TrimEnd());
        }
        return sb.ToString();
    }

    private static string NormalizeWhitespace(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var sb = new StringBuilder(text.Length);
        bool inSpace = false;
        foreach (char c in text.Trim())
        {
            if (char.IsWhiteSpace(c))
            {
                if (!inSpace)
                {
                    sb.Append(' ');
                    inSpace = true;
                }
            }
            else
            {
                sb.Append(c);
                inSpace = false;
            }
        }
        return sb.ToString();
    }
}
