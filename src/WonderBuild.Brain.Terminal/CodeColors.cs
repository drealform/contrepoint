using System.Text;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Brain.Terminal;

/// <summary>Code and Markdown in the terminal's own colours.</summary>
public static class CodeColors
{
    /// <summary>The code's lines, coloured by the shared highlighter.</summary>
    public static List<string> Lines(string code, string language, ICodeHighlightingService highlighter)
    {
        var text = new StringBuilder();
        foreach (var token in highlighter.Tokenize(Term.Clean(code).TrimEnd('\n'), language))
        {
            string color = ColorOf(token.ScopeName);
            // Each line carries its own colour, so a row can be drawn alone.
            text.Append(color.Length == 0 ? token.Text : color + token.Text.Replace("\n", Term.Reset + "\n" + color) + Term.Reset);
        }
        return text.ToString().Split('\n').ToList();
    }

    private static string ColorOf(string scope) =>
        scope.Contains("Comment", StringComparison.OrdinalIgnoreCase) ? Term.Dim
        : scope.Contains("String", StringComparison.OrdinalIgnoreCase) || scope.Contains("Attribute Value", StringComparison.OrdinalIgnoreCase) ? "\x1b[38;5;108m"
        : scope.Contains("Keyword", StringComparison.OrdinalIgnoreCase) || scope.Contains("Element Name", StringComparison.OrdinalIgnoreCase) ? "\x1b[38;5;110m"
        : scope.Contains("Class", StringComparison.OrdinalIgnoreCase) || scope.Contains("Type", StringComparison.OrdinalIgnoreCase) ? "\x1b[38;5;180m"
        : scope.Contains("Number", StringComparison.OrdinalIgnoreCase) ? "\x1b[38;5;173m"
        : string.Empty;

    /// <summary>One line of a Markdown answer; <paramref name="inCode"/> follows the ``` fences from line to line.</summary>
    public static string Markdown(string line, ref bool inCode)
    {
        line = Term.Clean(line);
        if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
        {
            inCode = !inCode;
            return Term.Paint(Term.Dim, line);
        }
        if (inCode) return Term.Paint("\x1b[38;5;110m", line);
        if (line.StartsWith('#')) return Term.Paint(Term.Bold, line.TrimStart('#').Trim());
        line = System.Text.RegularExpressions.Regex.Replace(line, @"\*\*(.+?)\*\*", $"{Term.Bold}$1{Term.Reset}");
        return System.Text.RegularExpressions.Regex.Replace(line, "`([^`]+)`", $"{Term.Accent}$1{Term.Reset}");
    }
}
