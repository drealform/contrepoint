using System;


namespace WonderBuild.Core.Context;

public static class SourceCodeFormatter
{
    /// <summary>
    /// Corrects common LLM artifacts where the method header has 0-space indentation 
    /// while the opening brace '{' has target block indentation.
    /// </summary>
    public static string NormalizeMethodHeaderIndentation(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return code ?? string.Empty;

        var lines = code.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        if (lines.Length < 2) return code;

        string line1 = lines[0];
        string line2 = lines[1];

        int indent1 = line1.TakeWhile(char.IsWhiteSpace).Count();
        int indent2 = line2.TakeWhile(char.IsWhiteSpace).Count();

        if (indent1 == 0 && indent2 > 0 && line2.TrimStart().StartsWith("{"))
        {
            string braceIndent = new string(line2.TakeWhile(char.IsWhiteSpace).ToArray());
            lines[0] = braceIndent + line1;
            return string.Join("\r\n", lines);
        }

        return code;
    }
}