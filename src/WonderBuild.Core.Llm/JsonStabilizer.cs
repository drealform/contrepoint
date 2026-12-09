using System;
using System.Collections.Generic;
using System.Text;

namespace WonderBuild.Core.Llm;

/// <summary>
/// Fault-tolerant JSON repair engine for unconstrained or free-form LLM outputs.
/// Repairs unescaped internal quotes in string values (such as code snippets or XML),
/// missing commas between properties, trailing commas, comments, and unclosed brackets.
/// </summary>
public static class JsonStabilizer
{
    public static string Repair(string? rawJson)
    {
        return Repair(rawJson, out _);
    }

    public static string Repair(string? rawJson, out IReadOnlyList<string> issuesFixed)
    {
        string result = RepairCore(rawJson, out issuesFixed);

        if (issuesFixed.Count > 0)
        {
            string issuesSummary = string.Join("; ", issuesFixed);

            Serilog.Log.Warning("[JsonStabilizer] Repaired malformed JSON payload ({IssueCount} issue(s) fixed: {Issues})", issuesFixed.Count, issuesSummary);

            WonderBuild.Core.Telemetry.SystemHealthTelemetryStore.Instance.RecordJsonStabilization(issuesSummary);
        }

        return result;
    }

    /// <summary>
    /// True when repairing this payload required closing an unterminated string literal at EOF —
    /// the unambiguous marker of a truncated response. Small syntactic mistakes (unescaped quotes,
    /// missing commas, trailing commas) never produce this condition and remain fully trusted.
    /// </summary>
    public static bool RequiredEofTruncationRepair(string? rawJson)
    {
        RepairCore(rawJson, out IReadOnlyList<string> issuesFixed);
        for (int i = 0; i < issuesFixed.Count; i++)
        {
            if (issuesFixed[i].StartsWith("Closed unterminated string literal at EOF", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True when repairing <paramref name="rawJson"/> required closing an unterminated string literal at EOF or
    /// appending more than one missing closing delimiter (e.g. truncated mid-array or mid-nested-object at an output
    /// token limit). A single missing outer brace on an otherwise complete object is not treated as truncation.
    /// Only the last JSON value in the text is judged: prose around it (a model's lead-in or closing remark) is not
    /// JSON, so a quote or a bracket there says nothing about where the answer stopped.
    /// </summary>
    public static bool AppearsTruncated(string? rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson)) return false;

        string text = StripMarkdownFences(rawJson, out _);
        text = StripComments(text, out _);
        text = SanitizeQuotesAndTokens(text, out _, out _, out _, out _, out _);
        return LastJsonValueIsCutOff(text);
    }

    /// <summary>
    /// Whether the text ends inside a JSON value: in an open string, or with more than one delimiter still open.
    /// Outside any value (before the first one, and after a value closed) every character is skipped until a value
    /// starts, so text around the JSON is never read as part of it. A value starts at '{', or at a '[' followed by
    /// '{', '[', '"' or ']': a bracket in prose ("see [1 below") is followed by something else.
    /// </summary>
    private static bool LastJsonValueIsCutOff(string text)
    {
        var open = new Stack<char>();
        bool inString = false;
        bool isEscaped = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (open.Count == 0)
            {
                if (c == '{' || (c == '[' && StartsJsonArray(text, i))) open.Push(c);
                continue;
            }

            if (inString)
            {
                if (isEscaped) isEscaped = false;
                else if (c == '\\') isEscaped = true;
                else if (c == '"') inString = false;
                continue;
            }

            if (c == '"') inString = true;
            else if (c == '{' || c == '[') open.Push(c);
            else if ((c == '}' && open.Peek() == '{') || (c == ']' && open.Peek() == '[')) open.Pop();
        }

        return inString || open.Count > 1;
    }

    private static bool StartsJsonArray(string text, int bracket)
    {
        int next = bracket + 1;
        while (next < text.Length && char.IsWhiteSpace(text[next])) next++;
        // A '[' that ends the text is an array the answer stopped in.
        return next >= text.Length || text[next] is '{' or '[' or '"' or ']';
    }

    private static string RepairCore(string? rawJson, out IReadOnlyList<string> issuesFixed)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            issuesFixed = Array.Empty<string>();
            return string.Empty;
        }

        string text = StripMarkdownFences(rawJson, out bool fencesStripped);
        text = StripComments(text, out int commentsRemoved);
        text = SanitizeQuotesAndTokens(
            text,
            out int unescapedQuotes,
            out int controlCharsSanitized,
            out int missingCommas,
            out int trailingCommas,
            out int invalidEscapes);
        text = BalanceBrackets(
            text,
            out bool closedUnterminatedString,
            out int closedBraces,
            out int closedBrackets);

        string result = text.Trim();
        if (!string.Equals(result, rawJson.Trim(), StringComparison.Ordinal))
        {
            var issues = new List<string>(4);
            if (fencesStripped)
            {
                issues.Add("Stripped markdown code fences");
            }
            if (commentsRemoved > 0)
            {
                issues.Add($"Stripped {commentsRemoved} comment(s)");
            }
            if (unescapedQuotes > 0)
            {
                issues.Add($"Escaped {unescapedQuotes} unescaped quote(s)");
            }
            if (invalidEscapes > 0)
            {
                issues.Add($"Re-escaped {invalidEscapes} invalid escape sequence(s)");
            }
            if (controlCharsSanitized > 0)
            {
                issues.Add($"Sanitized {controlCharsSanitized} unescaped newline/control char(s) in string literal(s)");
            }
            if (missingCommas > 0)
            {
                issues.Add($"Inserted {missingCommas} missing comma(s)");
            }
            if (trailingCommas > 0)
            {
                issues.Add($"Removed {trailingCommas} trailing comma(s)");
            }
            if (closedUnterminatedString)
            {
                issues.Add("Closed unterminated string literal at EOF");
            }
            if (closedBraces > 0 || closedBrackets > 0)
            {
                issues.Add($"Balanced unclosed brackets (appended {closedBraces} '}}', {closedBrackets} ']')");
            }

            if (issues.Count == 0)
            {
                issues.Add("Normalized malformed syntax / delimiters");
            }

            issuesFixed = issues;
        }
        else
        {
            issuesFixed = Array.Empty<string>();
        }

        return result;
    }

    private static string StripMarkdownFences(string text, out bool fencesStripped)
    {
        fencesStripped = false;
        string trimmed = text.Trim();
        if (trimmed.StartsWith("```"))
        {
            int firstNewline = trimmed.IndexOf('\n');
            if (firstNewline != -1)
            {
                trimmed = trimmed[(firstNewline + 1)..];
            }

            int lastFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
            if (lastFence != -1)
            {
                trimmed = trimmed[..lastFence];
            }

            fencesStripped = true;
            return trimmed.Trim();
        }

        return text;
    }

    private static string StripComments(string text, out int commentsRemoved)
    {
        commentsRemoved = 0;
        if (text.IndexOf('/') == -1)
        {
            return text;
        }

        var sb = new StringBuilder(text.Length);
        bool inString = false;
        bool isEscaped = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];

            if (inString)
            {
                sb.Append(c);
                if (isEscaped)
                {
                    isEscaped = false;
                    continue;
                }
                if (c == '\\')
                {
                    isEscaped = true;
                    continue;
                }
                if (c == '"')
                {
                    inString = false;
                }
                continue;
            }

            if (c == '"')
            {
                inString = true;
                sb.Append(c);
                continue;
            }

            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                commentsRemoved++;
                while (i < text.Length && text[i] != '\n')
                {
                    i++;
                }
                if (i < text.Length)
                {
                    sb.Append('\n');
                }
                continue;
            }

            if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                commentsRemoved++;
                i += 2;
                while (i + 1 < text.Length && !(text[i] == '*' && text[i + 1] == '/'))
                {
                    i++;
                }
                i++;
                continue;
            }

            sb.Append(c);
        }

        return sb.ToString();
    }

    private static string SanitizeQuotesAndTokens(
        string text,
        out int unescapedQuotes,
        out int controlCharsSanitized,
        out int missingCommas,
        out int trailingCommas,
        out int invalidEscapes)
    {
        unescapedQuotes = 0;
        controlCharsSanitized = 0;
        missingCommas = 0;
        trailingCommas = 0;
        invalidEscapes = 0;

        var sb = new StringBuilder(text.Length + 64);
        bool inString = false;
        bool isEscaped = false;
        bool inKey = false;
        bool afterColon = false;
        var containerStack = new Stack<bool>(); // false = Object ({}), true = Array ([])

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];

            if (inString)
            {
                if (isEscaped)
                {
                    // Invalid escape sequence (e.g. \P from an unescaped Windows path):
                    // re-escape the backslash so the literal character sequence survives decoding.
                    if (!IsValidJsonEscapeChar(c))
                    {
                        sb.Append('\\');
                        invalidEscapes++;
                    }
                    sb.Append(c);
                    isEscaped = false;
                    continue;
                }

                if (c == '\\')
                {
                    sb.Append(c);
                    isEscaped = true;
                    continue;
                }

                if (c == '\r')
                {
                    controlCharsSanitized++;
                    continue;
                }

                if (c == '\n')
                {
                    sb.Append("\\n");
                    controlCharsSanitized++;
                    continue;
                }

                if (c == '\t')
                {
                    sb.Append("\\t");
                    controlCharsSanitized++;
                    continue;
                }

                if (c == '"')
                {
                    // Handle verbatim doubled quotes "" emitted inside strings
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        char nextChar = i + 2 < text.Length ? text[i + 2] : '\0';
                        bool isXmlAttributeOpen = sb.Length > 0 && sb[^1] == '=';
                        bool isFollowedByContent = nextChar != '\0' && !char.IsWhiteSpace(nextChar) && nextChar != ';' && nextChar != ',' && nextChar != '}' && nextChar != ']' && nextChar != ')';
                        bool isPrecededByContent = sb.Length > 0 && !char.IsWhiteSpace(sb[^1]) && sb[^1] != '=' && sb[^1] != '(' && sb[^1] != '[' && sb[^1] != '{' && sb[^1] != ',';
                        bool isXmlAttributeClose = isPrecededByContent && (char.IsWhiteSpace(nextChar) || nextChar == '>' || nextChar == '/' || nextChar == '\0');

                        if (isXmlAttributeOpen || isXmlAttributeClose || (isFollowedByContent && (sb.Length == 0 || sb[^1] == '=' || char.IsWhiteSpace(sb[^1]))))
                        {
                            // Verbatim doubled quote representing an escaped single quote in code/markup (e.g. attr=""val"")
                            sb.Append("\\\"");
                            i++;
                            unescapedQuotes++;
                            continue;
                        }

                        sb.Append("\\\"\\\"");
                        i++;
                        unescapedQuotes += 2;
                        continue;
                    }

                    char next = PeekNextNonWhitespace(text, i + 1);
                    int nextIdx = FindNextNonWhitespaceIndex(text, i + 1);

                    if (inKey)
                    {
                        if (next == ':' || next == '\0')
                        {
                            inString = false;
                            inKey = false;
                            afterColon = false;
                            sb.Append('"');
                        }
                        else
                        {
                            sb.Append("\\\"");
                            unescapedQuotes++;
                        }
                    }
                    else
                    {
                        bool inArray = containerStack.Count > 0 && containerStack.Peek();
                        bool isClose = false;

                        if (next == ',')
                        {
                            if (inArray || IsValidKeyAfterComma(text, nextIdx))
                            {
                                isClose = true;
                            }
                        }
                        else if (next == '}')
                        {
                            if (IsValidAfterBrace(text, nextIdx))
                            {
                                isClose = true;
                            }
                        }
                        else if (next == ']')
                        {
                            if (IsValidAfterBrace(text, nextIdx))
                            {
                                isClose = true;
                            }
                        }
                        else if (next == '\0')
                        {
                            isClose = true;
                        }

                        if (isClose)
                        {
                            inString = false;
                            afterColon = false;
                            sb.Append('"');
                        }
                        else
                        {
                            sb.Append("\\\"");
                            unescapedQuotes++;
                        }
                    }
                    continue;
                }

                sb.Append(c);
                continue;
            }

            // Outside string
            if (c == '"')
            {
                bool inArray = containerStack.Count > 0 && containerStack.Peek();
                inKey = !inArray && !afterColon;

                if (inKey && NeedsCommaBeforeKey(sb))
                {
                    sb.Append(',');
                    missingCommas++;
                }

                inString = true;
                isEscaped = false;
                sb.Append('"');
                continue;
            }

            if (c == ':')
            {
                afterColon = true;
                inKey = false;
                sb.Append(':');
                continue;
            }

            if (c == '{')
            {
                containerStack.Push(false);
                afterColon = false;
                inKey = false;
                sb.Append('{');
                continue;
            }

            if (c == '}')
            {
                TrimTrailingComma(sb, ref trailingCommas);
                if (containerStack.Count > 0 && !containerStack.Peek())
                {
                    containerStack.Pop();
                }
                afterColon = false;
                inKey = false;
                sb.Append(c);
                continue;
            }

            if (c == '[')
            {
                containerStack.Push(true);
                afterColon = true;
                inKey = false;
                sb.Append('[');
                continue;
            }

            if (c == ']')
            {
                TrimTrailingComma(sb, ref trailingCommas);
                if (containerStack.Count > 0 && containerStack.Peek())
                {
                    containerStack.Pop();
                }
                afterColon = false;
                inKey = false;
                sb.Append(c);
                continue;
            }

            if (c == ',')
            {
                bool inArray = containerStack.Count > 0 && containerStack.Peek();
                afterColon = inArray;
                inKey = false;
                sb.Append(c);
                continue;
            }

            sb.Append(c);
        }

        return sb.ToString();
    }

    private static bool IsValidJsonEscapeChar(char c)
    {
        // \u is passed through as-is even when malformed (\u12): the intent is ambiguous
        // and the consumer rejects it explicitly if truly broken.
        return c is '"' or '\\' or '/' or 'b' or 'f' or 'n' or 'r' or 't' or 'u';
    }

    private static bool IsValidKeyAfterComma(string text, int commaIdx)
    {
        int quoteIdx = FindNextNonWhitespaceIndex(text, commaIdx + 1);
        if (quoteIdx == -1) return true;
        char nxt = text[quoteIdx];
        if (nxt is '{' or '}' or ']' or '[') return true;
        if (nxt != '"') return false;

        return IsNextStringAKey(text, quoteIdx);
    }

    /// <summary>
    /// A quote followed by '}' or ']' only ends the string when the JSON continues validly after that bracket. Code in a
    /// string value often has "...}," (e.g. new[] { "a", "b" }, x), so a following comma must lead to a key or a
    /// structural character, not to more code.
    /// </summary>
    private static bool IsValidAfterBrace(string text, int braceIdx)
    {
        int nextIdx = FindNextNonWhitespaceIndex(text, braceIdx + 1);
        if (nextIdx == -1) return true;
        char nxt = text[nextIdx];
        if (nxt == ',') return IsValidKeyAfterComma(text, nextIdx);
        return nxt is '}' or ']';
    }

    private static bool NeedsCommaBeforeKey(StringBuilder sb)
    {
        for (int i = sb.Length - 1; i >= 0; i--)
        {
            char c = sb[i];
            if (char.IsWhiteSpace(c)) continue;

            return c != '{' && c != '[' && c != ',' && c != ':';
        }
        return false;
    }

    private static void TrimTrailingComma(StringBuilder sb, ref int trailingCommas)
    {
        for (int i = sb.Length - 1; i >= 0; i--)
        {
            char c = sb[i];
            if (char.IsWhiteSpace(c)) continue;
            if (c == ',')
            {
                sb.Remove(i, 1);
                trailingCommas++;
            }
            break;
        }
    }

    private static int FindNextNonWhitespaceIndex(string text, int startIndex)
    {
        for (int i = startIndex; i < text.Length; i++)
        {
            if (!char.IsWhiteSpace(text[i])) return i;
        }
        return -1;
    }

    private static char PeekNextNonWhitespace(string text, int startIndex)
    {
        int idx = FindNextNonWhitespaceIndex(text, startIndex);
        return idx != -1 ? text[idx] : '\0';
    }

    private static bool IsNextStringAKey(string text, int quoteIndex)
    {
        if (quoteIndex < 0 || quoteIndex >= text.Length || text[quoteIndex] != '"') return false;

        bool isEscaped = false;
        for (int i = quoteIndex + 1; i < text.Length; i++)
        {
            char c = text[i];
            if (isEscaped)
            {
                isEscaped = false;
                continue;
            }
            if (c == '\\')
            {
                isEscaped = true;
                continue;
            }
            if (c == '"')
            {
                char next = PeekNextNonWhitespace(text, i + 1);
                return next == ':';
            }
            if (c == '\n' || c == '\r' || c == '{' || c == '}')
            {
                return false;
            }
        }
        return false;
    }

    private static string BalanceBrackets(
        string text,
        out bool closedUnterminatedString,
        out int closedBraces,
        out int closedBrackets)
    {
        closedUnterminatedString = false;
        closedBraces = 0;
        closedBrackets = 0;

        var stack = new Stack<char>();
        bool inString = false;
        bool isEscaped = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];

            if (inString)
            {
                if (isEscaped)
                {
                    isEscaped = false;
                    continue;
                }
                if (c == '\\')
                {
                    isEscaped = true;
                    continue;
                }
                if (c == '"')
                {
                    inString = false;
                }
                continue;
            }

            if (c == '"')
            {
                inString = true;
                continue;
            }

            if (c == '{' || c == '[')
            {
                stack.Push(c);
            }
            else if (c == '}')
            {
                if (stack.Count > 0 && stack.Peek() == '{')
                {
                    stack.Pop();
                }
            }
            else if (c == ']')
            {
                if (stack.Count > 0 && stack.Peek() == '[')
                {
                    stack.Pop();
                }
            }
        }

        if (stack.Count == 0 && !inString)
        {
            return text;
        }

        closedUnterminatedString = inString;
        var sb = new StringBuilder(text);
        if (inString)
        {
            // A cut inside an escape would escape the closing quote: drop the unfinished escape first.
            if (isEscaped)
            {
                sb.Length--;
            }
            else
            {
                TrimUnfinishedUnicodeEscape(sb);
            }
            sb.Append('"');
        }

        while (stack.Count > 0)
        {
            char open = stack.Pop();
            if (open == '{')
            {
                sb.Append('}');
                closedBraces++;
            }
            else
            {
                sb.Append(']');
                closedBrackets++;
            }
        }

        return sb.ToString();
    }

    /// <summary>Drops a trailing <c>\u</c> escape cut before its four hex digits (an odd run of backslashes before the u).</summary>
    private static void TrimUnfinishedUnicodeEscape(StringBuilder sb)
    {
        int end = sb.Length;
        int hexDigits = 0;
        while (hexDigits < 4 && end - hexDigits - 1 >= 0 && Uri.IsHexDigit(sb[end - hexDigits - 1]))
        {
            hexDigits++;
        }

        for (int digits = Math.Min(hexDigits, 3); digits >= 0; digits--)
        {
            int u = end - digits - 1;
            if (u < 1 || sb[u] != 'u') continue;

            int backslashes = 0;
            while (u - backslashes - 1 >= 0 && sb[u - backslashes - 1] == '\\') backslashes++;
            if (backslashes % 2 == 1)
            {
                sb.Length = u - 1;
                return;
            }
        }
    }
}
