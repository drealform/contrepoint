using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace WonderBuild.Hands.Host.Core;

/// <summary>
/// JavaScript's string semantics where they differ from .NET's, for the ports of the TypeScript core: its whitespace
/// (<c>\s</c>, <c>trim()</c>: U+FEFF is one, U+0085 is not), its word characters (<c>\w</c>, <c>\b</c>: ASCII only),
/// its <c>.</c> (no line terminator: \n, \r, U+2028, U+2029), its <c>$</c> without the m flag, and its full case mapping
/// (<c>toUpperCase</c> turns U+00DF into "SS", <c>toLowerCase</c> turns U+0130 into "i" + U+0307 and a final capital
/// sigma into U+03C2). Regex fragments here are .NET syntax for non-Unicode JavaScript patterns.
/// </summary>
internal static class JsText
{
    /// <summary>JavaScript's <c>\s</c> as a .NET class body.</summary>
    public const string SpaceClass = @"\t\n\v\f\r \u00A0\u1680\u2000-\u200A\u2028\u2029\u202F\u205F\u3000\uFEFF";

    /// <summary>JavaScript's <c>\s</c>.</summary>
    public const string Space = "[" + SpaceClass + "]";

    /// <summary>JavaScript's <c>\w</c> (no <c>u</c> flag): ASCII letters, digits and '_'.</summary>
    public const string Word = "[A-Za-z0-9_]";

    /// <summary>JavaScript's <c>\b</c>: a boundary between an ASCII word character and anything else.</summary>
    public const string Boundary = "(?:(?<=[A-Za-z0-9_])(?![A-Za-z0-9_])|(?<![A-Za-z0-9_])(?=[A-Za-z0-9_]))";

    /// <summary>JavaScript's <c>.</c>: any character but a line terminator.</summary>
    public const string Dot = @"[^\n\r\u2028\u2029]";

    /// <summary>JavaScript's <c>$</c> without the m flag: the end of the input only (.NET's <c>$</c> also matches before a final "\n").</summary>
    public const string End = @"\z";

    /// <summary>The longest one search of a pattern built at run time may take; a slower search is taken as no match (see <see cref="IsMatch"/>).</summary>
    public static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(1);

    /// <summary>A pattern built at run time (from names, anchors, indentation), culture-invariant and limited to <see cref="MatchTimeout"/> per search.</summary>
    public static Regex Pattern(string pattern) => new(pattern, RegexOptions.CultureInvariant, MatchTimeout);

    /// <summary><paramref name="regex"/>.IsMatch(<paramref name="input"/>); a search that times out is no match, logged under <paramref name="scope"/>.</summary>
    public static bool IsMatch(Regex regex, string input, string scope)
    {
        try
        {
            return regex.IsMatch(input);
        }
        catch (RegexMatchTimeoutException)
        {
            LogTimeout(regex, input, scope);
            return false;
        }
    }

    /// <summary>Logs a search that took longer than its pattern's timeout (it is then taken as no match).</summary>
    public static void LogTimeout(Regex regex, string input, string scope) =>
        Logger.Warn(scope, $"A search took longer than {regex.MatchTimeout.TotalMilliseconds:0} ms on {input.Length} characters and is taken as no match: /{regex}/");

    /// <summary>
    /// text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&amp;'): the escape the core uses to put text in a pattern. Every escape
    /// it makes means the same character in .NET, and what it leaves alone is literal in both.
    /// </summary>
    public static string Escape(string text)
    {
        var b = new StringBuilder(text.Length + 8);
        foreach (char c in text)
        {
            if (c is '.' or '*' or '+' or '?' or '^' or '$' or '{' or '}' or '(' or ')' or '|' or '[' or ']' or '\\') b.Append('\\');
            b.Append(c);
        }
        return b.ToString();
    }

    /// <summary>Whether JavaScript's <c>\s</c> and <c>trim()</c> take the character as whitespace (WhiteSpace and LineTerminator).</summary>
    public static bool IsSpace(char c) =>
        c is '\t' or '\n' or '\v' or '\f' or '\r' or ' ' or '\u00A0' or '\u1680' or '\u2028' or '\u2029' or '\u202F' or '\u205F' or '\u3000' or '\uFEFF'
        || c is >= '\u2000' and <= '\u200A';

    /// <summary>A JavaScript line terminator (what <c>.</c> does not match).</summary>
    public static bool IsLineTerminator(char c) => c is '\n' or '\r' or '\u2028' or '\u2029';

    /// <summary>String.prototype.trim.</summary>
    public static string Trim(string s)
    {
        int start = 0, end = s.Length;
        while (start < end && IsSpace(s[start])) start++;
        while (end > start && IsSpace(s[end - 1])) end--;
        return start == 0 && end == s.Length ? s : s.Substring(start, end - start);
    }

    /// <summary>String.prototype.trimStart.</summary>
    public static string TrimStart(string s)
    {
        int start = 0;
        while (start < s.Length && IsSpace(s[start])) start++;
        return start == 0 ? s : s.Substring(start);
    }

    /// <summary>String.prototype.trimEnd.</summary>
    public static string TrimEnd(string s)
    {
        int end = s.Length;
        while (end > 0 && IsSpace(s[end - 1])) end--;
        return end == s.Length ? s : s.Substring(0, end);
    }

    /// <summary>Whether the string is empty once trimmed.</summary>
    public static bool IsBlank(string s)
    {
        foreach (char c in s)
        {
            if (!IsSpace(c)) return false;
        }
        return true;
    }

    /// <summary>The string without any JavaScript whitespace (<c>s.replace(/\s+/g, '')</c>).</summary>
    public static string RemoveSpaces(string s)
    {
        var b = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (!IsSpace(c)) b.Append(c);
        }
        return b.ToString();
    }

    /// <summary><c>s.replace(/\s+/g, ' ')</c>.</summary>
    public static string CollapseSpaces(string s)
    {
        int i = 0;
        while (i < s.Length && !IsSpace(s[i])) i++;
        if (i == s.Length) return s;
        var builder = new StringBuilder(s.Length);
        builder.Append(s, 0, i);
        while (i < s.Length)
        {
            if (IsSpace(s[i]))
            {
                builder.Append(' ');
                while (i < s.Length && IsSpace(s[i])) i++;
                continue;
            }
            builder.Append(s[i++]);
        }
        return builder.ToString();
    }

    /// <summary>
    /// <c>s.replace(/&lt;head&gt;.*$/, '')</c> for a literal <paramref name="head"/>: cut from the first occurrence
    /// that no line terminator follows (JavaScript's <c>.</c> stops at one and <c>$</c> is the end of the text).
    /// </summary>
    public static string CutFromLastLine(string s, string head)
    {
        int lastTerminator = -1;
        for (int i = s.Length - 1; i >= 0; i--)
        {
            if (IsLineTerminator(s[i]))
            {
                lastTerminator = i;
                break;
            }
        }
        int at = s.IndexOf(head, lastTerminator + 1, StringComparison.Ordinal);
        return at < 0 ? s : s.Substring(0, at);
    }

    /// <summary>
    /// <c>text.split(/\r?\n/)</c>: lines end at '\n', a '\r' just before it goes with it; a lone '\r' stays in its line.
    /// </summary>
    public static string[] SplitLines(string text)
    {
        var lines = new List<string>();
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '\n') continue;
            int end = i > start && text[i - 1] == '\r' ? i - 1 : i;
            lines.Add(text.Substring(start, end - start));
            start = i + 1;
        }
        lines.Add(text.Substring(start));
        return lines.ToArray();
    }

    /// <summary>
    /// String.prototype.toLowerCase: .NET's simple mapping (surrogate pairs included, which a per-character mapping
    /// would miss), plus U+0130 to "i" + U+0307, the final sigma (read by code point) and the Unicode 16 pairs.
    /// </summary>
    public static string ToLower(string s)
    {
        string lower = s.ToLowerInvariant();
        bool special = false;
        foreach (char c in s)
        {
            if (c is '\u0130' or '\u03A3' || NewerLower.ContainsKey(c))
            {
                special = true;
                break;
            }
        }
        if (!special) return lower;
        var builder = new StringBuilder(s.Length + 1);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\u0130') builder.Append("i\u0307");
            else if (c == '\u03A3') builder.Append(IsFinalSigma(s, i) ? '\u03C2' : '\u03C3');
            else if (NewerLower.TryGetValue(c, out char newer)) builder.Append(newer);
            else builder.Append(lower[i]);
        }
        return builder.ToString();
    }

    /// <summary>String.prototype.toUpperCase of one character: its full mapping (U+00DF to "SS"), else its simple one.</summary>
    public static string ToUpper(char c) =>
        MultiUpper.TryGetValue(c, out string? upper) ? upper : SimpleUpper(c).ToString();

    /// <summary>
    /// The character a JavaScript regular expression with the <c>i</c> flag (no <c>u</c>) compares (Canonicalize): its
    /// upper case, unless that is several characters, or ASCII for a character that is not.
    /// </summary>
    public static char Canonicalize(char c)
    {
        if (c < 0x80) return c is >= 'a' and <= 'z' ? (char)(c - 32) : c;
        if (MultiUpper.ContainsKey(c)) return c;
        char upper = SimpleUpper(c);
        return upper < 0x80 ? c : upper;
    }

    /// <summary>
    /// The simple upper case as JavaScript has it: .NET's invariant one, plus the dotless i (which .NET's invariant casing
    /// leaves) and the pairs .NET's tables do not have yet.
    /// </summary>
    private static char SimpleUpper(char c) =>
        c == '\u0131' ? 'I' : NewerUpper.TryGetValue(c, out char newer) ? newer : char.ToUpperInvariant(c);

    /// <summary>Case pairs of Unicode 16 that JavaScript maps and .NET's casing does not: lower case to upper case.</summary>
    private static readonly Dictionary<char, char> NewerUpper = new()
    {
        ['\u019B'] = '\uA7DC',
        ['\u0264'] = '\uA7CB',
        ['\u1C8A'] = '\u1C89',
        ['\uA7CD'] = '\uA7CC',
        ['\uA7CF'] = '\uA7CE',
        ['\uA7D3'] = '\uA7D2',
        ['\uA7D5'] = '\uA7D4',
        ['\uA7DB'] = '\uA7DA',
    };

    private static readonly Dictionary<char, char> NewerLower = NewerUpper.ToDictionary(p => p.Value, p => p.Key);

    /// <summary>
    /// The final sigma condition (Unicode's Final_Sigma): a cased letter before it and none after it, case-ignorable
    /// characters skipped on both sides. Read by code point: a cased letter outside the BMP counts.
    /// </summary>
    private static bool IsFinalSigma(string s, int at)
    {
        int before = at;
        int codePoint = -1;
        while (before > 0)
        {
            before--;
            if (char.IsLowSurrogate(s[before]) && before > 0 && char.IsHighSurrogate(s[before - 1])) before--;
            codePoint = CodePointAt(s, before);
            if (!IsCaseIgnorable(codePoint)) break;
            codePoint = -1;
        }
        if (codePoint < 0 || !IsCased(codePoint)) return false;

        int after = at + 1;
        while (after < s.Length)
        {
            int next = CodePointAt(s, after);
            if (!IsCaseIgnorable(next)) return !IsCased(next);
            after += next > 0xFFFF ? 2 : 1;
        }
        return true;
    }

    /// <summary>The code point at the index: a surrogate pair's, else the character's own.</summary>
    private static int CodePointAt(string s, int index) =>
        char.IsHighSurrogate(s[index]) && index + 1 < s.Length && char.IsLowSurrogate(s[index + 1]) ? char.ConvertToUtf32(s[index], s[index + 1]) : s[index];

    private static bool IsCased(int codePoint)
    {
        switch (CharUnicodeInfo.GetUnicodeCategory(codePoint))
        {
            case UnicodeCategory.UppercaseLetter:
            case UnicodeCategory.LowercaseLetter:
            case UnicodeCategory.TitlecaseLetter:
                return true;
        }
        if (codePoint > 0xFFFF) return codePoint is >= 0x1F130 and <= 0x1F149 or >= 0x1F150 and <= 0x1F169 or >= 0x1F170 and <= 0x1F189;
        char c = (char)codePoint;
        // Other_Lowercase and Other_Uppercase (Unicode's Cased property beyond the cased letter categories).
        return c is '\u00AA' or '\u00BA' or '\u0345' or '\u037A' or '\u1D78' or '\u2071' or '\u207F' or '\uA770'
            || c is >= '\u02B0' and <= '\u02B8' || c is >= '\u02C0' and <= '\u02C1' || c is >= '\u02E0' and <= '\u02E4'
            || c is >= '\u1D2C' and <= '\u1D6A' || c is >= '\u1D9B' and <= '\u1DBF' || c is >= '\u2090' and <= '\u209C'
            || c is >= '\u2160' and <= '\u217F' || c is >= '\u24B6' and <= '\u24E9' || c is >= '\u2C7C' and <= '\u2C7D'
            || c is >= '\uA69C' and <= '\uA69D' || c is >= '\uA7F8' and <= '\uA7F9' || c is >= '\uAB5C' and <= '\uAB5F';
    }

    private static bool IsCaseIgnorable(int codePoint)
    {
        switch (CharUnicodeInfo.GetUnicodeCategory(codePoint))
        {
            case UnicodeCategory.NonSpacingMark:
            case UnicodeCategory.EnclosingMark:
            case UnicodeCategory.Format:
            case UnicodeCategory.ModifierLetter:
            case UnicodeCategory.ModifierSymbol:
                return true;
        }
        // Word_Break MidLetter, MidNumLet and Single_Quote.
        return codePoint is '\'' or '.' or ':' or '\u00B7' or '\u0387' or '\u05F4' or '\u2018' or '\u2019' or '\u2024' or '\u2027'
            or '\uFE13' or '\uFE52' or '\uFE55' or '\uFF07' or '\uFF0E' or '\uFF1A';
    }

    /// <summary>The characters whose upper case is several characters (SpecialCasing.txt, unconditional).</summary>
    private static readonly Dictionary<char, string> MultiUpper = BuildMultiUpper();

    private static Dictionary<char, string> BuildMultiUpper()
    {
        var map = new Dictionary<char, string>
        {
            ['\u00DF'] = "SS",
            ['\u0149'] = "\u02BCN",
            ['\u01F0'] = "J\u030C",
            ['\u0390'] = "\u0399\u0308\u0301",
            ['\u03B0'] = "\u03A5\u0308\u0301",
            ['\u0587'] = "\u0535\u0552",
            ['\u1E96'] = "H\u0331",
            ['\u1E97'] = "T\u0308",
            ['\u1E98'] = "W\u030A",
            ['\u1E99'] = "Y\u030A",
            ['\u1E9A'] = "A\u02BE",
            ['\u1F50'] = "\u03A5\u0313",
            ['\u1F52'] = "\u03A5\u0313\u0300",
            ['\u1F54'] = "\u03A5\u0313\u0301",
            ['\u1F56'] = "\u03A5\u0313\u0342",
            ['\u1FB2'] = "\u1FBA\u0399",
            ['\u1FB3'] = "\u0391\u0399",
            ['\u1FB4'] = "\u0386\u0399",
            ['\u1FB6'] = "\u0391\u0342",
            ['\u1FB7'] = "\u0391\u0342\u0399",
            ['\u1FBC'] = "\u0391\u0399",
            ['\u1FC2'] = "\u1FCA\u0399",
            ['\u1FC3'] = "\u0397\u0399",
            ['\u1FC4'] = "\u0389\u0399",
            ['\u1FC6'] = "\u0397\u0342",
            ['\u1FC7'] = "\u0397\u0342\u0399",
            ['\u1FCC'] = "\u0397\u0399",
            ['\u1FD2'] = "\u0399\u0308\u0300",
            ['\u1FD3'] = "\u0399\u0308\u0301",
            ['\u1FD6'] = "\u0399\u0342",
            ['\u1FD7'] = "\u0399\u0308\u0342",
            ['\u1FE2'] = "\u03A5\u0308\u0300",
            ['\u1FE3'] = "\u03A5\u0308\u0301",
            ['\u1FE4'] = "\u03A1\u0313",
            ['\u1FE6'] = "\u03A5\u0342",
            ['\u1FE7'] = "\u03A5\u0308\u0342",
            ['\u1FF2'] = "\u1FFA\u0399",
            ['\u1FF3'] = "\u03A9\u0399",
            ['\u1FF4'] = "\u038F\u0399",
            ['\u1FF6'] = "\u03A9\u0342",
            ['\u1FF7'] = "\u03A9\u0342\u0399",
            ['\u1FFC'] = "\u03A9\u0399",
            ['\uFB00'] = "FF",
            ['\uFB01'] = "FI",
            ['\uFB02'] = "FL",
            ['\uFB03'] = "FFI",
            ['\uFB04'] = "FFL",
            ['\uFB05'] = "ST",
            ['\uFB06'] = "ST",
            ['\uFB13'] = "\u0544\u0546",
            ['\uFB14'] = "\u0544\u0535",
            ['\uFB15'] = "\u0544\u053B",
            ['\uFB16'] = "\u054E\u0546",
            ['\uFB17'] = "\u0544\u053D",
        };
        // Greek with ypogegrammeni or prosgegrammeni: the capital without it, then U+0399.
        for (int i = 0; i < 8; i++)
        {
            map[(char)(0x1F80 + i)] = $"{(char)(0x1F08 + i)}\u0399";
            map[(char)(0x1F88 + i)] = $"{(char)(0x1F08 + i)}\u0399";
            map[(char)(0x1F90 + i)] = $"{(char)(0x1F28 + i)}\u0399";
            map[(char)(0x1F98 + i)] = $"{(char)(0x1F28 + i)}\u0399";
            map[(char)(0x1FA0 + i)] = $"{(char)(0x1F68 + i)}\u0399";
            map[(char)(0x1FA8 + i)] = $"{(char)(0x1F68 + i)}\u0399";
        }
        return map;
    }
}
