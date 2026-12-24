using System.Runtime.InteropServices;
using System.Text;

namespace WonderBuild.Brain.Terminal;

/// <summary>Text with ANSI colours: measuring, cutting, wrapping, and the terminal's own switches.</summary>
public static class Term
{
    public const string Reset = "\x1b[0m";
    public const string Bold = "\x1b[1m";
    public const string Dim = "\x1b[90m";
    public const string Red = "\x1b[31m";
    public const string Green = "\x1b[32m";
    public const string Yellow = "\x1b[33m";
    public const string Accent = "\x1b[38;5;141m";
    public const string Bar = "\x1b[48;5;237m\x1b[38;5;252m";
    public const string Mode = "\x1b[48;5;141m\x1b[38;5;16m\x1b[1m";

    public static string Paint(string color, string text) => color + text + Reset;

    /// <summary>
    /// Text from outside (a model's answer, code, a file name) made safe to print: tabs become spaces, and every other
    /// control character goes, so it can never move the cursor or run a terminal command.
    /// </summary>
    public static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var result = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c == '\t') result.Append("    ");
            else if (c == '\n' || !char.IsControl(c)) result.Append(c);
        }
        return result.ToString();
    }

    /// <summary>The same on one line.</summary>
    public static string CleanLine(string? text) => Clean(text).Replace('\n', ' ').Trim();

    /// <summary>Columns a character takes: 2 for East Asian wide ones and emoji, 0 for combining marks.</summary>
    public static int WidthOf(Rune rune)
    {
        int v = rune.Value;
        if (v is 0x200D or (>= 0xFE00 and <= 0xFE0F)) return 0;
        if (Rune.GetUnicodeCategory(rune) is System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.EnclosingMark) return 0;
        return v is (>= 0x1100 and <= 0x115F) or (>= 0x2E80 and <= 0xA4CF) or (>= 0xAC00 and <= 0xD7A3) or (>= 0xF900 and <= 0xFAFF)
            or (>= 0xFE30 and <= 0xFE6F) or (>= 0xFF00 and <= 0xFF60) or (>= 0xFFE0 and <= 0xFFE6) or (>= 0x1F300 and <= 0x1F64F)
            or (>= 0x1F900 and <= 0x1F9FF) or (>= 0x20000 and <= 0x3FFFD) ? 2 : 1;
    }

    /// <summary>The columns <paramref name="text"/> takes, its colour codes left out.</summary>
    public static int Width(string text) => Split(text, int.MaxValue).Sum(row => row.Width);

    /// <summary>Cut to <paramref name="width"/> columns (with …), or filled up to it when <paramref name="pad"/>.</summary>
    public static string Fit(string text, int width, bool pad = false)
    {
        if (width <= 0) return string.Empty;
        int full = Width(text);
        if (full <= width) return pad ? text + new string(' ', width - full) : text;
        var cut = Split(text, width - 1).First();
        return cut.Text + "…" + Reset + (pad ? new string(' ', width - 1 - cut.Width) : string.Empty);
    }

    /// <summary>Cut into rows of at most <paramref name="width"/> columns; a colour carries on over the cut.</summary>
    public static IEnumerable<string> Wrap(string text, int width) => Split(text, Math.Max(2, width)).Select(row => row.Text);

    /// <summary>Wrapped between words, for prose without colours.</summary>
    public static IEnumerable<string> WrapWords(string text, int width)
    {
        foreach (string paragraph in text.Split('\n'))
        {
            var line = new StringBuilder();
            foreach (string word in paragraph.Split(' '))
            {
                if (line.Length > 0 && Width(line.ToString()) + 1 + Width(word) > width)
                {
                    foreach (string row in Wrap(line.ToString(), width)) yield return row;
                    line.Clear();
                }
                if (line.Length > 0) line.Append(' ');
                line.Append(word);
            }
            foreach (string row in Wrap(line.ToString(), width)) yield return row;
        }
    }

    private static IEnumerable<(string Text, int Width)> Split(string text, int width)
    {
        var row = new StringBuilder();
        string color = string.Empty;
        int used = 0;
        for (int i = 0; i < text.Length;)
        {
            if (text[i] == '\x1b')
            {
                int end = text.IndexOf('m', i);
                if (end < 0) break;
                string code = text[i..(end + 1)];
                color = code == Reset ? string.Empty : color + code;
                row.Append(code);
                i = end + 1;
                continue;
            }
            if (!Rune.TryGetRuneAt(text, i, out var rune)) rune = Rune.ReplacementChar;
            int length = char.IsHighSurrogate(text[i]) && rune != Rune.ReplacementChar ? 2 : 1;
            int columns = WidthOf(rune);
            if (used + columns > width)
            {
                yield return (row + (color.Length > 0 ? Reset : string.Empty), used);
                row.Clear().Append(color);
                used = 0;
            }
            row.Append(rune);
            used += columns;
            i += length;
        }
        yield return (row.ToString(), used);
    }

    /// <summary>Windows: turns ANSI codes on for this console (they are on by default everywhere else).</summary>
    public static void EnableAnsi()
    {
        if (!OperatingSystem.IsWindows()) return;
        const int StandardOutput = -11;
        const uint VirtualTerminalProcessing = 4;
        IntPtr handle = GetStdHandle(StandardOutput);
        if (GetConsoleMode(handle, out uint mode)) SetConsoleMode(handle, mode | VirtualTerminalProcessing);
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetStdHandle(int handle);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetConsoleMode(IntPtr handle, out uint mode);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetConsoleMode(IntPtr handle, uint mode);
}
