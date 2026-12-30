using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace WonderBuild.Core.Models;

/// <summary>
/// The numbered steps of a Manual change, read from the text the model wrote in place of code. A step's number is its
/// place in the list, starting at 1.
/// INVARIANT: no text is dropped. A badly formatted answer is still shown, only split into steps less well.
/// </summary>
public sealed partial class ManualSteps
{
    public static ManualSteps None { get; } = new(Array.Empty<string>());

    private ManualSteps(IReadOnlyList<string> items) => Items = items;

    public IReadOnlyList<string> Items { get; }

    public int Count => Items.Count;

    /// <summary>
    /// With numbers, each number starts a step: other lines, and numbers indented deeper than the first one, continue the
    /// step above, and text before the first number belongs to step 1. Without numbers, each line is a step.
    /// </summary>
    public static ManualSteps Parse(string? text)
    {
        var lines = (text ?? string.Empty).ReplaceLineEndings("\n").Split('\n').Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        if (lines.Count == 0) return None;

        return lines.Select(l => NumberedLine().Match(l)).FirstOrDefault(m => m.Success) is { } first
            ? new ManualSteps(SplitAtNumbers(lines, first.Groups["indent"].Length))
            : new ManualSteps(lines.Select(l => BulletMark().Replace(l, string.Empty).Trim()).ToList());
    }

    private static List<string> SplitAtNumbers(IReadOnlyList<string> lines, int indent)
    {
        var steps = new List<List<string>> { new() };
        bool isNumbered = false;
        foreach (string line in lines)
        {
            var match = NumberedLine().Match(line);
            bool startsStep = match.Success && match.Groups["indent"].Length <= indent;
            if (startsStep && isNumbered) steps.Add(new List<string>());
            isNumbered |= startsStep;
            steps[^1].Add(startsStep ? match.Groups["text"].Value.Trim() : line.Trim());
        }

        return steps.Select(s => string.Join("\n", s)).ToList();
    }

    [GeneratedRegex(@"^(?<indent>\s*)\d{1,3}[.)]\s+(?<text>\S.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex NumberedLine();

    [GeneratedRegex(@"^\s*[-*•]\s+(?=\S)", RegexOptions.CultureInvariant)]
    private static partial Regex BulletMark();
}
