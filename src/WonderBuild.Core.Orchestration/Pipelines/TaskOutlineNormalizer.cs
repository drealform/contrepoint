using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.Orchestration.Pipelines;

internal static class TaskOutlineNormalizer
{
    // Files whose whole content is markup. Files that mix markup with code (.razor, .cshtml) are left out.
    private static readonly string[] MarkupExtensions =
    {
        ".xaml", ".axaml", ".xml", ".html", ".htm", ".svg", ".csproj", ".props", ".targets", ".resx", ".config"
    };

    // A doubled quote that opens a value. An empty value (="" before a space, '>', '/>', ',', ';', ')' or the end) is
    // valid as written and is not an opening.
    private static readonly Regex XmlAttributeOpenRegex = new(@"=\s*""{2}(?![""\s>,;)]|/>|$)", RegexOptions.Compiled);
    private static readonly Regex XmlAttributeCloseRegex = new(@"(?<=[^""\s=])""{2}(?=[\s/>])", RegexOptions.Compiled);
    private static readonly Regex XmlEmptyAttributeRegex = new(@"=\s*""{4}(?=[\s/>])", RegexOptions.Compiled);

    public static ChangeSet NormalizePlan(TaskOutlineSchema outline)
    {
        ArgumentNullException.ThrowIfNull(outline);

        // Context is incomplete exactly when the planner names files it still needs.
        bool isIncomplete = outline.MissingFiles is { Count: > 0 };

        string missingFilesSummary = outline.MissingFiles is { Count: > 0 }
            ? string.Join(", ", outline.MissingFiles)
            : string.Empty;

        IReadOnlyList<PlanChallenge> challenges = outline.Challenges is { Count: > 0 }
            ? ChangeSetMapper.ToDomainChallenges(outline.Challenges)
            : Array.Empty<PlanChallenge>();

        IReadOnlyList<PlanAlternative> alternatives = outline.Alternatives is { Count: > 0 }
            ? outline.Alternatives.Select(ChangeSetMapper.ToDomainAlternative).ToList()
            : Array.Empty<PlanAlternative>();

        IReadOnlyList<MutationTarget> directTargets = outline.TargetChanges is { Count: > 0 }
            ? ChangeSetMapper.ToDomainTargets(outline.TargetChanges)
            : Array.Empty<MutationTarget>();

        return new ChangeSet(
            ChallengeLevel: outline.ChallengeLevel.ToString(),
            ArchitecturalNotes: outline.ArchitecturalNotes ?? string.Empty,
            HasIncompleteContext: isIncomplete,
            MissingFilesSummary: missingFilesSummary,
            Challenges: challenges,
            Alternatives: alternatives,
            DirectTargets: directTargets
        );
    }

    public static PlanAlternative NormalizeAlternative(PlanAlternative alt)
    {
        ArgumentNullException.ThrowIfNull(alt);

        return alt with
        {
            Id = string.IsNullOrWhiteSpace(alt.Id) ? Guid.NewGuid().ToString("N") : alt.Id,
            Title = string.IsNullOrWhiteSpace(alt.Title) ? "Alternative" : alt.Title,
            Description = alt.Description ?? string.Empty
        };
    }

    /// <summary>
    /// A whole-symbol replace whose symbol is the file itself means the whole file: rewritten as ReplaceFile.
    /// A Manual change edits no code, so it has no anchor, and it may concern no file.
    /// </summary>
    public static TargetChangeItem CanonicalizeAction(TargetChangeItem target)
    {
        ArgumentNullException.ThrowIfNull(target);

        if (target.Action.IsManual()) return target with { FilePath = target.FilePath ?? string.Empty, SearchAnchor = string.Empty };

        return IsWholeFileByName(target.Action, target.TargetSymbol, target.FilePath)
            ? target with { Action = MutationAction.ReplaceFile, SearchAnchor = string.Empty }
            : target;
    }

    public static MutationTarget NormalizeTarget(MutationTarget domain)
    {
        ArgumentNullException.ThrowIfNull(domain);

        if (IsWholeFileByName(domain.Action, domain.TargetSymbol, domain.FilePath))
        {
            domain = domain with { Action = MutationAction.ReplaceFile, SearchAnchor = string.Empty };
        }

        // A block edit with no symbol lies outside any member, which the file name says. A whole-symbol action without a
        // symbol keeps it empty: the file name would read as file scope and turn it into a whole-file replace on the next
        // normalization, and a placeholder name would point at a member that does not exist.
        string fileName = Path.GetFileName(domain.FilePath) ?? string.Empty;
        string symbol = domain.Action.IsFileOperation() ? fileName
            : !string.IsNullOrWhiteSpace(domain.TargetSymbol) ? domain.TargetSymbol.Trim()
            : domain.Action.IsWholeSymbol() ? string.Empty
            : fileName;

        return domain with
        {
            Id = string.IsNullOrWhiteSpace(domain.Id) ? Guid.NewGuid().ToString("N") : domain.Id,
            FilePath = domain.FilePath ?? string.Empty, // a Manual change may concern no file
            TargetSymbol = symbol,
            SearchAnchor = domain.Action.IsFileOperation() || domain.Action.IsManual() ? string.Empty : HealDoubledQuotes(domain.SearchAnchor, domain.FilePath),
            ExecutionOrder = domain.ExecutionOrder > 0 ? domain.ExecutionOrder : 1,
            // A null or blank entry the model wrote in "needs" names no change; dropping it here keeps it out of staging.
            DependsOn = domain.DependsOn?.Where(id => !string.IsNullOrWhiteSpace(id)).ToList() ?? (IReadOnlyList<string>)Array.Empty<string>()
        };
    }

    private static bool IsWholeFileByName(MutationAction action, string? symbol, string? filePath) =>
        action == MutationAction.ReplaceSymbol && MutationActions.IsFileScope(symbol, filePath);

    /// <summary>
    /// Repairs attribute values a model wrote with doubled quotes (Width=""1*"") in a markup file. Only a file known
    /// to be markup is repaired: in code a doubled quote is valid (an empty string, a verbatim string), so the text
    /// of any other file, or of no file, comes back as it is.
    /// </summary>
    public static string HealDoubledQuotes(string? code, string? filePath = null) => Heal(code, filePath).Trim();

    /// <summary>The anchor of a synthesized change: the one the model answered with, else the planned one; none for a Manual change.</summary>
    public static string AnchorOf(TargetChangeItem target, string? answered)
    {
        ArgumentNullException.ThrowIfNull(target);
        return target.Action.IsManual() ? string.Empty : HealDoubledQuotes(answered ?? target.SearchAnchor, target.FilePath);
    }

    /// <summary>
    /// As <see cref="HealDoubledQuotes"/> for generated code: drops blank leading lines and trailing whitespace but
    /// keeps the first line's indentation, which the editor needs to place the lines after it.
    /// </summary>
    public static string HealDoubledQuotesInCode(string? code, string? filePath = null)
    {
        string healed = Heal(code, filePath);
        int start = 0;
        for (int i = 0; i < healed.Length && char.IsWhiteSpace(healed[i]); i++)
        {
            if (healed[i] == '\n') start = i + 1;
        }

        return healed[start..].TrimEnd();
    }

    private static string Heal(string? code, string? filePath)
    {
        if (string.IsNullOrWhiteSpace(code)) return string.Empty;
        if (!code.Contains("\"\"") || !IsMarkupFile(filePath)) return code;

        string healed = XmlEmptyAttributeRegex.Replace(code, "=\"\"");
        healed = XmlAttributeOpenRegex.Replace(healed, "=\"");
        return XmlAttributeCloseRegex.Replace(healed, "\"");
    }

    private static bool IsMarkupFile(string? filePath) =>
        filePath != null && MarkupExtensions.Any(ext => filePath.EndsWith(ext, StringComparison.OrdinalIgnoreCase));
}
