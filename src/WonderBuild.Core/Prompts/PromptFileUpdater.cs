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
/// INVARIANT: the file is read in the encoding the loader reads it in (its BOM: UTF-8, UTF-16 or UTF-32; UTF-8 without
/// one) and written back in that same encoding, and it is replaced only when every prompt the update does not touch
/// still reads the same; otherwise it is left as it was (<see cref="IOException"/>).
/// </summary>
internal static class PromptFileUpdater
{
    // Strict: bytes that are not valid in the file's encoding stop the update instead of turning into U+FFFD, which would
    // then be written back over the user's text.
    private static readonly UTF8Encoding _utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // The BOMs File.ReadAllText recognizes, UTF-32 LE before UTF-16 LE (whose BOM it starts with).
    private static readonly (byte[] Bom, Encoding Encoding)[] _boms =
    [
        ([0xEF, 0xBB, 0xBF], _utf8),
        ([0xFF, 0xFE, 0x00, 0x00], new UTF32Encoding(bigEndian: false, byteOrderMark: false, throwOnInvalidCharacters: true)),
        ([0x00, 0x00, 0xFE, 0xFF], new UTF32Encoding(bigEndian: true, byteOrderMark: false, throwOnInvalidCharacters: true)),
        ([0xFF, 0xFE], new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true)),
        ([0xFE, 0xFF], new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true)),
    ];

    public static void Update(
        string path, string shippedPath, IReadOnlySet<string> replaced, IReadOnlySet<string> added, IReadOnlyDictionary<string, string> shipped)
    {
        byte[] bytes = File.ReadAllBytes(path);
        var (bom, encoding) = _boms.FirstOrDefault(b => bytes.AsSpan().StartsWith(b.Bom));
        bom ??= [];
        encoding ??= _utf8;
        string text;
        try
        {
            text = encoding.GetString(bytes, bom.Length, bytes.Length - bom.Length);
        }
        catch (DecoderFallbackException ex)
        {
            throw new IOException(
                $"{Path.GetFileName(path)} was not updated: it is not valid {encoding.WebName} text (save it as UTF-8). The file is unchanged.", ex);
        }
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
        RequireOthersUnchanged(path, text, result, replaced, added);

        string temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write))
        {
            stream.Write(bom);
            stream.Write(encoding.GetBytes(result));
        }

        File.Move(temp, path, overwrite: true);
    }

    /// <summary>
    /// Refuses a rewrite that would change a prompt it was not asked to (or lose one it was): every prompt outside
    /// <paramref name="replaced"/> and <paramref name="added"/> reads the same, in the same order, and each of those is there;
    /// the header (blank lines around it aside) and the lines that only look like separators are the same too.
    /// </summary>
    internal static void RequireOthersUnchanged(
        string path, string before, string after, IReadOnlySet<string> replaced, IReadOnlySet<string> added)
    {
        var old = PromptFileParser.Parse(before);
        var updated = PromptFileParser.Parse(after);
        bool Untouched(ParsedPrompt p) => !replaced.Contains(p.Id) && !added.Contains(p.Id);

        bool othersSame = old.Prompts.Where(Untouched).Select(p => (p.Id, p.Text))
            .SequenceEqual(updated.Prompts.Where(Untouched).Select(p => (p.Id, p.Text)));
        bool headerSame = string.Equals(old.Header.Trim(), updated.Header.Trim(), StringComparison.Ordinal);
        bool malformedSame = old.MalformedSeparators.Select(m => m.Text).SequenceEqual(updated.MalformedSeparators.Select(m => m.Text));
        var present = updated.Prompts.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        if (othersSame && headerSame && malformedSame && replaced.Concat(added).All(present.Contains)) return;

        throw new IOException(
            $"{Path.GetFileName(path)} was not updated: the update would have changed prompts it should leave alone. The file is unchanged.");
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
