using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace WonderBuild.Hands.Host.Core;

/// <summary>A glob compiled by <see cref="Glob.CompileGlob"/>.</summary>
public interface ICompiledGlob
{
    /// <summary>Whether the glob matches the whole path.</summary>
    bool Matches(string relativePath);

    /// <summary>Whether the glob matches the path or one of its folders: how an exclude glob ("**/.git") drops a folder's files.</summary>
    bool MatchesPathOrFolder(string relativePath);
}

/// <summary>
/// VS Code-style globs matched in code (core/glob.ts in WonderBuild.Hands), for file lists that do not come from the
/// editor's file search (git's list): <c>**</c> any number of folders, <c>*</c> and <c>?</c> within one path segment,
/// <c>{a,b}</c> alternatives (nested too), <c>[abc]</c> and <c>[!abc]</c> character classes. Paths are
/// workspace-relative with '/' separators. Case is ignored on Windows and macOS, whose file systems ignore it.
/// <para>
/// The core builds a JavaScript regular expression (<see cref="GlobToRegExpSource"/>); this port builds the .NET one
/// that matches the same paths: JavaScript's <c>.</c> (no line terminator), and, ignoring case, its <c>i</c> flag
/// (both sides compared by <see cref="JsText.Canonicalize"/>: no Kelvin sign for k, no long s for s, no dotless i for I).
/// </para>
/// </summary>
public static class Glob
{
    private static readonly ConcurrentDictionary<string, ICompiledGlob> Compiled = new(StringComparer.Ordinal);

    private static bool DefaultIgnoreCase => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();

    /// <summary>The glob compiled (cached); case is ignored on Windows and macOS unless <paramref name="ignoreCase"/> says.</summary>
    public static ICompiledGlob CompileGlob(string glob, bool? ignoreCase = null)
    {
        bool ignore = ignoreCase ?? DefaultIgnoreCase;
        string key = $"{(ignore ? 'i' : 's')}:{glob}";
        return Compiled.GetOrAdd(key, _ =>
        {
            string source = new Translator(glob.Replace('\\', '/'), Target.DotNet, ignore).Translate();
            return new CompiledGlob(glob, new Regex("^" + source + @"\z", RegexOptions.CultureInvariant, MatchTimeout), ignore);
        });
    }

    /// <summary>A glob comes from settings or the model: a pattern that backtracks without end is cut off here and matches nothing.</summary>
    internal static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(1);

    /// <summary>The glob as a JavaScript regular expression body (without anchors), as the core builds it.</summary>
    public static string GlobToRegExpSource(string glob) => new Translator(glob, Target.JavaScript, ignoreCase: false).Translate();

    /// <summary>The text as a glob that matches it literally: a file name searched for by name ("[slug].tsx", "a{1}.cs").</summary>
    public static string EscapeGlob(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c is '[' or '*' or '?' or '{' or '}') builder.Append('[').Append(c).Append(']');
            else builder.Append(c);
        }
        return builder.ToString();
    }

    private sealed class CompiledGlob : ICompiledGlob
    {
        private readonly string _glob;
        private readonly Regex _regex;
        private readonly bool _ignoreCase;

        public CompiledGlob(string glob, Regex regex, bool ignoreCase)
        {
            _glob = glob;
            _regex = regex;
            _ignoreCase = ignoreCase;
        }

        public bool Matches(string relativePath) => IsMatch(Canonical(relativePath));

        public bool MatchesPathOrFolder(string relativePath)
        {
            string path = Canonical(relativePath);
            if (IsMatch(path)) return true;
            for (int slash = path.IndexOf('/'); slash > 0; slash = path.IndexOf('/', slash + 1))
            {
                if (IsMatch(path.AsSpan(0, slash))) return true;
            }
            return false;
        }

        /// <summary>A match that runs out of time is no match, and is logged.</summary>
        private bool IsMatch(ReadOnlySpan<char> path)
        {
            try
            {
                return _regex.IsMatch(path);
            }
            catch (RegexMatchTimeoutException)
            {
                Logger.Warn("glob", $"Matching '{path.ToString()}' against the glob '{_glob}' took over {MatchTimeout.TotalSeconds:0} s; taken as no match.");
                return false;
            }
        }

        private string Canonical(string path)
        {
            if (!_ignoreCase) return path;
            return string.Create(path.Length, path, static (span, source) =>
            {
                for (int i = 0; i < source.Length; i++) span[i] = JsText.Canonicalize(source[i]);
            });
        }
    }

    private enum Target { JavaScript, DotNet }

    /// <summary>
    /// globToRegExpSource: one pass over the glob. For <see cref="Target.JavaScript"/> it writes the core's source text;
    /// for <see cref="Target.DotNet"/> the .NET pattern that matches what that source matches in JavaScript.
    /// </summary>
    private sealed class Translator
    {
        private const string JsDotRun = @"[^\n\r\u2028\u2029]*";
        private readonly string _glob;
        private readonly Target _target;
        private readonly bool _ignoreCase;
        private int _i;

        public Translator(string glob, Target target, bool ignoreCase)
        {
            _glob = glob;
            _target = target;
            _ignoreCase = ignoreCase;
        }

        private char? At(int index) => index < _glob.Length ? _glob[index] : null;

        public string Translate()
        {
            // Outside braces a sequence runs to the end of the glob: a '}' or ',' there is literal.
            return Sequence(inBraces: false);
        }

        private string Sequence(bool inBraces)
        {
            var output = new StringBuilder();
            while (_i < _glob.Length)
            {
                char c = _glob[_i];
                if (inBraces && (c == ',' || c == '}')) break;
                if (c == '*')
                {
                    int stars = 0;
                    while (At(_i) == '*')
                    {
                        stars++;
                        _i++;
                    }
                    if (stars == 1)
                    {
                        output.Append("[^/]*");
                        continue;
                    }
                    bool atSegmentStart = output.Length == 0 || output[^1] == '/';
                    if (atSegmentStart && At(_i) == '/')
                    {
                        _i++;
                        output.Append(_target == Target.JavaScript ? "(?:.*/)?" : $"(?:{JsDotRun}/)?"); // "**/": no folder or any number of them
                    }
                    else
                    {
                        output.Append(_target == Target.JavaScript ? ".*" : JsDotRun);
                    }
                }
                else if (c == '?')
                {
                    output.Append("[^/]");
                    _i++;
                }
                else if (c == '{')
                {
                    _i++;
                    var alternatives = new List<string>();
                    while (true)
                    {
                        alternatives.Add(Sequence(inBraces: true));
                        if (At(_i) == ',')
                        {
                            _i++;
                            continue;
                        }
                        if (At(_i) == '}') _i++; // an unclosed '{' ends with the glob
                        break;
                    }
                    output.Append("(?:").Append(string.Join("|", alternatives)).Append(')');
                }
                else if (c == '[')
                {
                    string? found = CharacterClass(_i, out int end);
                    if (found == null)
                    {
                        output.Append(_target == Target.JavaScript ? "\\[" : Literal('[')); // no class here: a plain '[', as in "[my-id].tsx"
                        _i++;
                    }
                    else
                    {
                        output.Append(found);
                        _i = end;
                    }
                }
                else
                {
                    if (_target == Target.JavaScript)
                    {
                        if (c is '.' or '+' or '^' or '$' or '(' or ')' or '|' or '\\' or ']' or '}') output.Append('\\');
                        output.Append(c);
                    }
                    else
                    {
                        output.Append(Literal(c));
                    }
                    _i++;
                }
            }
            return output.ToString();
        }

        /// <summary>A character matched literally in the .NET pattern ('/' kept as it is: <c>**/</c> looks for it).</summary>
        private string Literal(char c)
        {
            char canonical = _ignoreCase ? JsText.Canonicalize(c) : c;
            return canonical == '/' ? "/" : Escape(canonical);
        }

        private static string Escape(char c) => "\\u" + ((int)c).ToString("X4", CultureInfo.InvariantCulture);

        /// <summary>
        /// The character class opening at <paramref name="open"/>, or null when there is none: no closing ']', or a range
        /// a regular expression refuses ("[my-id]", whose y-i runs backwards). A ']' right after '[' or '[!' belongs to
        /// the class, as in other globs. A negated class never matches '/', which only '**' crosses.
        /// </summary>
        private string? CharacterClass(int open, out int end)
        {
            end = 0;
            int start = open + 1;
            bool negated = At(start) is '!' or '^';
            if (negated) start++;
            int close = _glob.IndexOf(']', At(start) == ']' ? start + 1 : start);
            if (close < 0) return null;

            string raw = _glob.Substring(start, close - start);
            var body = new StringBuilder();
            foreach (char c in raw)
            {
                if (c is '\\' or ']' or '^' or '[') body.Append('\\');
                body.Append(c);
            }
            // After the added '/', a leading '-' would start a range from '/' ("[!-z]" is "not '-' or 'z'"): escaped.
            if (negated && body.Length > 0 && body[0] == '-') body.Insert(0, '\\');
            string jsSource = $"[{(negated ? "^/" : "")}{body}]";

            // The class as JavaScript reads it: its members, or null when a range runs backwards (new RegExp throws).
            var ranges = ParseClass((negated ? "/" : "") + body);
            if (ranges == null) return null;

            end = close + 1;
            return _target == Target.JavaScript ? jsSource : DotNetClass(ranges, negated);
        }

        /// <summary>The ranges of a JavaScript class body (no 'u' flag; its only escapes here are \x for a character x).</summary>
        private static List<(char Low, char High)>? ParseClass(string body)
        {
            var ranges = new List<(char, char)>();
            int i = 0;
            char Atom()
            {
                if (body[i] == '\\' && i + 1 < body.Length)
                {
                    i += 2;
                    return body[i - 1];
                }
                return body[i++];
            }
            while (i < body.Length)
            {
                char low = Atom();
                if (i + 1 < body.Length && body[i] == '-')
                {
                    i++;
                    char high = Atom();
                    if (low > high) return null;
                    ranges.Add((low, high));
                }
                else
                {
                    ranges.Add((low, low));
                }
            }
            return ranges;
        }

        /// <summary>The class in .NET syntax; ignoring case, its members canonicalized as the input is.</summary>
        private string DotNetClass(List<(char Low, char High)> ranges, bool negated)
        {
            var members = new List<(int Low, int High)>();
            if (!_ignoreCase)
            {
                foreach (var (low, high) in ranges) members.Add((low, high));
            }
            else
            {
                var set = new SortedSet<int>();
                foreach (var (low, high) in ranges)
                {
                    for (int c = low; c <= high; c++) set.Add(JsText.Canonicalize((char)c));
                }
                foreach (int c in set)
                {
                    if (members.Count > 0 && members[^1].High == c - 1) members[^1] = (members[^1].Low, c);
                    else members.Add((c, c));
                }
            }
            var builder = new StringBuilder(negated ? "[^" : "[");
            foreach (var (low, high) in members)
            {
                builder.Append(Escape((char)low));
                if (high != low) builder.Append('-').Append(Escape((char)high));
            }
            return builder.Append(']').ToString();
        }
    }
}
