using System;
using System.Collections.Generic;
using System.Text;

namespace WonderBuild.Core.Llm.PromptCache;

/// <summary>
/// Owns the section headers that make up the run context (R) and splits it into structural context (symbol outlines,
/// file inventory) and source code (hydrated files, usage excerpts, the active editor file). Producers emit these
/// constants, so the split stays in sync with what is actually sent. Display-only: the prompt text is never altered.
/// </summary>
public static class RunContextSections
{
    public const string Phase0SymbolOutlineHeader = "=== WORKSPACE SYMBOL OUTLINE (PHASE 0 LEAN) ===";
    public const string Phase1SymbolOutlineHeader = "=== TARGET PROJECT SYMBOL OUTLINE (PHASE 1 EXTENDED) ===";
    public const string DesignFilesOutlineHeader = "=== KEY FILES OUTLINE (members with their signatures; bodies not shown) ===";
    public const string FileInventoryHeader = "=== PROJECT FILE INVENTORY ===";
    public const string RequisitionedFilesHeader = "=== REQUISITIONED WORKSPACE FILES ===";
    public const string UsageExcerptsHeader = "=== USAGE EXCERPTS (verbatim lines around usages of the changing symbols; not full files) ===";

    private static readonly HashSet<string> SourceCodeHeaders = new(StringComparer.Ordinal)
    {
        RequisitionedFilesHeader,
        UsageExcerptsHeader
    };

    /// <summary>
    /// Splits the run context by section. A "=== X ===" header opens a block that ends at its all-'=' closing rule;
    /// headed blocks other than the source-code ones are structural. Unheaded text (the active editor file, text
    /// attachments) is source code.
    /// </summary>
    public static (string Structure, string SourceCode) Split(string? runContext)
    {
        if (string.IsNullOrWhiteSpace(runContext)) return (string.Empty, string.Empty);

        var structure = new StringBuilder();
        var sourceCode = new StringBuilder();
        StringBuilder current = sourceCode;
        bool insideBlock = false;

        foreach (var line in runContext.Split('\n'))
        {
            string trimmed = line.TrimEnd('\r').Trim();
            if (IsSectionHeader(trimmed))
            {
                current = SourceCodeHeaders.Contains(trimmed) ? sourceCode : structure;
                insideBlock = true;
                current.Append(line).Append('\n');
                continue;
            }

            current.Append(line).Append('\n');
            if (insideBlock && IsClosingRule(trimmed))
            {
                current = sourceCode;
                insideBlock = false;
            }
        }

        return (structure.ToString().Trim(), sourceCode.ToString().Trim());
    }

    private static bool IsSectionHeader(string line) =>
        line.Length > 8 && line.StartsWith("=== ", StringComparison.Ordinal) && line.EndsWith(" ===", StringComparison.Ordinal);

    private static bool IsClosingRule(string line)
    {
        if (line.Length < 3) return false;
        foreach (char c in line)
        {
            if (c != '=') return false;
        }

        return true;
    }
}
