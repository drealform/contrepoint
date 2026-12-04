using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Orchestration.Schemas;

using WonderBuild.Core.Models;
namespace WonderBuild.Core.Orchestration.Pipelines.Phases.Synthesis;

/// <summary>
/// Deterministic post-synthesis check run before a mutation is staged. Rejects results the model itself marked as
/// failed (including refusals) and C# auto-properties whose accessor list lost its get/set/init keywords, a corruption
/// observed from some providers (<c>{ }</c>, <c>{ me; }</c>) that compiles into CS0548 or silently breaks semantics.
/// </summary>
public static class SynthesizedCodeGuard
{
    private static readonly Regex AutoPropertyDeclaration = new(
        @"^[ \t]*(?:\[[^\]\r\n]*\][ \t]*)*(?:(?:public|private|protected|internal|static|virtual|override|abstract|sealed|new|required|unsafe|extern|partial|readonly|file)[ \t]+)+" +
        @"(?<type>[\w.:<>\[\],? \t]+?)[ \t]+(?<name>@?[A-Za-z_]\w*)[ \t]*\{(?<accessors>[^{}()=>\r\n]*)\}",
        RegexOptions.Multiline | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(250));

    private static readonly Regex TypeDeclarationKeyword = new(
        @"\b(?:class|struct|record|interface|enum|namespace|event|delegate)\b",
        RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(50));

    private static readonly Regex AccessorEntry = new(
        @"^(?:(?:public|private|protected|internal)[ \t]+)*(?<keyword>[A-Za-z_]\w*)$",
        RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(50));

    /// <summary>
    /// Returns the reason a whole synthesis response must not be trusted, or null when it passes. A payload that only
    /// parsed after closing a string literal at EOF lost content (truncation, or a provider that restarted its answer
    /// mid-string), so every code value in it is suspect.
    /// </summary>
    public static string? FindResponseDefect(string? rawContent) =>
        JsonStabilizer.RequiredEofTruncationRepair(rawContent)
            ? "Response JSON was truncated or interrupted mid-string (parsed only after closing a string literal at EOF)."
            : null;

    private const int MinOverlapLineLength = 12;

    /// <summary>
    /// Finds batch results whose anchor overreaches into a sibling target of the same file: a Replace/Delete anchor that
    /// contains the first line of a sibling's anchor overwrites code that sibling is about to edit, so the sibling then
    /// finds no anchor. Returns each overreaching target id with the sibling id it covers. Lines shorter than
    /// <see cref="MinOverlapLineLength"/> (braces, single keywords) are too common to count as an overlap.
    /// </summary>
    public static IReadOnlyDictionary<string, string> FindAnchorOverreach(
        IReadOnlyList<(string Id, string FilePath, MutationAction Action, string? Anchor)> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);

        var overreach = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var wide in targets)
        {
            if (wide.Action is MutationAction.InsertBefore || wide.Action.IsFileOperation() || string.IsNullOrWhiteSpace(wide.Anchor)) continue;
            string wideText = CollapseWhitespace(wide.Anchor);

            foreach (var sibling in targets)
            {
                if (string.Equals(sibling.Id, wide.Id, StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.Equals(sibling.FilePath, wide.FilePath, StringComparison.OrdinalIgnoreCase)) continue;

                string? firstLine = sibling.Anchor?.Split('\n').Select(CollapseWhitespace).FirstOrDefault(l => l.Length > 0);
                if (firstLine is { Length: >= MinOverlapLineLength } && wideText.Contains(firstLine, StringComparison.Ordinal))
                {
                    overreach[wide.Id] = sibling.Id;
                    break;
                }
            }
        }

        return overreach;
    }

    private static string CollapseWhitespace(string text) => Regex.Replace(text.Trim(), @"\s+", " ");

    /// <summary>
    /// Returns the reason the synthesized result must not be staged, or null when it passes.
    /// </summary>
    public static string? FindDefect(MutationCodeResult result, string code, string? filePath)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (!result.Succeeded)
        {
            return $"Model reported the mutation as not completed: {(string.IsNullOrWhiteSpace(result.ErrorMessage) ? "no reason given" : result.ErrorMessage.Trim())}";
        }

        if (IsCSharp(filePath) && FindBrokenAccessorProperty(code ?? string.Empty) is { } property)
        {
            return $"Property '{property}' has an accessor list without get, set or init.";
        }

        return null;
    }

    /// <summary>
    /// Name of the first auto-property whose accessor list is empty or holds an entry other than get/set/init.
    /// Bodied accessors, expression-bodied members, methods and initializers are not auto-property shaped and are skipped.
    /// </summary>
    public static string? FindBrokenAccessorProperty(string code)
    {
        foreach (Match match in AutoPropertyDeclaration.Matches(code))
        {
            if (TypeDeclarationKeyword.IsMatch(match.Groups["type"].Value)) continue;
            if (!IsValidAccessorList(match.Groups["accessors"].Value)) return match.Groups["name"].Value;
        }

        return null;
    }

    private static bool IsValidAccessorList(string accessors)
    {
        string trimmed = accessors.Trim();
        if (trimmed.Length == 0 || !trimmed.EndsWith(';')) return trimmed.Length != 0 && !LooksLikeAccessorList(trimmed);

        foreach (string entry in trimmed.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var accessor = AccessorEntry.Match(entry);
            if (!accessor.Success) return true;
            if (accessor.Groups["keyword"].Value is not ("get" or "set" or "init")) return false;
        }

        return true;
    }

    /// <summary>
    /// A bare identifier list without semicolons (e.g. "{ get }") is still accessor-shaped and therefore broken.
    /// </summary>
    private static bool LooksLikeAccessorList(string body) =>
        AccessorEntry.IsMatch(body) && body.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length <= 2;

    private static bool IsCSharp(string? filePath) =>
        string.Equals(Path.GetExtension(filePath ?? string.Empty), ".cs", StringComparison.OrdinalIgnoreCase);
}
