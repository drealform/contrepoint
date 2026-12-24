namespace WonderBuild.Brain.Terminal;

/// <summary>The text being typed: cursor, several lines, and the prompts sent before (Up and Down).</summary>
public sealed class PromptBox
{
    private readonly List<string> _sent = new();
    private int _shown;
    // What was typed before Up went to the sent prompts; Down past the last one brings it back.
    private string _draft = string.Empty;
    private int _cursor;

    public string Text { get; private set; } = string.Empty;

    public void Set(string text)
    {
        Text = text;
        _cursor = text.Length;
    }

    public void Remember(string prompt)
    {
        if (!string.IsNullOrWhiteSpace(prompt) && _sent.LastOrDefault() != prompt) _sent.Add(prompt);
        _shown = _sent.Count;
        _draft = string.Empty;
    }

    /// <summary>Edits the text; false when the key is not one of the box's.</summary>
    public bool OnKey(TermKey key)
    {
        switch (key.Key)
        {
            case ConsoleKey.LeftArrow: _cursor = Math.Max(0, _cursor - 1); return true;
            case ConsoleKey.RightArrow: _cursor = Math.Min(Text.Length, _cursor + 1); return true;
            case ConsoleKey.Home: _cursor = 0; return true;
            case ConsoleKey.End: _cursor = Text.Length; return true;
            case ConsoleKey.UpArrow: ShowSent(-1); return true;
            case ConsoleKey.DownArrow: ShowSent(1); return true;
            case ConsoleKey.Backspace: Remove(_cursor - 1); return true;
            case ConsoleKey.Delete: Remove(_cursor); return true;
            case ConsoleKey.U when key.Ctrl: Set(string.Empty); return true;
            case ConsoleKey.W when key.Ctrl:
                int start = Text[.._cursor].TrimEnd().LastIndexOfAny([' ', '\n']) + 1;
                Text = Text.Remove(start, _cursor - start);
                _cursor = start;
                return true;
        }
        if (key.Ctrl != key.Alt || char.IsControl(key.Char)) return false; // Ctrl+Alt is AltGr, which types characters
        Insert(key.Char.ToString());
        return true;
    }

    public void Insert(string text)
    {
        Text = Text.Insert(_cursor, text);
        _cursor += text.Length;
    }

    /// <summary>A "\" just before the cursor becomes a line break: how Enter starts a new line.</summary>
    public bool BreakLineAtBackslash()
    {
        if (_cursor == 0 || Text[_cursor - 1] != '\\') return false;
        Remove(_cursor - 1);
        Insert("\n");
        return true;
    }

    /// <summary>The text wrapped to <paramref name="width"/> columns, and where the cursor stands in it.</summary>
    public (List<string> Rows, int CursorRow, int CursorColumn) Layout(int width)
    {
        var before = Rows(Text[.._cursor], width);
        int row = before.Count - 1, column = Term.Width(before[^1]);
        var rows = Rows(Text, width);
        if (column >= width)
        {
            row++;
            column = 0;
            if (rows.Count <= row) rows.Add(string.Empty);
        }
        return (rows, row, column);
    }

    private static List<string> Rows(string text, int width) =>
        text.Split('\n').SelectMany(line => Term.Wrap(line, width)).ToList();

    private void Remove(int index)
    {
        if (index < 0 || index >= Text.Length) return;
        // Both halves of a surrogate pair go together.
        int length = 1;
        if (char.IsLowSurrogate(Text[index]) && index > 0)
        {
            index--;
            length = 2;
        }
        else if (char.IsHighSurrogate(Text[index]) && index + 1 < Text.Length) length = 2;
        Text = Text.Remove(index, length);
        if (_cursor > index) _cursor = index;
    }

    private void ShowSent(int step)
    {
        int next = Math.Clamp(_shown + step, 0, _sent.Count);
        if (next == _shown) return;
        if (_shown == _sent.Count) _draft = Text;
        _shown = next;
        Set(next == _sent.Count ? _draft : _sent[next]);
    }
}
