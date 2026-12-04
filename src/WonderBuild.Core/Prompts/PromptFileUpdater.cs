using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace WonderBuild.Core.Prompts;

/// <summary>
/// Rewrites one user prompt file line by line: replaces the bodies of the given ids with the shipped text and inserts
/// the added ids before the next id (in shipped order) the file has, else at the end. Every other line, the header and
/// the BOM stay byte-identical; new lines use the file's newline style (CRLF when it has any, else LF).
/// </summary>
internal static class PromptFileUpdater
{
    private static readonly byte[] _bom = [0xEF, 0xBB, 0xBF];
    private static readonly UTF8Encoding _utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public static void Update(
        string path, string shippedPath, IReadOnlySet<string> replaced, IReadOnlySet<string> added, IReadOnlyDictionary<string, string> shipped)
    {
        byte[] bytes = File.ReadAllBytes(path);
        bool hasBom = bytes.AsSpan().StartsWith(_bom);
        string text = _utf8.GetString(bytes, hasBom ? _bom.Length : 0, bytes.Length - (hasBom ? _bom.Length : 0));
        string newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        bool endsWithNewline = text.EndsWith('\n');

        var shippedSeparators = ShippedSeparators(shippedPath);
        var lines = SplitKeepingEnds(text);
        var present = lines.Select(SeparatorId).Where(id => id != null).Select(id => id!).ToHashSet(StringComparer.Ordinal);
        var (before, atEnd) = PlaceAdded(added, shippedSeparators, present);

        var output = new List<string>(lines.Count + 16);
        void AddSection(string id, bool blankAfter)
        {
            EnsureTerminated(output, newline);
            if (output.Count > 0 && !IsBlank(output[^1])) output.Add(newline);
            output.Add(shippedSeparators.Single(s => s.Id == id).Line + newline);
            AddText(output, shipped[id], newline);
            if (blankAfter) output.Add(newline);
        }

        for (int i = 0; i < lines.Count;)
        {
            string? id = SeparatorId(lines[i]);
            if (id == null)
            {
                output.Add(lines[i++]);
                continue;
            }

            if (before.TryGetValue(id, out var insert))
            {
                foreach (string addedId in insert) AddSection(addedId, blankAfter: true);
            }

            output.Add(lines[i++]);
            if (!replaced.Contains(id)) continue;

            int next = i;
            while (next < lines.Count && SeparatorId(lines[next]) == null) next++;
            EnsureTerminated(output, newline);
            AddText(output, shipped[id], newline);
            if (next < lines.Count) output.Add(newline);
            i = next;
        }

        foreach (string addedId in atEnd) AddSection(addedId, blankAfter: false);

        string result = string.Concat(output);
        if (!endsWithNewline && result.EndsWith(newline, StringComparison.Ordinal)) result = result[..^newline.Length];

        string temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write))
        {
            if (hasBom) stream.Write(_bom);
            stream.Write(_utf8.GetBytes(result));
        }

        File.Move(temp, path, overwrite: true);
    }

    /// <summary>The shipped separator lines in file order, so an inserted section is written exactly as shipped.</summary>
    private static List<(string Id, string Line)> ShippedSeparators(string shippedPath)
    {
        var separators = new List<(string, string)>();
        foreach (string line in File.ReadAllText(shippedPath).Replace("\r\n", "\n").Split('\n'))
        {
            string? id = PromptFileParser.SeparatorId(line);
            if (id != null) separators.Add((id, line));
        }

        return separators;
    }

    private static (Dictionary<string, List<string>> Before, List<string> AtEnd) PlaceAdded(
        IReadOnlySet<string> added, List<(string Id, string Line)> shippedOrder, HashSet<string> present)
    {
        var before = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var atEnd = new List<string>();
        for (int i = 0; i < shippedOrder.Count; i++)
        {
            string id = shippedOrder[i].Id;
            if (!added.Contains(id)) continue;

            string? anchor = shippedOrder.Skip(i + 1).Select(s => s.Id).FirstOrDefault(present.Contains);
            if (anchor == null) atEnd.Add(id);
            else if (before.TryGetValue(anchor, out var list)) list.Add(id);
            else before[anchor] = [id];
        }

        var missing = added.Where(id => shippedOrder.All(s => s.Id != id)).ToList();
        if (missing.Count > 0)
        {
            throw new InvalidOperationException($"The shipped prompt file has no separator for {string.Join(", ", missing)} (build defect).");
        }

        return (before, atEnd);
    }

    /// <summary>Each line with its own '\n' (and '\r'), the last one without when the file does not end in a newline.</summary>
    private static List<string> SplitKeepingEnds(string text)
    {
        var lines = new List<string>();
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '\n') continue;
            lines.Add(text[start..(i + 1)]);
            start = i + 1;
        }

        if (start < text.Length) lines.Add(text[start..]);
        return lines;
    }

    // Matches the parser: it splits on LF after turning CRLF into LF.
    private static string? SeparatorId(string line) =>
        PromptFileParser.SeparatorId(line.EndsWith("\r\n", StringComparison.Ordinal) ? line[..^2] : line.TrimEnd('\n'));

    private static void AddText(List<string> output, string text, string newline)
    {
        foreach (string line in text.Split('\n')) output.Add(line + newline);
    }

    private static void EnsureTerminated(List<string> output, string newline)
    {
        if (output.Count > 0 && !output[^1].EndsWith('\n')) output[^1] += newline;
    }

    private static bool IsBlank(string line) => string.IsNullOrWhiteSpace(line);
}
