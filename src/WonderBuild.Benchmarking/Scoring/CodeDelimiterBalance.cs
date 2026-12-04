

namespace WonderBuild.Benchmarking.Scoring;

/// <summary>Lexical check that braces and parentheses balance, skipping comments and C#/JS/TS/Python string literals.</summary>
internal static class CodeDelimiterBalance
{
    internal static bool HasBalancedBraces(string code)
    {
        if (string.IsNullOrEmpty(code)) return true;

        int curly = 0;
        int paren = 0;
        bool inSingle = false;
        bool inDouble = false;
        bool inVerbatimDouble = false;
        // Inside a C# raw string literal (or a Python triple-quoted string): the length of its opening quote run.
        int rawQuoteRun = 0;
        bool inLineComment = false;
        bool inBlockComment = false;
        // Tracks active JS/TS template literal interpolation nesting (`...${ ... }...`).
        var templateExprBraceDepths = new Stack<int>();
        bool inTemplateText = false;

        for (int i = 0; i < code.Length; i++)
        {
            char c = code[i];
            char next = i + 1 < code.Length ? code[i + 1] : '\0';

            if (inLineComment)
            {
                if (c == '\n') inLineComment = false;
                continue;
            }

            if (inBlockComment)
            {
                if (c == '*' && next == '/') { inBlockComment = false; i++; }
                continue;
            }

            if (rawQuoteRun > 0)
            {
                int run = c == '"' ? CountQuoteRun(code, i) : 0;
                if (run >= rawQuoteRun)
                {
                    i += run - 1;
                    rawQuoteRun = 0;
                }
                continue;
            }

            if (inVerbatimDouble)
            {
                if (c == '"' && next == '"') { i++; continue; }
                if (c == '"') inVerbatimDouble = false;
                continue;
            }

            if (inDouble)
            {
                if (c == '\\') { i++; continue; }
                if (c == '"') inDouble = false;
                continue;
            }

            if (inSingle)
            {
                if (c == '\\') { i++; continue; }
                if (c == '\'') inSingle = false;
                continue;
            }

            if (inTemplateText)
            {
                if (c == '\\') { i++; continue; }
                if (c == '`') { inTemplateText = false; continue; }
                if (c == '$' && next == '{')
                {
                    templateExprBraceDepths.Push(curly);
                    curly++;
                    inTemplateText = false;
                    i++;
                }
                continue;
            }

            if (c == '/' && next == '/') { inLineComment = true; i++; continue; }
            if (c == '/' && next == '*') { inBlockComment = true; i++; continue; }
            if (c == '@' && next == '"') { inVerbatimDouble = true; i++; continue; }
            if (c == '@' && next == '$' && i + 2 < code.Length && code[i + 2] == '"') { inVerbatimDouble = true; i += 2; continue; }
            if (c == '"' && CountQuoteRun(code, i) >= 3)
            {
                rawQuoteRun = CountQuoteRun(code, i);
                i += rawQuoteRun - 1;
                continue;
            }
            if (c == '"') { inDouble = true; continue; }
            if (c == '\'') { inSingle = true; continue; }
            if (c == '`') { inTemplateText = true; continue; }

            if (c == '{')
            {
                curly++;
            }
            else if (c == '}')
            {
                curly--;
                if (curly < 0) return false;
                if (templateExprBraceDepths.Count > 0 && curly == templateExprBraceDepths.Peek())
                {
                    templateExprBraceDepths.Pop();
                    inTemplateText = true;
                }
            }
            else if (c == '(') paren++;
            else if (c == ')') { paren--; if (paren < 0) return false; }
        }

        // A string or block comment still open at the end hid the rest of the code from the count.
        return curly == 0 && paren == 0 && !inTemplateText && rawQuoteRun == 0 && templateExprBraceDepths.Count == 0
            && !inDouble && !inSingle && !inVerbatimDouble && !inBlockComment;
    }

    private static int CountQuoteRun(string code, int start)
    {
        int end = start;
        while (end < code.Length && code[end] == '"') end++;
        return end - start;
    }
}
