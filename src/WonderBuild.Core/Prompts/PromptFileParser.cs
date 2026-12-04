using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace WonderBuild.Core.Prompts;

internal sealed record ParsedPrompt(string Id, string Text, int Line);

internal sealed record ParsedPromptFile(string Header, IReadOnlyList<ParsedPrompt> Prompts, IReadOnlyList<(int Line, string Text)> MalformedSeparators);

/// <summary>
/// Splits a prompt file at its separator lines (<c>[----- id -----]</c>). Text before the first separator is a free
/// header. Each prompt is normalized so its bytes are stable: no BOM, LF line ends, no leading or trailing blank lines.
/// </summary>
internal static class PromptFileParser
{
    private static readonly Regex _separator = new(@"^\[-{3,} ([a-z0-9.]+) -{3,}\]$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // A line meant as a separator that does not match it (e.g. an upper-case id); it would otherwise become prompt text.
    private static readonly Regex _separatorLike = new(@"^\s*\[-{3,}.*-{3,}\]\s*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static ParsedPromptFile Parse(string content)
    {
        ArgumentNullException.ThrowIfNull(content);

        string text = content.Length > 0 && content[0] == '﻿' ? content[1..] : content;
        string[] lines = text.Replace("\r\n", "\n").Split('\n');

        var prompts = new List<ParsedPrompt>();
        var malformed = new List<(int, string)>();
        var current = new List<string>();
        string? header = null;
        string? currentId = null;
        int currentLine = 0;

        for (int i = 0; i < lines.Length; i++)
        {
            var match = _separator.Match(lines[i]);
            if (!match.Success)
            {
                if (_separatorLike.IsMatch(lines[i])) malformed.Add((i + 1, lines[i]));
                current.Add(lines[i]);
                continue;
            }

            if (currentId == null) header ??= JoinTrimmed(current);
            else prompts.Add(new ParsedPrompt(currentId, JoinTrimmed(current), currentLine));

            current.Clear();
            currentId = match.Groups[1].Value;
            currentLine = i + 1;
        }

        if (currentId == null) header = JoinTrimmed(current);
        else prompts.Add(new ParsedPrompt(currentId, JoinTrimmed(current), currentLine));

        return new ParsedPromptFile(header ?? string.Empty, prompts, malformed);
    }

    /// <summary>The id of a separator line (without its line end), or null when the line is not a separator.</summary>
    internal static string? SeparatorId(string line)
    {
        var match = _separator.Match(line);
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>Drops leading and trailing blank lines and keeps everything else exactly.</summary>
    internal static string JoinTrimmed(IReadOnlyList<string> lines)
    {
        int start = 0;
        int end = lines.Count - 1;
        while (start <= end && string.IsNullOrWhiteSpace(lines[start])) start++;
        while (end >= start && string.IsNullOrWhiteSpace(lines[end])) end--;
        return start > end ? string.Empty : string.Join("\n", Slice(lines, start, end));
    }

    private static IEnumerable<string> Slice(IReadOnlyList<string> lines, int start, int end)
    {
        for (int i = start; i <= end; i++) yield return lines[i];
    }
}
