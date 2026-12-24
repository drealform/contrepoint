using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace WonderBuild.Presentation.Common;

/// <summary>One version's section of CHANGELOG.md as plain text: both apps show it in About, and neither renders Markdown.</summary>
public sealed partial record WhatsNew(string Version, string Text)
{
    /// <summary>The section of <paramref name="version"/> in the file; null when the file cannot be read or has none.</summary>
    public static WhatsNew? Load(string path, string version)
    {
        try
        {
            return Parse(File.ReadAllText(path), version);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Serilog.Log.Warning(ex, "[About] Could not read the changelog {Path}.", path);
            return null;
        }
    }

    /// <summary>The section of <paramref name="version"/>, or the newest one when it has none (a build between releases).</summary>
    public static WhatsNew? Parse(string changelog, string version)
    {
        WhatsNew? newest = null;
        foreach (Match section in Section().Matches(changelog.Replace("\r\n", "\n")))
        {
            string name = section.Groups[1].Value.Trim();
            if (name != version && newest != null) continue;
            var found = new WhatsNew(name, ToPlainText(section.Groups[2].Value));
            if (name == version) return found;
            newest = found;
        }
        return newest;
    }

    private static string ToPlainText(string markdown)
    {
        var text = new StringBuilder();
        foreach (string raw in markdown.Trim().Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            bool item = line.StartsWith("- ", StringComparison.Ordinal);
            // The file wraps its lines; the label wraps the text again.
            if (!item && text.Length > 0) text.Append(' ').Append(line);
            else
            {
                if (text.Length > 0) text.Append("\n\n");
                bool nested = item && raw.StartsWith(' ');
                text.Append(nested ? "    – " : item ? "• " : "").Append(item ? line[2..] : line);
            }
        }

        string plain = Link().Replace(text.ToString(), "$1");
        plain = plain.Replace("**", "").Replace("`", "");
        return Emphasis().Replace(plain, "$1");
    }

    [GeneratedRegex(@"^## (.+)\n((?:(?!## ).*(?:\n|\z))*)", RegexOptions.Multiline)]
    private static partial Regex Section();

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]+\)")]
    private static partial Regex Link();

    [GeneratedRegex(@"(?<![\w*])\*(\S(?:[^*\n]*\S)?)\*(?![\w*])")]
    private static partial Regex Emphasis();
}
