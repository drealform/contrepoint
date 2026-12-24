using System.Text;

namespace WonderBuild.Brain.Terminal;

/// <summary>A key, and whether more input was already waiting behind it (a paste).</summary>
public readonly record struct TermKey(ConsoleKeyInfo Info, bool IsPasted)
{
    public ConsoleKey Key => Info.Key;
    public char Char => Info.KeyChar;
    public bool Ctrl => (Info.Modifiers & ConsoleModifiers.Control) != 0;
    public bool Alt => (Info.Modifiers & ConsoleModifiers.Alt) != 0;
}

/// <summary>
/// The terminal window in its two shapes: the transcript, which scrolls away above a live area redrawn in place (the
/// prompt box), and a full-screen view on the alternate screen (a change, the timeline). Nothing is written when the
/// picture has not changed, so it may be drawn as often as wanted.
/// </summary>
public sealed class Screen
{
    private readonly StringBuilder _waiting = new();
    private string _live = string.Empty;
    // The widths of the live rows down to the cursor: a window made narrower wraps them, and the way up grows.
    private int[] _liveWidths = [];
    private int _liveCursorColumn;
    private string _full = string.Empty;
    private bool _isFull;

    public int Width => Math.Max(20, Console.WindowWidth);

    public int Height => Math.Max(6, Console.WindowHeight);

    /// <summary>Adds lines to the transcript, above the live area (once it is back, while a full-screen view is open).</summary>
    public void Print(string text)
    {
        _waiting.Append(text.Replace("\n", "\r\n")).Append(Term.Reset).Append("\r\n");
        if (_isFull) return;
        Console.Write(EraseLive() + _waiting);
        _waiting.Clear();
    }

    /// <summary>Draws the live area: rows no wider than the window, the cursor in one of them.</summary>
    public void DrawLive(IReadOnlyList<string> rows, int cursorRow, int cursorColumn)
    {
        var output = new StringBuilder();
        if (_isFull)
        {
            _isFull = false;
            _full = string.Empty;
            output.Append("\x1b[?1049l");
        }
        int below = rows.Count - 1 - cursorRow;
        // Drawn over the last picture, each row clearing what is left of the old one: erasing first would flicker.
        string picture = string.Join("\r\n", rows.Select(row => row + "\x1b[K")) + "\x1b[J" + (below > 0 ? $"\x1b[{below}A" : string.Empty) + $"\x1b[{cursorColumn + 1}G";
        if (picture == _live && output.Length == 0 && _waiting.Length == 0) return;
        output.Append(_waiting.Length > 0 ? EraseLive() : "\x1b[?25l" + ToLiveTop()).Append(_waiting).Append(picture).Append("\x1b[?25h");
        _waiting.Clear();
        _live = picture;
        _liveWidths = rows.Take(cursorRow).Select(Term.Width).ToArray();
        _liveCursorColumn = cursorColumn;
        Console.Write(output.ToString());
    }

    /// <summary>Draws a full-screen view: one row per line of the window.</summary>
    public void DrawFull(IReadOnlyList<string> rows)
    {
        string picture = "\x1b[H" + string.Join("\r\n", rows.Select(row => row + "\x1b[K")) + "\x1b[J";
        if (_isFull && picture == _full) return;
        Console.Write((_isFull ? string.Empty : "\x1b[?1049h\x1b[?25l") + picture);
        _isFull = true;
        _full = picture;
    }

    /// <summary>Leaves the terminal as it was found, the transcript kept.</summary>
    public void Close()
    {
        Console.Write((_isFull ? "\x1b[?1049l" : string.Empty) + EraseLive() + _waiting + "\x1b[?25h");
        _isFull = false;
        _waiting.Clear();
    }

    private string EraseLive()
    {
        if (_live.Length == 0) return string.Empty;
        string erase = "\x1b[?25l" + ToLiveTop() + "\x1b[J";
        _live = string.Empty;
        _liveWidths = [];
        _liveCursorColumn = 0;
        return erase;
    }

    private string ToLiveTop()
    {
        int width = Width;
        int up = _liveWidths.Sum(row => Math.Max(1, (row + width - 1) / width)) + _liveCursorColumn / width;
        return "\r" + (up > 0 ? $"\x1b[{up}A" : string.Empty);
    }
}
