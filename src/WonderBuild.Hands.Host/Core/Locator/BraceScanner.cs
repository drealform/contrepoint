using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace WonderBuild.Hands.Host.Core.Locator;

/// <summary>Whether a range's text is sound enough to replace (balanced braces, a complete declaration).</summary>
public readonly record struct RangeHealth(bool Healthy, string Reason);

/// <summary>Braces counted outside strings and comments.</summary>
public readonly record struct BraceCounts(int OpenBraces, int CloseBraces);

/// <summary>
/// Code scanning that skips strings, comments and literals per language (core/locator/braceScanner.ts): brace counts, the
/// statement terminator, the health of a language server's range, and a declaration's block by balanced braces.
/// </summary>
public static class BraceScanner
{
    public static readonly IReadOnlySet<string> BraceLanguages = new HashSet<string>(StringComparer.Ordinal)
    {
        "csharp", "typescript", "typescriptreact", "javascript", "javascriptreact",
        "java", "c", "cpp", "rust", "go", "json", "css", "scss",
    };

    /// <summary>Languages in BraceLanguages where declarations routinely omit a trailing semicolon (ASI or Go).</summary>
    private static readonly HashSet<string> SemicolonOptionalLanguages = new(StringComparer.Ordinal)
    {
        "go", "typescript", "typescriptreact", "javascript", "javascriptreact",
    };

    private static readonly HashSet<string> RegexLanguages = new(StringComparer.Ordinal)
    {
        "javascript", "javascriptreact", "typescript", "typescriptreact",
    };

    private static readonly HashSet<string> JsxLanguages = new(StringComparer.Ordinal) { "javascriptreact", "typescriptreact" };

    private static readonly HashSet<string> RegexPrecedingKeywords = new(StringComparer.Ordinal)
    {
        "return", "case", "typeof", "in", "of", "throw", "yield", "await", "delete", "void", "new", "else",
    };

    /// <summary>Symbol kinds that normally own a braced body (or end with ';' when abstract/extern/expression-bodied).</summary>
    private static readonly HashSet<SymbolKind> BodySymbolKinds = new()
    {
        SymbolKind.Class, SymbolKind.Struct, SymbolKind.Interface, SymbolKind.Enum, SymbolKind.Namespace,
        SymbolKind.Module, SymbolKind.Method, SymbolKind.Constructor, SymbolKind.Function, SymbolKind.Operator,
    };

    /// <summary>Symbol kinds that always require braces even in semicolon-optional languages (a cut-off header is unhealthy).</summary>
    private static readonly HashSet<SymbolKind> AlwaysBracedKinds = new()
    {
        SymbolKind.Class, SymbolKind.Enum, SymbolKind.Namespace, SymbolKind.Module,
    };

    /// <summary>The character at <paramref name="index"/>, or -1 outside the text (JavaScript's undefined).</summary>
    private static int At(string text, int index) => index >= 0 && index < text.Length ? text[index] : -1;

    private static bool IsAlnumUnderscore(int c) => c is >= '0' and <= '9' or >= 'A' and <= 'Z' or >= 'a' and <= 'z' or '_';

    private static bool IsHexDigit(int c) => c is >= '0' and <= '9' or >= 'A' and <= 'F' or >= 'a' and <= 'f';

    /// <summary>/[A-Za-z0-9_$]/.test(ch) for one character.</summary>
    private static bool IsWordChar(int c) => IsAlnumUnderscore(c) || c == '$';

    /// <summary>
    /// Rust: a quote starts a character literal ('x', '\n', '\'') only when an escape, or exactly one character and a
    /// closing quote, follow it. Otherwise it is a lifetime or a loop label ('a, 'static, '_, 'outer:) and is plain code.
    /// </summary>
    public static bool StartsRustCharLiteral(string text, int quote)
    {
        int next = At(text, quote + 1);
        if (next is -1 or '\n' or '\r') return false;
        if (next == '\\') return true;
        int width = char.IsHighSurrogate((char)next) && char.IsLowSurrogate((char)At(text, quote + 2)) ? 2 : 1;
        return At(text, quote + 1 + width) == '\'';
    }

    /// <summary>
    /// Rust: the closing delimiter of a raw string whose opening quote is at <paramref name="quote"/> (r"…" closes at ",
    /// r#"…"# at "#, also with a b prefix), or null when that quote opens an ordinary string. Raw strings have no escapes.
    /// </summary>
    public static string? RustRawStringTerminator(string text, int quote)
    {
        int r = quote - 1;
        while (r >= 0 && text[r] == '#') r--;
        if (At(text, r) != 'r') return null;
        int before = r - 1;
        if (At(text, before) == 'b') before--;
        if (before >= 0 && IsAlnumUnderscore(text[before])) return null;
        return "\"" + new string('#', quote - 1 - r);
    }

    /// <summary>
    /// C#: the closing delimiter of a raw string literal whose opening run of 3+ quotes starts at <paramref name="quote"/>,
    /// or null when that quote does not open a raw string. Raw strings have no backslash escapes.
    /// </summary>
    private static string? CsharpRawStringTerminator(string text, int quote)
    {
        int end = quote;
        while (end < text.Length && text[end] == '"') end++;
        int count = end - quote;
        return count >= 3 ? new string('"', count) : null;
    }

    /// <summary>C#: true when the quote at <paramref name="quote"/> opens a verbatim string (@"...", $@"...", @$"...").</summary>
    private static bool IsCsharpVerbatimStringStart(string text, int quote)
    {
        if (quote >= 1 && text[quote - 1] == '@') return true;
        return quote >= 2 && text[quote - 1] == '$' && text[quote - 2] == '@';
    }

    /// <summary>C++14+: true when "'" at <paramref name="quote"/> is a numeric digit separator (1'000'000, 0xFF'FF).</summary>
    private static bool IsCppDigitSeparator(string text, int quote)
    {
        int prev = At(text, quote - 1);
        int next = At(text, quote + 1);
        return prev != -1 && next != -1 && IsHexDigit(prev) && IsHexDigit(next);
    }

    /// <summary>Scans a single-line JS/TS regex literal starting at '/'; returns the closing '/' index, or -1 if unclosed on the line.</summary>
    private static int FindRegexLiteralEnd(string text, int start)
    {
        bool inCharClass = false;
        for (int i = start + 1; i < text.Length; i++)
        {
            char ch = text[i];
            if (ch is '\n' or '\r') return -1;
            if (ch == '\\')
            {
                i++;
                continue;
            }
            if (inCharClass)
            {
                if (ch == ']') inCharClass = false;
                continue;
            }
            if (ch == '[')
            {
                inCharClass = true;
                continue;
            }
            if (ch == '/') return i;
        }
        return -1;
    }

    /// <summary>
    /// JS/TS: whether a '/' can start a regex literal, judged by the code before it. <paramref name="last"/> is the last
    /// code character before the slash (-1: none), <paramref name="beforeLast"/> the character right before that one,
    /// <paramref name="lastWord"/> the word the slash follows (if any) and <paramref name="next"/> the character after it.
    /// INVARIANT: a slash after '&lt;' or a bare '&gt;' is never a regex. It is a JSX closing tag or the end of a
    /// self-closing one; read as a regex, it runs to the next slash on the line and hides the brackets between them.
    /// Only '=&gt;' lets a regex follow a '&gt;'.
    /// </summary>
    private static bool CanStartRegex(int last, int beforeLast, string lastWord, int next, bool isJsx)
    {
        if (isJsx && next == '>') return false;
        if (RegexPrecedingKeywords.Contains(lastWord)) return true;
        if (last == -1) return true;
        if (last == '>') return beforeLast == '=';
        // 'i++ / 2' and 'i-- / 2' divide; a regex follows a single '+' or '-'.
        if ((last == '+' || last == '-') && beforeLast == last) return false;
        return "=([,!|&?:;{}+-*%^~".IndexOf((char)last) >= 0;
    }

    /// <summary>
    /// JS/TS: the index of the closing '/' of the regex literal that starts at <paramref name="slash"/> on this line, or -1
    /// when that slash starts none (a division, a JSX tag, another language). Judged by the code before it on the same line.
    /// </summary>
    public static int RegexLiteralEndOnLine(string line, int slash, string? languageId)
    {
        string? lang = languageId == null ? null : JsText.ToLower(languageId);
        if (lang == null || !RegexLanguages.Contains(lang)) return -1;
        int j = slash - 1;
        while (j >= 0 && (line[j] == ' ' || line[j] == '\t')) j--;
        int last = j >= 0 ? line[j] : -1;
        int beforeLast = j >= 1 ? line[j - 1] : -1;
        int wordStart = j;
        while (wordStart >= 0 && IsWordChar(line[wordStart])) wordStart--;
        string lastWord = line.Substring(wordStart + 1, j - wordStart);
        if (!CanStartRegex(last, beforeLast, lastWord, At(line, slash + 1), JsxLanguages.Contains(lang))) return -1;
        return FindRegexLiteralEnd(line, slash);
    }

    /// <summary>What opens a comment or literal in code (the scanner's states start only at these).</summary>
    private const string CodeStops = "/'\"`";

    /// <summary>The index of the next of <paramref name="chars"/> in <paramref name="text"/> from <paramref name="from"/>, or text.Length.</summary>
    private static int NextMatch(string text, int from, string chars)
    {
        int found = text.AsSpan(from).IndexOfAny(chars);
        return found < 0 ? text.Length : from + found;
    }

    /// <summary>
    /// Calls <paramref name="visit"/> for every character outside strings and comments, in order; stops early when it
    /// returns true. Handles language-specific literals for rust, csharp, go, cpp, css/scss and JS/TS/JSX; others use
    /// C-family rules. <paramref name="only"/>, when given, names the characters visit reads: others need not be visited,
    /// so runs of plain code may be skipped (not in JS/TS, whose regex literals are told by the code before them).
    /// <paramref name="lineEndsStrings"/>: an ordinary '…' or "…" string ends at the end of its line, as in the brace
    /// languages (only verbatim, raw, template and backtick strings, Rust's "…" strings and block comments span lines), so an
    /// unterminated quote in a half-typed line does not hide the rest of the file; the line break is then code. A backtick
    /// then opens a string only where it is one (JS/TS template literals, Go raw strings); elsewhere it is a stray character.
    /// </summary>
    public static void ScanCodeChars(string text, Func<int, char, bool> visit, string? languageId = null, string? only = null, bool lineEndsStrings = false)
    {
        bool rust = languageId == "rust";
        bool csharp = languageId == "csharp";
        bool go = languageId == "go";
        bool cpp = languageId == "cpp";
        bool isCss = languageId == "css";
        bool isScss = languageId == "scss";
        bool isRegexLang = languageId != null && RegexLanguages.Contains(languageId);
        bool isJsx = languageId != null && JsxLanguages.Contains(languageId);
        bool inSingleQuote = false;
        bool inDoubleQuote = false;
        bool inVerbatimDoubleQuote = false;
        bool inBacktick = false;
        bool inLineComment = false;
        bool inBlockComment = false;
        string? rawTerminator = null;
        int lastNonWsChar = -1;
        // The character right before lastNonWsChar (it may be whitespace): tells '=>' from '>' and 'i++' from '+'.
        int beforeLastNonWsChar = -1;
        string lastWord = "";
        // A code character that is not one of these changes nothing here: only the comment and literal openers matter.
        string? codeStops = only != null && !isRegexLang && !isJsx ? CodeStops + only : null;
        string singleQuoteStops = lineEndsStrings ? "'\\\n" : "'\\";
        // A Rust string may hold line breaks.
        bool lineEndsDoubleQuotes = lineEndsStrings && !rust;
        bool backtickOpensString = !lineEndsStrings || isRegexLang || go;
        string doubleQuoteStops = lineEndsDoubleQuotes ? "\"\\\n" : "\"\\";

        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            int next = At(text, i + 1);

            // Comments and literals are skipped to their next significant character in one step.
            if (rawTerminator != null)
            {
                int end = text.IndexOf(rawTerminator, i, StringComparison.Ordinal);
                i = end < 0 ? text.Length : end + rawTerminator.Length - 1;
                rawTerminator = null;
                continue;
            }
            if (inLineComment)
            {
                int end = text.IndexOf('\n', i);
                i = end < 0 ? text.Length : end;
                inLineComment = false;
                continue;
            }
            if (inBlockComment)
            {
                int end = text.IndexOf("*/", i, StringComparison.Ordinal);
                i = end < 0 ? text.Length : end + 1;
                inBlockComment = false;
                continue;
            }
            if (inSingleQuote)
            {
                // With lineEndsStrings a line break ends the string and is read as code below.
                if (lineEndsStrings && ch == '\n') inSingleQuote = false;
                else
                {
                    if (ch != '\\' && ch != '\'') i = NextMatch(text, i, singleQuoteStops) - 1;
                    else if (ch == '\\') i += lineEndsStrings && next == '\n' ? 0 : 1;
                    else inSingleQuote = false;
                    continue;
                }
            }
            if (inVerbatimDoubleQuote)
            {
                if (ch != '"') i = NextMatch(text, i, "\"") - 1;
                else if (next == '"') i++;
                else inVerbatimDoubleQuote = false;
                continue;
            }
            if (inDoubleQuote)
            {
                if (lineEndsDoubleQuotes && ch == '\n') inDoubleQuote = false;
                else
                {
                    if (ch != '\\' && ch != '"') i = NextMatch(text, i, doubleQuoteStops) - 1;
                    else if (ch == '\\') i += lineEndsDoubleQuotes && next == '\n' ? 0 : 1;
                    else inDoubleQuote = false;
                    continue;
                }
            }
            if (inBacktick)
            {
                if (ch != '\\' && ch != '`') i = NextMatch(text, i, "`\\") - 1;
                else if (!go && ch == '\\') i++;
                else if (ch == '`') inBacktick = false;
                continue;
            }

            // Code the visitor does not read (see only) is skipped to the next character that it reads or that opens a
            // comment or literal.
            if (codeStops != null && codeStops.IndexOf(ch) < 0)
            {
                i = NextMatch(text, i, codeStops) - 1;
                continue;
            }

            if (ch == '/' && next == '/' && !isCss && !(isScss && (At(text, i - 1) == ':' || At(text, i - 1) == '(')))
            {
                inLineComment = true;
                i++;
                continue;
            }
            if (ch == '/' && next == '*')
            {
                inBlockComment = true;
                i++;
                continue;
            }
            if (ch == '/' && isRegexLang && CanStartRegex(lastNonWsChar, beforeLastNonWsChar, lastWord, next, isJsx))
            {
                int regexEnd = FindRegexLiteralEnd(text, i);
                if (regexEnd > i)
                {
                    i = regexEnd;
                    lastNonWsChar = '/';
                    lastWord = "";
                    continue;
                }
            }
            if (ch == '\'')
            {
                if (rust && !StartsRustCharLiteral(text, i)) continue;
                if (cpp && IsCppDigitSeparator(text, i)) continue;
                // In JSX/TSX text (<p>Don't</p>), an apostrophe right after an identifier char (not a JS keyword) cannot open a string.
                if (isJsx && i > 0 && IsAlnumUnderscore(text[i - 1]) && !RegexPrecedingKeywords.Contains(lastWord)) continue;
                inSingleQuote = true;
                lastNonWsChar = '\'';
                lastWord = "";
                continue;
            }
            if (ch == '"')
            {
                lastNonWsChar = '"';
                lastWord = "";
                if (rust)
                {
                    rawTerminator = RustRawStringTerminator(text, i);
                    if (rawTerminator != null) continue;
                }
                else if (csharp)
                {
                    // Check verbatim @" BEFORE raw """ so @"""" (a 1-char " string) is not misread as a raw string opener.
                    if (IsCsharpVerbatimStringStart(text, i))
                    {
                        inVerbatimDoubleQuote = true;
                        continue;
                    }
                    rawTerminator = CsharpRawStringTerminator(text, i);
                    if (rawTerminator != null)
                    {
                        i += rawTerminator.Length - 1;
                        continue;
                    }
                }
                inDoubleQuote = true;
                continue;
            }
            if (ch == '`' && backtickOpensString)
            {
                inBacktick = true;
                lastNonWsChar = '`';
                lastWord = "";
                continue;
            }

            if (ch != ' ' && ch != '\t' && ch != '\n' && ch != '\r')
            {
                if (IsWordChar(ch))
                {
                    lastWord = IsWordChar(At(text, i - 1)) ? lastWord + ch : ch.ToString();
                }
                else
                {
                    lastWord = "";
                }
                lastNonWsChar = ch;
                beforeLastNonWsChar = At(text, i - 1);
            }

            if (visit(i, ch)) return;
        }
    }

    public static BraceCounts CountCodeBraces(string text, string? languageId = null)
    {
        int openBraces = 0;
        int closeBraces = 0;
        ScanCodeChars(text, (_, ch) =>
        {
            if (ch == '{') openBraces++;
            else if (ch == '}') closeBraces++;
            return false;
        }, languageId, "{}");
        return new BraceCounts(openBraces, closeBraces);
    }

    /// <summary>Index of the first ';' outside strings, comments and nested brackets, or -1 when the text has none.</summary>
    public static int FindStatementTerminator(string text, string? languageId = null)
    {
        int depth = 0;
        int terminator = -1;
        ScanCodeChars(text, (index, ch) =>
        {
            if (ch is '{' or '(' or '[') depth++;
            else if (ch is '}' or ')' or ']') depth--;
            else if (ch == ';' && depth == 0)
            {
                terminator = index;
                return true;
            }
            return depth < 0;
        }, languageId, "{}()[];");
        return terminator;
    }

    private static readonly Regex TruncatedClassHeader = new(
        $"^{JsText.Space}*(?:export{JsText.Space}+)?(?:default{JsText.Space}+)?(?:abstract{JsText.Space}+)?class{JsText.Boundary}", RegexOptions.CultureInvariant);

    private static readonly Regex TruncatedGoFunc = new($"^{JsText.Space}*func{JsText.Boundary}", RegexOptions.CultureInvariant);

    private static readonly Regex TruncatedFunction = new(
        $"^{JsText.Space}*(?:export{JsText.Space}+)?(?:default{JsText.Space}+)?(?:async{JsText.Space}+)?function{JsText.Boundary}", RegexOptions.CultureInvariant);

    public static RangeHealth IsAstRangeHealthy(TextSnapshot document, Range range, SymbolKind? symbolKind = null)
    {
        string text = JsText.Trim(document.GetText(range));
        if (text.Length == 0)
        {
            return new RangeHealth(false, "AST range is empty.");
        }

        if (!BraceLanguages.Contains(document.LanguageId))
        {
            return new RangeHealth(true, $"Non-brace language ({document.LanguageId}); trusting AST.");
        }

        int openBraces = 0, closeBraces = 0, openParens = 0, closeParens = 0, openBrackets = 0, closeBrackets = 0;
        ScanCodeChars(text, (_, ch) =>
        {
            if (ch == '{') openBraces++;
            else if (ch == '}') closeBraces++;
            else if (ch == '(') openParens++;
            else if (ch == ')') closeParens++;
            else if (ch == '[') openBrackets++;
            else if (ch == ']') closeBrackets++;
            return false;
        }, document.LanguageId, "{}()[]");

        if (openBraces != closeBraces)
        {
            return new RangeHealth(false,
                $"AST range (L{range.Start.Line + 1}-L{range.End.Line + 1}) has unbalanced braces (open={openBraces}, close={closeBraces}).");
        }

        if (openBraces > 0)
        {
            return new RangeHealth(true, $"Balanced braces ({openBraces}/{closeBraces}).");
        }

        if (text.EndsWith(';'))
        {
            return new RangeHealth(true, "Expression-bodied or abstract signature ending with semicolon.");
        }

        // A range with no braces that stops right before a '{' was cut before its own body (a method header, a property
        // without its accessors): replacing it would leave the old body behind. A declaration that really has no body is
        // followed by the next member, a separator or the parent's '}'.
        if (NextNonWhitespaceAfter(document, range.End) == '{')
        {
            return new RangeHealth(false,
                $"AST range (L{range.Start.Line + 1}-L{range.End.Line + 1}) has 0 opening braces and stops before its '{{'.");
        }

        bool balancedGroupings = openParens == closeParens && openBrackets == closeBrackets;
        if (balancedGroupings && symbolKind != null && !BodySymbolKinds.Contains(symbolKind.Value))
        {
            return new RangeHealth(true, "Non-body declaration without braces or trailing semicolon.");
        }

        // Semicolon-optional brace languages (Go, ASI TS/JS) routinely omit ';' on valid declarations (type aliases,
        // arrow functions, ambient/abstract signatures) that have no braces, while concrete function/class headers cut off
        // before their '{' remain unhealthy.
        if (
            balancedGroupings &&
            SemicolonOptionalLanguages.Contains(document.LanguageId) &&
            !(symbolKind != null && AlwaysBracedKinds.Contains(symbolKind.Value)) &&
            !EndsWithContinuation(text) &&
            !IsTruncatedBodyHeader(text, document.LanguageId))
        {
            return new RangeHealth(true, $"Semicolon-optional declaration ({document.LanguageId}) without braces.");
        }

        return new RangeHealth(false,
            $"AST range (L{range.Start.Line + 1}-L{range.End.Line + 1}) has 0 opening braces and does not end with ';'.");
    }

    /// <summary>/(?:[(,=]|=&gt;)$/.test(text).</summary>
    private static bool EndsWithContinuation(string text) =>
        text.Length > 0 && (text[^1] is '(' or ',' or '=' || text.EndsWith("=>", StringComparison.Ordinal));

    /// <summary>The first non-whitespace character at or after <paramref name="position"/>; -1 when only whitespace is left in the document.</summary>
    private static int NextNonWhitespaceAfter(TextSnapshot document, Position position)
    {
        for (int line = Math.Max(0, position.Line); line < document.LineCount; line++)
        {
            string lineText = document.LineAt(line).Text;
            string rest = line == position.Line ? JsSlice(lineText, position.Character) : lineText;
            int at = TextSnapshot.FirstNonSpace(rest);
            if (at >= 0) return rest[at];
        }
        return -1;
    }

    /// <summary>text.slice(start): a negative start counts from the end; past the end gives "".</summary>
    private static string JsSlice(string text, int start)
    {
        if (start < 0) start = Math.Max(0, text.Length + start);
        return start >= text.Length ? "" : text.Substring(start);
    }

    /// <summary>True when a brace-less TS/JS/Go range looks like a concrete function/class header cut off before its '{'.</summary>
    private static bool IsTruncatedBodyHeader(string text, string languageId)
    {
        if (TruncatedClassHeader.IsMatch(text)) return true;
        if (languageId == "go")
        {
            return TruncatedGoFunc.IsMatch(text);
        }
        return TruncatedFunction.IsMatch(text) && !text.Contains("=>", StringComparison.Ordinal);
    }

    public static SymbolResolutionResult ScanBalancedBlock(TextSnapshot document, int declLine)
    {
        int startLine = declLine;
        while (startLine > 0)
        {
            string prevText = JsText.Trim(document.LineAt(startLine - 1).Text);
            if (prevText.StartsWith('[') || prevText.StartsWith('@') || prevText.StartsWith("#[", StringComparison.Ordinal))
            {
                startLine--;
            }
            else
            {
                break;
            }
        }

        string declText = document.LineAt(declLine).Text;
        int declIndent = 0;
        while (declIndent < declText.Length && declText[declIndent] is ' ' or '\t') declIndent++;

        var siblingBoundaryRegex = JsText.Pattern(
            $"^[ \\t]{{0,{declIndent}}}(?:public|private|protected|internal|static|async|virtual|override|abstract|sealed|export|const|let|var|type|interface|class|function|func|package|def|\\[|#\\[|(?:pub|fn|impl|struct|enum|trait|mod){JsText.Boundary})");
        // A column-0 declaration has no enclosing parent block; matching ^} at declIndent 0 would clamp off its own closing brace.
        var parentClosingBraceRegex = declIndent > 0 ? JsText.Pattern($"^[ \\t]{{0,{declIndent - 1}}}}}") : null;

        // The lines from the declaration on, as one text, read by ScanCodeChars: braces count only in code, and a line can
        // end the block only when it starts in code (not inside a block comment, string or other literal).
        int lineCount = document.LineCount - declLine;
        var lineStarts = new int[lineCount];
        var text = new StringBuilder();
        for (int k = 0; k < lineCount; k++)
        {
            if (k > 0) text.Append('\n');
            lineStarts[k] = text.Length;
            text.Append(document.LineAt(declLine + k).Text);
        }

        int depth = 0;
        bool sawOpenBrace = false;
        int nextLine = 1;
        SymbolResolutionResult? found = null;
        ScanCodeChars(text.ToString(), (index, ch) =>
        {
            // Lines that started before this character. One that starts at it starts in code (a line opening with a comment
            // or literal starts in code too, but cannot match a boundary); the others start inside a comment or literal.
            while (nextLine < lineCount && lineStarts[nextLine] <= index)
            {
                int lineIdx = declLine + nextLine;
                bool startsInCode = lineStarts[nextLine] == index;
                nextLine++;
                if (!startsInCode) continue;
                string lineText = document.LineAt(lineIdx).Text;
                if (!JsText.IsMatch(siblingBoundaryRegex, lineText, "braceScanner")
                    && (parentClosingBraceRegex == null || !JsText.IsMatch(parentClosingBraceRegex, lineText, "braceScanner")))
                {
                    continue;
                }
                if (!sawOpenBrace)
                {
                    // Reached the next declaration without ever seeing '{' or ';': stop rather than swallowing the next block.
                    found = new SymbolResolutionResult
                    {
                        Source = ResolutionSource.None,
                        IsDegradedSignatureOnly = false,
                        Reason = $"Reached sibling/parent boundary on L{lineIdx + 1} before finding '{{' or ';'.",
                    };
                    return true;
                }
                if (depth > 0)
                {
                    int fallbackEndLine = lineIdx - 1;
                    while (fallbackEndLine > declLine && JsText.Trim(document.LineAt(fallbackEndLine).Text).Length == 0)
                    {
                        fallbackEndLine--;
                    }
                    found = new SymbolResolutionResult
                    {
                        Range = new Range(new Position(startLine, 0), document.LineAt(fallbackEndLine).Range.End),
                        Source = ResolutionSource.BraceHeuristic,
                        IsDegradedSignatureOnly = false,
                        BoundsGuessed = true,
                        Reason = $"Unbalanced braces clamped at sibling/parent boundary on L{lineIdx + 1}.",
                    };
                    return true;
                }
            }

            int line = declLine + nextLine - 1;
            if (ch == '{')
            {
                depth++;
                sawOpenBrace = true;
            }
            else if (ch == '}')
            {
                depth--;
                if (sawOpenBrace && depth == 0)
                {
                    found = new SymbolResolutionResult
                    {
                        Range = new Range(new Position(startLine, 0), document.LineAt(line).Range.End),
                        Source = ResolutionSource.BraceHeuristic,
                        IsDegradedSignatureOnly = false,
                        Reason = $"Matched balanced braces from L{startLine + 1} to L{line + 1}.",
                    };
                    return true;
                }
            }
            else if (!sawOpenBrace && ch == ';')
            {
                found = new SymbolResolutionResult
                {
                    Range = new Range(new Position(startLine, 0), document.LineAt(line).Range.End),
                    Source = ResolutionSource.BraceHeuristic,
                    IsDegradedSignatureOnly = false,
                    Reason = $"Matched semicolon declaration from L{startLine + 1} to L{line + 1}.",
                };
                return true;
            }
            return false;
        }, document.LanguageId, lineEndsStrings: true);
        if (found != null) return found;

        return new SymbolResolutionResult
        {
            Source = ResolutionSource.None,
            IsDegradedSignatureOnly = false,
            Reason = "Lexical scan reached EOF without closing boundary.",
        };
    }
}
