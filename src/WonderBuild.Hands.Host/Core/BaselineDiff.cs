using System;
using System.Collections.Generic;
using System.Text;

namespace WonderBuild.Hands.Host.Core;

/// <summary>A position in the live text, in editor coordinates.</summary>
public readonly record struct LivePosition(int Line, int Character);

/// <summary>
/// Compares the change baseline (the file text a change was generated from, kept by the Brain) with the live editor
/// text, to tell whether the lines a change replaces still hold what the model saw, and to compute the baseline for the
/// file's next change (core/baselineDiff.ts). Lines match exactly after normalizing line endings and the BOM.
/// </summary>
public static class BaselineDiff
{
    /// <summary>Above this many cells a changed stretch is not diffed but treated as changed: slower files fail safe.</summary>
    public const long MaxDiffCells = 4_000_000;

    /// <summary>LF line endings, no UTF-8 BOM.</summary>
    public static string NormalizeText(string text)
    {
        string withoutBom = text.Length > 0 && text[0] == '\uFEFF' ? text.Substring(1) : text;
        if (withoutBom.IndexOf('\r') < 0) return withoutBom;
        return withoutBom.Replace("\r\n", "\n").Replace('\r', '\n');
    }

    /// <summary>Pairs of (baseline line, live line) with equal text, in order (longest common subsequence).</summary>
    internal static List<(int Base, int Live)> MatchLines(string[] baseLines, string[] live)
    {
        var head = new List<(int, int)>();
        int prefix = 0;
        while (prefix < baseLines.Length && prefix < live.Length && baseLines[prefix] == live[prefix])
        {
            head.Add((prefix, prefix));
            prefix++;
        }
        var tail = new List<(int, int)>();
        int suffix = 0;
        while (suffix < baseLines.Length - prefix && suffix < live.Length - prefix
            && baseLines[baseLines.Length - 1 - suffix] == live[live.Length - 1 - suffix])
        {
            tail.Add((baseLines.Length - 1 - suffix, live.Length - 1 - suffix));
            suffix++;
        }
        tail.Reverse();

        int n = baseLines.Length - prefix - suffix;
        int m = live.Length - prefix - suffix;
        if (n == 0 || m == 0 || (long)(n + 1) * (m + 1) > MaxDiffCells)
        {
            head.AddRange(tail);
            return head;
        }

        // lcs[i][j]: LCS length of base[prefix+i..] and live[prefix+j..]
        int width = m + 1;
        var lcs = new uint[(n + 1) * width];
        for (int i = n - 1; i >= 0; i--)
        {
            for (int j = m - 1; j >= 0; j--)
            {
                lcs[i * width + j] = baseLines[prefix + i] == live[prefix + j]
                    ? lcs[(i + 1) * width + j + 1] + 1
                    : Math.Max(lcs[(i + 1) * width + j], lcs[i * width + j + 1]);
            }
        }
        int a = 0, b = 0;
        while (a < n && b < m)
        {
            if (baseLines[prefix + a] == live[prefix + b])
            {
                head.Add((prefix + a, prefix + b));
                a++;
                b++;
            }
            else if (lcs[(a + 1) * width + b] >= lcs[a * width + b + 1])
            {
                a++;
            }
            else
            {
                b++;
            }
        }
        head.AddRange(tail);
        return head;
    }
}

/// <summary>A baseline and the live text, their lines matched (see <see cref="BaselineDiff"/>).</summary>
public sealed class BaselineComparison
{
    private readonly string[] _liveLines;
    private readonly string[] _baseLines;
    private readonly bool _ignoreIndentation;

    /// <summary>The aligned baseline line each live line is, or -1 when the line is new or edited since the baseline.</summary>
    private readonly int[] _liveToBase;

    /// <param name="ignoreIndentation">
    /// A line that differs only in its leading whitespace counts as unchanged (an editor that re-indents a neighbouring line
    /// on paste has not edited it), for the conflict check and for the next change's baseline alike. Lines are still
    /// matched exactly first; see <see cref="PairReindentedLines"/>.
    /// </param>
    public BaselineComparison(string baselineText, string liveText, bool ignoreIndentation = false)
    {
        _baseLines = BaselineDiff.NormalizeText(baselineText).Split('\n');
        _liveLines = BaselineDiff.NormalizeText(liveText).Split('\n');
        _ignoreIndentation = ignoreIndentation;
        _liveToBase = new int[_liveLines.Length];
        Array.Fill(_liveToBase, -1);
        foreach (var (baseLine, liveLine) in BaselineDiff.MatchLines(_baseLines, _liveLines))
        {
            _liveToBase[liveLine] = baseLine;
        }
        if (ignoreIndentation) PairReindentedLines();
    }

    /// <summary>
    /// Pairs the live lines the exact match left unpaired with a baseline line that differs only in its indentation, where
    /// that line lies between the baseline lines of the paired neighbours. Only a re-indented line is paired this way: the
    /// exact match keeps deciding how everything else lines up ("{", "}" and blank lines would match too freely without
    /// their indentation and move the edits elsewhere).
    /// </summary>
    private void PairReindentedLines()
    {
        int line = 0;
        while (line < _liveLines.Length)
        {
            if (_liveToBase[line] >= 0) { line++; continue; }
            int start = line;
            while (line < _liveLines.Length && _liveToBase[line] < 0) line++;
            // Live lines [start, line) are unpaired; the baseline lines between their neighbours' pairs are free.
            int baseFrom = start > 0 ? _liveToBase[start - 1] + 1 : 0;
            int baseTo = line < _liveLines.Length ? _liveToBase[line] : _baseLines.Length;
            if (baseTo <= baseFrom) continue;
            var baseKeys = new string[baseTo - baseFrom];
            for (int b = baseFrom; b < baseTo; b++) baseKeys[b - baseFrom] = _baseLines[b].TrimStart();
            var liveKeys = new string[line - start];
            for (int l = start; l < line; l++) liveKeys[l - start] = _liveLines[l].TrimStart();
            foreach (var (b, l) in BaselineDiff.MatchLines(baseKeys, liveKeys))
            {
                _liveToBase[start + l] = baseFrom + b;
            }
        }
    }

    /// <summary>True when every live line from startLine to endLine is unchanged and they are still adjacent in the baseline.</summary>
    public bool IsRangeUnchanged(int startLine, int endLine)
    {
        int last = Math.Min(endLine, _liveLines.Length - 1);
        for (int line = Math.Max(0, startLine); line <= last; line++)
        {
            int b = _liveToBase[line];
            if (b < 0) return false;
            // Below line 0 the core reads undefined, which no line follows.
            if (line > startLine && (line == 0 || b != _liveToBase[line - 1] + 1)) return false;
        }
        return true;
    }

    /// <summary>The live lines from startLine to endLine that differ from the baseline, 1-based for messages.</summary>
    public List<int> ChangedLines(int startLine, int endLine)
    {
        var changed = new List<int>();
        int last = Math.Min(endLine, _liveLines.Length - 1);
        for (int line = Math.Max(0, startLine); line <= last; line++)
        {
            if (_liveToBase[line] < 0) changed.Add(line + 1);
        }
        return changed;
    }

    /// <summary>
    /// The baseline with the edit applied: the live range [start, end) is mapped onto the baseline and replaced. Unchanged
    /// lines map exactly; a position on an edited line maps to where that edited stretch starts in the baseline.
    /// </summary>
    public string ApplyEdit(LivePosition start, LivePosition end, string replacement)
    {
        string baseText = string.Join('\n', _baseLines);
        int from = ToBaseOffset(start);
        int to = Math.Max(from, ToBaseOffset(end));
        return new StringBuilder(baseText.Length + replacement.Length)
            .Append(baseText, 0, Math.Min(from, baseText.Length))
            .Append(BaselineDiff.NormalizeText(replacement))
            .Append(baseText, Math.Min(to, baseText.Length), baseText.Length - Math.Min(to, baseText.Length))
            .ToString();
    }

    private int ToBaseOffset(LivePosition pos)
    {
        if (pos.Line >= _liveLines.Length) return BaseOffsetOfLine(_baseLines.Length);
        int mapped = pos.Line >= 0 ? _liveToBase[pos.Line] : -1;
        if (mapped >= 0)
        {
            // Clamped to the line: a negative character is its start, not an offset into the line above.
            return BaseOffsetOfLine(mapped) + Math.Clamp(BaseCharacter(pos, mapped), 0, _baseLines[mapped].Length);
        }
        int previous = pos.Line - 1;
        while (previous >= 0 && _liveToBase[previous] < 0) previous--;
        return BaseOffsetOfLine(previous >= 0 ? _liveToBase[previous] + 1 : 0);
    }

    /// <summary>
    /// The column in the baseline line of a live column. Lines matched ignoring indentation may be indented differently
    /// (tabs for spaces): past the indentation a column keeps its place in the text; inside it, column 0 stays 0 and any
    /// other goes to the end of the baseline's indentation.
    /// </summary>
    private int BaseCharacter(LivePosition pos, int baseLine)
    {
        if (!_ignoreIndentation) return pos.Character;
        string live = _liveLines[pos.Line], baseText = _baseLines[baseLine];
        int liveIndent = live.Length - live.TrimStart().Length;
        int baseIndent = baseText.Length - baseText.TrimStart().Length;
        if (liveIndent == baseIndent) return pos.Character;
        // Column 0 first: a line that lost all its indentation has liveIndent 0, and 0 is also "past the indentation".
        if (pos.Character <= 0) return 0;
        if (pos.Character >= liveIndent) return pos.Character - liveIndent + baseIndent;
        return baseIndent;
    }

    private int BaseOffsetOfLine(int line)
    {
        int offset = 0;
        int last = Math.Min(line, _baseLines.Length);
        for (int i = 0; i < last; i++) offset += _baseLines[i].Length + 1;
        return line >= _baseLines.Length ? Math.Max(0, offset - 1) : offset;
    }
}
