using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using WonderBuild.Hands.Host.Core.Locator;

namespace WonderBuild.Hands.Host.Core;

/// <summary>Re-indents code for the place it goes (core/indentationAligner.ts).</summary>
public static class IndentationAligner
{
    private sealed record LineInfo(int Index, int LeadingSpaces, string Content);

    /// <summary>
    /// The code moved to <paramref name="targetIndent"/>, its lines keeping their indentation relative to each other.
    /// Line endings become \n; lines inside a multi-line string literal keep their exact text; <paramref name="isNew"/>
    /// ends the result with a line break. <paramref name="replaced"/> is the text the code replaces, if any: whether it steps
    /// out of its first line's block tells a real step in the code from a first line whose indentation the model got wrong.
    /// </summary>
    public static string AlignIndentation(string? code, string targetIndent, bool isNew, string? languageId = null, string? replaced = null)
    {
        if (string.IsNullOrEmpty(code)) return isNew ? "\n" : "";

        string normalized = code.Replace("\r\n", "\n").Replace('\r', '\n');
        string[] rawLines = normalized.Split('\n');
        var verbatimLines = FindMultilineStringLines(rawLines, languageId);

        var nonBlankLines = new List<LineInfo>();
        for (int i = 0; i < rawLines.Length; i++)
        {
            string raw = rawLines[i];
            int wsLength = LeadingSpacesAndTabs(raw);
            string content = raw.Substring(wsLength);
            if (JsText.IsBlank(content)) continue;
            nonBlankLines.Add(new LineInfo(i, Columns(raw, wsLength), JsText.TrimEnd(content)));
        }

        if (nonBlankLines.Count == 0) return isNew ? "\n" : "";

        if (nonBlankLines.Count == 1)
        {
            string res = targetIndent + nonBlankLines[0].Content;
            return isNew ? res + "\n" : res;
        }

        var first = nonBlankLines[0];
        var alignableRest = nonBlankLines.Skip(1).Where(l => !verbatimLines.Contains(l.Index)).ToList();
        int minRest = alignableRest.Count > 0 ? alignableRest.Min(l => l.LeadingSpaces) : first.LeadingSpaces;

        int effectiveFirstIndent = first.LeadingSpaces;
        int targetColumns = Columns(targetIndent, targetIndent.Length);
        int? replacedRest = LaterIndent(replaced, targetColumns);
        // The columns every line but the first moves by, and the first line's target, when the code steps out of its block.
        int? shift = first.LeadingSpaces > minRest && StepsOut(first, alignableRest, minRest, targetColumns, replacedRest, languageId)
            ? targetColumns - first.LeadingSpaces
            : null;

        // INVARIANT: a first line that continues onto the next is never re-indented: the lines after it are its continuation,
        // and their offset from it is the code's own. Only a complete first line can have lost its indent.
        bool continued = alignableRest.Count > 0 && IsContinuedBy(first.Content, alignableRest[0].Content);
        if (first.LeadingSpaces < minRest && !continued)
        {
            string trimmedFirst = JsText.Trim(first.Content);
            string trimmedSecond = JsText.Trim(alignableRest[0].Content);
            bool isPythonBlockOpener = trimmedFirst.EndsWith(':');
            bool isBracedBlockOpener = trimmedFirst.EndsWith('{');
            bool isControlKeyword = StartsWithControlKeyword(trimmedFirst);
            bool isLegitimateOpener = (isPythonBlockOpener || isBracedBlockOpener || isControlKeyword) && (minRest - first.LeadingSpaces) <= 4;

            bool isStatementTerminator = trimmedFirst.EndsWith(';');
            bool isAttributeOrDecorator = (trimmedFirst.StartsWith('[') && trimmedFirst.EndsWith(']')) || trimmedFirst.StartsWith('@');
            bool isSecondLineBrace = trimmedSecond.StartsWith('{') || trimmedSecond.StartsWith('}');
            bool isLargeGap = (minRest - first.LeadingSpaces) >= 6;

            if ((first.LeadingSpaces == 0 && !isLegitimateOpener) || isStatementTerminator || isAttributeOrDecorator || isSecondLineBrace || isLargeGap)
            {
                effectiveFirstIndent = minRest;
                // The first line lost its indent, but the later ones have the file's own: they step out as the replaced ones do.
                if (minRest < targetColumns && replacedRest == minRest) shift = 0;
            }
        }
        else if (first.LeadingSpaces > minRest && shift == null)
        {
            string trimmedFirst = JsText.Trim(first.Content);
            bool isStatementTerminator = trimmedFirst.EndsWith(';');
            bool isLargeGap = (first.LeadingSpaces - minRest) >= 4;
            if (isStatementTerminator || isLargeGap) effectiveFirstIndent = minRest;
        }

        if (shift != null)
        {
            Logger.Info("indentationAligner", $"Moved the lines after the first by {shift} columns: they step out of its block.");
        }
        else if (effectiveFirstIndent != first.LeadingSpaces)
        {
            // The one guess the aligner makes; the log shows how often model output needs it.
            Logger.Info("indentationAligner", $"Re-indented the first line from {first.LeadingSpaces} to {effectiveFirstIndent} columns " +
                $"(the lines after it start at {minRest}): {JsonSerializer.Serialize(Head(first.Content, 80))}");
        }
        else if (continued && first.LeadingSpaces == 0)
        {
            // Not re-indented (the INVARIANT above), but it may have lost its indent: only lines deeper than the target are logged.
            int targetWidth = 0;
            foreach (var rune in targetIndent.EnumerateRunes()) targetWidth += rune.Value == '\t' ? 4 : 1;
            if (targetWidth > 0 && minRest > targetWidth)
            {
                Logger.Info("indentationAligner", $"Kept a continued first line at column 0 (the lines after it start at {minRest}, " +
                    $"deeper than the target's {targetWidth}): {JsonSerializer.Serialize(Head(first.Content, 80))}");
            }
        }

        int baseIndent = Math.Min(effectiveFirstIndent, minRest);
        bool useTabs = targetIndent.Contains('\t');

        var result = new StringBuilder(normalized.Length + rawLines.Length * targetIndent.Length);
        for (int idx = 0; idx < rawLines.Length; idx++)
        {
            if (idx > 0) result.Append('\n');
            string raw = rawLines[idx];
            // Continuation lines of a multi-line string literal keep their exact characters and whitespace.
            if (verbatimLines.Contains(idx))
            {
                result.Append(raw);
                continue;
            }
            if (JsText.IsBlank(raw)) continue;

            int lineIndent;
            string content;
            if (idx == first.Index)
            {
                lineIndent = effectiveFirstIndent;
                content = first.Content;
            }
            else
            {
                int wsLength = LeadingSpacesAndTabs(raw);
                lineIndent = Columns(raw, wsLength);
                content = JsText.TrimEnd(raw.Substring(wsLength));
            }

            if (shift is { } columns)
            {
                int column = idx == first.Index ? targetColumns : lineIndent + columns;
                if (column < targetColumns)
                {
                    if (useTabs) result.Append('\t', column / 4).Append(' ', column % 4);
                    else result.Append(' ', column);
                    result.Append(content);
                    continue;
                }
                lineIndent = column;
            }

            int relativeIndent = Math.Max(0, lineIndent - (shift != null ? targetColumns : baseIndent));
            result.Append(targetIndent);
            if (relativeIndent > 0)
            {
                if (useTabs)
                {
                    result.Append('\t', relativeIndent / 4).Append(' ', relativeIndent % 4);
                }
                else
                {
                    result.Append(' ', relativeIndent);
                }
            }
            result.Append(content);
        }

        if (isNew) result.Append('\n');
        return result.ToString();
    }

    /// <summary>The smallest indent of the replaced lines after the first, when it is less than the first's (the target's); else null.</summary>
    private static int? LaterIndent(string? replaced, int targetColumns)
    {
        if (replaced == null) return null;
        var later = replaced.Replace("\r\n", "\n").Split('\n').Where(l => !JsText.IsBlank(l)).Skip(1).Select(l => Columns(l, LeadingSpacesAndTabs(l))).ToList();
        return later.Count > 0 && later.Min() < targetColumns ? later.Min() : null;
    }

    /// <summary>
    /// True when lines less indented than the first really leave its block, so every line moves by the same amount. INVARIANT:
    /// otherwise the first line's indentation is the model's mistake and is brought to theirs, as before 1.1.0 item 21.
    /// A step is real when the replaced text has one too, or the code closes a block there. Where blocks have no closing sign
    /// (Python, YAML), the code is taken at its word, unless its later lines sit exactly where a level block would.
    /// </summary>
    private static bool StepsOut(LineInfo first, List<LineInfo> rest, int minRest, int targetColumns, int? replacedRest, string? languageId)
    {
        if (minRest + targetColumns - first.LeadingSpaces < 0) return false;
        if (replacedRest != null) return true;
        string content = rest.First(l => l.LeadingSpaces < first.LeadingSpaces).Content;
        if (content[0] is '}' or ')' or ']' || content.StartsWith("</", StringComparison.Ordinal) || content.StartsWith("/>", StringComparison.Ordinal)) return true;
        bool closesBlocks = languageId == null || BraceScanner.BraceLanguages.Contains(languageId) || MarkupLocator.MarkupLanguages.Contains(languageId);
        return !closesBlocks && minRest != targetColumns && !(minRest == 0 && first.LeadingSpaces == targetColumns);
    }

    private static string Head(string s, int length) => s.Length <= length ? s : s.Substring(0, length);

    private static int LeadingSpacesAndTabs(string s)
    {
        int n = 0;
        while (n < s.Length && s[n] is ' ' or '\t') n++;
        return n;
    }

    private static int Columns(string s, int length)
    {
        int columns = 0;
        for (int i = 0; i < length; i++) columns += s[i] == '\t' ? 4 : 1;
        return columns;
    }

    private static readonly string[] ControlKeywords = ["if", "else", "for", "while", "do", "switch", "case", "default", "foreach"];

    /// <summary>/^(if|else|for|while|do|switch|case|default|foreach)\b/ with JavaScript's ASCII word boundary.</summary>
    private static bool StartsWithControlKeyword(string s)
    {
        foreach (string k in ControlKeywords)
        {
            if (s.StartsWith(k, StringComparison.Ordinal) && (s.Length == k.Length || !IsAsciiWord(s[k.Length]))) return true;
        }
        return false;
    }

    private static bool IsAsciiWord(char c) => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_';

    private static int Count(string s, char c)
    {
        int n = 0;
        foreach (char x in s)
        {
            if (x == c) n++;
        }
        return n;
    }

    /// <summary>
    /// True when the first line is an unfinished statement or expression that the next line continues: a markup tag left
    /// open, more '(' / '[' opened than closed, a line ending in an operator ('=>', '=', '&amp;&amp;', '||', '??', '?', '+',
    /// '|', a '\' line continuation), or a next line that starts with one ('.', '?.', '&amp;&amp;', '||', '??', '?', ':',
    /// '+', '|>'). A comment line is never continued.
    /// </summary>
    private static bool IsContinuedBy(string first, string next)
    {
        if (IsCommentLine(first)) return false;

        int lastOpen = first.LastIndexOf('<');
        if (lastOpen >= 0)
        {
            string lastTag = first.Substring(lastOpen);
            if (lastTag.Length > 1 && (char.IsAsciiLetter(lastTag[1]) || lastTag[1] == '_') && !lastTag.Contains('>')) return true;
        }

        if (Count(first, '(') > Count(first, ')') || Count(first, '[') > Count(first, ']')) return true;

        string end = JsText.TrimEnd(first);
        if (end.EndsWith('=') || end.EndsWith("=>", StringComparison.Ordinal) || end.EndsWith("&&", StringComparison.Ordinal) ||
            end.EndsWith('?') || end.EndsWith('+') || end.EndsWith('|') || end.EndsWith('\\'))
        {
            return true;
        }

        string start = JsText.Trim(next);
        if (start.Length == 0) return false;
        char c0 = start[0];
        if (c0 is '?' or ':' or '+') return true;
        if (start.StartsWith("&&", StringComparison.Ordinal) || start.StartsWith("||", StringComparison.Ordinal) || start.StartsWith("|>", StringComparison.Ordinal)) return true;
        return c0 == '.' && start.Length > 1 && (char.IsAsciiLetter(start[1]) || start[1] is '_' or '$');
    }

    /// <summary>
    /// A line comment or a block comment's line ("//", "///", "/*", "* text", "*/", "# text", "-- text"). A "#" directly
    /// followed by a word is a preprocessor directive, and "--i" is code.
    /// </summary>
    private static bool IsCommentLine(string line)
    {
        string t = JsText.Trim(line);
        if (t.StartsWith("//", StringComparison.Ordinal) || t.StartsWith("/*", StringComparison.Ordinal)) return true;
        if (t.Length == 0) return false;
        if (t[0] == '*') return t.Length == 1 || JsText.IsSpace(t[1]) || t[1] == '/';
        if (t[0] == '#') return t.Length == 1 || JsText.IsSpace(t[1]) || t[1] is '#' or '!';
        if (t.StartsWith("--", StringComparison.Ordinal)) return t.Length == 2 || JsText.IsSpace(t[2]);
        return false;
    }

    /// <summary>Languages whose backtick opens a string that may span lines (template literals, Go raw strings).</summary>
    private static readonly HashSet<string> BacktickStringLanguages = new(StringComparer.Ordinal)
    {
        "javascript", "javascriptreact", "typescript", "typescriptreact", "go", "vue", "svelte",
    };

    private enum MultilineMode
    {
        None,
        BlockComment,
        Backtick,
        CsharpVerbatim,
        TripleDouble,
        TripleSingle,
        PythonDocstring,
        RustRaw,
        CsharpRaw,
    }

    private static bool At(string line, int i, string s) => i + s.Length <= line.Length && string.CompareOrdinal(line, i, s, 0, s.Length) == 0;

    /// <summary>/^[ \t]*(?:[rRuUfFbB]{0,2})$/: only indentation and a string prefix before the quotes.</summary>
    private static bool IsStatementLevelPrefix(string line, int end)
    {
        int i = 0;
        while (i < end && line[i] is ' ' or '\t') i++;
        if (end - i > 2) return false;
        for (; i < end; i++)
        {
            if (line[i] is not ('r' or 'R' or 'u' or 'U' or 'f' or 'F' or 'b' or 'B')) return false;
        }
        return true;
    }

    private static bool IsHexDigit(char c) => c is (>= '0' and <= '9') or (>= 'A' and <= 'F') or (>= 'a' and <= 'f');

    /// <summary>
    /// Indices of continuation lines inside multi-line string literals whose leading/trailing whitespace is part of the
    /// runtime string value (backtick template/raw strings, C# @"...", Python/triple-quoted strings, Rust raw strings).
    /// C# raw string literals (""") are tracked so inner quotes do not desync state, but are NOT marked verbatim: C#
    /// strips indentation based on the closing """ column.
    /// </summary>
    private static HashSet<int> FindMultilineStringLines(string[] rawLines, string? languageId)
    {
        var verbatim = new HashSet<int>();
        string? lang = languageId == null ? null : JsText.ToLower(languageId);
        bool isPython = lang == "python";
        bool isCsharp = lang == "csharp";
        bool isGo = lang == "go";
        bool isRust = lang == "rust";
        bool isCpp = lang == "cpp";
        // Only where a backtick delimits a string that may span lines.
        bool supportsBacktick = lang == null || BacktickStringLanguages.Contains(lang);

        var mode = MultilineMode.None;
        string terminator = "";

        // Lines of a string that is still open: they become verbatim only once it closes.
        var pending = new List<int>();
        var settledMode = MultilineMode.None;
        void Settle()
        {
            if (settledMode != MultilineMode.None && mode == MultilineMode.None)
            {
                foreach (int idx in pending) verbatim.Add(idx);
                pending.Clear();
            }
            settledMode = mode;
        }

        for (int lineIdx = 0; lineIdx < rawLines.Length; lineIdx++)
        {
            if (lineIdx > 0 && mode is MultilineMode.Backtick or MultilineMode.CsharpVerbatim or MultilineMode.TripleDouble
                    or MultilineMode.TripleSingle or MultilineMode.RustRaw)
            {
                pending.Add(lineIdx);
            }

            string line = rawLines[lineIdx];
            for (int i = 0; i < line.Length; i++)
            {
                Settle();
                char ch = line[i];
                char next = i + 1 < line.Length ? line[i + 1] : '\0';
                bool hasNext = i + 1 < line.Length;

                if (mode == MultilineMode.BlockComment)
                {
                    if (ch == '*' && hasNext && next == '/')
                    {
                        mode = MultilineMode.None;
                        i++;
                    }
                    continue;
                }
                if (mode == MultilineMode.Backtick)
                {
                    if (!isGo && ch == '\\') i++;
                    else if (ch == '`') mode = MultilineMode.None;
                    continue;
                }
                if (mode == MultilineMode.CsharpVerbatim)
                {
                    if (ch == '"' && hasNext && next == '"') i++;
                    else if (ch == '"') mode = MultilineMode.None;
                    continue;
                }
                if (mode == MultilineMode.TripleDouble)
                {
                    if (ch == '\\') i++;
                    else if (At(line, i, "\"\"\""))
                    {
                        mode = MultilineMode.None;
                        i += 2;
                    }
                    continue;
                }
                if (mode == MultilineMode.TripleSingle)
                {
                    if (ch == '\\') i++;
                    else if (At(line, i, "'''"))
                    {
                        mode = MultilineMode.None;
                        i += 2;
                    }
                    continue;
                }
                if (mode == MultilineMode.PythonDocstring)
                {
                    if (ch == '\\') i++;
                    else if (At(line, i, terminator))
                    {
                        i += terminator.Length - 1;
                        mode = MultilineMode.None;
                        terminator = "";
                    }
                    continue;
                }
                if (mode is MultilineMode.RustRaw or MultilineMode.CsharpRaw)
                {
                    if (At(line, i, terminator))
                    {
                        i += terminator.Length - 1;
                        mode = MultilineMode.None;
                        terminator = "";
                    }
                    continue;
                }

                if (isPython && ch == '#') break;
                if (!isPython && ch == '/' && hasNext && next == '/') break;
                if (!isPython && ch == '/' && hasNext && next == '*')
                {
                    mode = MultilineMode.BlockComment;
                    i++;
                    continue;
                }

                // Check C# verbatim @" BEFORE triple-quote raw strings so @"""" opens a verbatim string, not a raw string.
                if (ch == '"' && (isCsharp || lang == null) &&
                    ((i >= 1 && line[i - 1] == '@') || (i >= 2 && line[i - 1] == '$' && line[i - 2] == '@')))
                {
                    mode = MultilineMode.CsharpVerbatim;
                    continue;
                }

                if (At(line, i, "\"\"\""))
                {
                    if (isCsharp)
                    {
                        int end = i;
                        while (end < line.Length && line[end] == '"') end++;
                        terminator = new string('"', end - i);
                        mode = MultilineMode.CsharpRaw;
                        i = end - 1;
                    }
                    else if (isPython && IsStatementLevelPrefix(line, i))
                    {
                        // Statement-level Python docstring shifts uniformly with its enclosing function/class.
                        mode = MultilineMode.PythonDocstring;
                        terminator = "\"\"\"";
                        i += 2;
                    }
                    else
                    {
                        mode = MultilineMode.TripleDouble;
                        i += 2;
                    }
                    continue;
                }
                if (At(line, i, "'''"))
                {
                    if (isPython && IsStatementLevelPrefix(line, i))
                    {
                        mode = MultilineMode.PythonDocstring;
                        terminator = "'''";
                    }
                    else
                    {
                        mode = MultilineMode.TripleSingle;
                    }
                    i += 2;
                    continue;
                }

                // A JS/TS regex literal is skipped whole: a backtick or a quote inside it (/`/g) opens no string.
                if (ch == '/')
                {
                    int regexEnd = BraceScanner.RegexLiteralEndOnLine(line, i, lang);
                    if (regexEnd > i)
                    {
                        i = regexEnd;
                        continue;
                    }
                }

                if (supportsBacktick && ch == '`')
                {
                    mode = MultilineMode.Backtick;
                    continue;
                }

                if (ch == '"')
                {
                    if (isRust)
                    {
                        string? rustTerm = BraceScanner.RustRawStringTerminator(line, i);
                        if (rustTerm != null)
                        {
                            mode = MultilineMode.RustRaw;
                            terminator = rustTerm;
                            continue;
                        }
                    }
                    i = SkipSingleLineString(line, i, '"');
                    continue;
                }

                if (ch == '\'')
                {
                    if (isRust && !BraceScanner.StartsRustCharLiteral(line, i)) continue;
                    if (isCpp && i > 0 && i + 1 < line.Length && IsHexDigit(line[i - 1]) && IsHexDigit(line[i + 1])) continue;
                    i = SkipSingleLineString(line, i, '\'');
                }
            }
            Settle();
        }

        return verbatim;
    }

    private static int SkipSingleLineString(string line, int start, char quote)
    {
        for (int i = start + 1; i < line.Length; i++)
        {
            if (line[i] == '\\') i++;
            else if (line[i] == quote) return i;
        }
        return line.Length - 1;
    }
}
