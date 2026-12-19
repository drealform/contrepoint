using System;
using System.Collections.Generic;

namespace WonderBuild.Hands.Host.Core;

/// <summary>
/// A 0-based position in a document (core/text.ts). The core's text model is editor-neutral: every editor hands the core a
/// <see cref="TextSnapshot"/> of its buffer, and the core never calls back into an editor's own document objects.
/// </summary>
public sealed record Position(int Line, int Character)
{
    public bool IsBefore(Position other) => Line < other.Line || (Line == other.Line && Character < other.Character);

    public bool IsAfter(Position other) => Line > other.Line || (Line == other.Line && Character > other.Character);

    public bool IsEqual(Position other) => Line == other.Line && Character == other.Character;
}

/// <summary>A range between two positions; like VS Code's, the earlier position is always the start.</summary>
public sealed record Range
{
    public Position Start { get; }
    public Position End { get; }

    public Range(Position start, Position end)
    {
        if (end.IsBefore(start)) (start, end) = (end, start);
        Start = start;
        End = end;
    }

    public Range(int startLine, int startCharacter, int endLine, int endCharacter)
        : this(new Position(startLine, startCharacter), new Position(endLine, endCharacter))
    {
    }

    public bool IsEmpty => Start.IsEqual(End);
}

/// <summary>One line of a snapshot, without its line break.</summary>
public sealed record TextLine(int LineNumber, string Text, Range Range, int FirstNonWhitespaceCharacterIndex, bool IsEmptyOrWhitespace);

/// <summary>
/// An immutable copy of a document's text with the reading API the locator uses. Line splitting, offsets and range
/// clamping follow VS Code's TextDocument: lines split at "\r\n", "\r" and "\n"; offsets count the document's line
/// ending; positions and ranges past the end are clamped instead of throwing.
/// </summary>
public sealed class TextSnapshot
{
    private readonly string _text;
    private readonly List<string> _lines = new();
    private readonly List<int> _lineStarts = new();

    /// <param name="eol">The document's line ending ("\n" or "\r\n"); detected from the text when null.</param>
    public TextSnapshot(string text, string fileName, string languageId, int? version = null, string? eol = null)
    {
        _text = text;
        FileName = fileName;
        LanguageId = languageId;
        Version = version ?? 1;
        Eol = eol ?? (text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n");

        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c != '\r' && c != '\n') continue;
            _lineStarts.Add(start);
            _lines.Add(text.Substring(start, i - start));
            if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
            start = i + 1;
        }
        _lineStarts.Add(start);
        _lines.Add(text.Substring(start));
    }

    public string FileName { get; }
    public string LanguageId { get; }
    public int Version { get; }
    public string Eol { get; }

    public int LineCount => _lines.Count;

    public TextLine LineAt(Position position) => LineAt(position.Line);

    public TextLine LineAt(int line)
    {
        if (line < 0 || line >= _lines.Count)
        {
            throw new InvalidOperationException($"Illegal value for line: {line} (document has {_lines.Count} lines).");
        }
        string text = _lines[line];
        int firstNonWhitespace = FirstNonSpace(text);
        return new TextLine(
            line,
            text,
            new Range(line, 0, line, text.Length),
            firstNonWhitespace < 0 ? text.Length : firstNonWhitespace,
            firstNonWhitespace < 0);
    }

    /// <summary>The text of one line (the same as LineAt(line).Text, without building the line).</summary>
    public string LineText(int line) => LineAt(line).Text;

    public string GetText() => _text;

    public string GetText(Range? range)
    {
        if (range == null) return _text;
        var valid = ValidateRange(range);
        int start = OffsetAt(valid.Start);
        return _text.Substring(start, OffsetAt(valid.End) - start);
    }

    public int OffsetAt(Position position)
    {
        var valid = ValidatePosition(position);
        return _lineStarts[valid.Line] + valid.Character;
    }

    public Position PositionAt(int offset)
    {
        int clamped = Math.Max(0, Math.Min(offset, _text.Length));
        int low = 0;
        int high = _lineStarts.Count - 1;
        while (low < high)
        {
            int mid = (low + high + 1) >> 1;
            if (_lineStarts[mid] <= clamped) low = mid;
            else high = mid - 1;
        }
        return new Position(low, Math.Min(clamped - _lineStarts[low], _lines[low].Length));
    }

    public Position ValidatePosition(Position position)
    {
        if (position.Line < 0) return new Position(0, 0);
        if (position.Line >= _lines.Count)
        {
            int last = _lines.Count - 1;
            return new Position(last, _lines[last].Length);
        }
        int character = Math.Max(0, Math.Min(position.Character, _lines[position.Line].Length));
        return character == position.Character ? position : new Position(position.Line, character);
    }

    public Range ValidateRange(Range range) => new(ValidatePosition(range.Start), ValidatePosition(range.End));

    /// <summary>text.search(/\S/): the index of the first character that is not JavaScript whitespace, or -1.</summary>
    internal static int FirstNonSpace(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (!JsText.IsSpace(text[i])) return i;
        }
        return -1;
    }
}
