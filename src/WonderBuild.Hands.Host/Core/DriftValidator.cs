using System;
using System.Linq;
using WonderBuild.Core.Models;

namespace WonderBuild.Hands.Host.Core;

/// <summary>What the conflict check needs from a change: its action and target, and the baseline the Brain sent.</summary>
public sealed record DriftCheckedChange(string Action, string? TargetSymbol = null, string? BaselineText = null);

/// <summary>Refuses a change whose target was edited after the change was generated (core/driftValidator.ts).</summary>
public static class DriftValidator
{
    /// <summary>The lines a range covers: a range ending at column 0 of a later line does not cover that line.</summary>
    public static (int First, int Last) CoveredLines(Range range)
    {
        int last = range.End.Character == 0 && range.End.Line > range.Start.Line ? range.End.Line - 1 : range.End.Line;
        return (range.Start.Line, last);
    }

    /// <summary>
    /// Refuses (throws, with the message the user sees) a change whose target lines were edited after the change was
    /// generated: every line it replaces or deletes must still read as in the baseline. Inserts remove nothing and are not
    /// checked; whole-file actions are checked by <see cref="AssertFileUnchanged"/>. Without a baseline there is nothing
    /// to compare, so the caller decides (see <see cref="HasBaseline"/>).
    /// </summary>
    public static void AssertNoDrift(TextSnapshot document, Range targetRange, DriftCheckedChange change)
    {
        var traits = MutationActions.TraitsOf(change.Action);
        if (traits.IsInsert || traits.Action is MutationAction.CreateFile or MutationAction.DeleteFile) return;
        if (!HasBaseline(change)) return;

        if (traits.Action == MutationAction.ReplaceFile)
        {
            AssertFileUnchanged(document.GetText(), change, document.FileName);
            return;
        }
        // INVARIANT: indentation alone is no edit, except where it is meaning (Python, YAML, makefiles). Visual Studio
        // re-indented the line under a pasted insert with tabs, and the next change on that line was refused as a
        // conflict (2026-12-19).
        var comparison = new BaselineComparison(change.BaselineText!, document.GetText(), ignoreIndentation: !IndentationIsMeaning(document.FileName));
        var (first, last) = CoveredLines(targetRange);
        if (!comparison.IsRangeUnchanged(first, last))
        {
            var changed = comparison.ChangedLines(first, last);
            string where = changed.Count > 0 ? $" (line {string.Join(", ", changed.Take(5))}{(changed.Count > 5 ? ", ..." : "")})" : "";
            string target = string.IsNullOrEmpty(change.TargetSymbol) ? "the target code" : change.TargetSymbol;
            throw new InvalidOperationException(
                $"Conflict: '{target}' was edited after this change was generated{where}. " +
                "Applying it would overwrite those edits. Regenerate it from the current code, or revise the task: its plan " +
                "was made from the old code.");
        }
    }

    /// <summary>Refuses (throws) deleting or overwriting a whole file whose text differs from its baseline.</summary>
    public static void AssertFileUnchanged(string liveText, DriftCheckedChange change, string fileName)
    {
        if (!HasBaseline(change)) return;
        if (BaselineDiff.NormalizeText(change.BaselineText!) != BaselineDiff.NormalizeText(liveText))
        {
            throw new InvalidOperationException($"Conflict: '{fileName}' was edited after this change was generated; it is left as it is.");
        }
    }

    public static bool HasBaseline(DriftCheckedChange change) => change.BaselineText != null;

    private static readonly System.Collections.Generic.HashSet<string> IndentationSensitive = new(StringComparer.OrdinalIgnoreCase)
    {
        ".py", ".pyi", ".pyw", ".pyx", ".pxd", ".bzl", ".gd", ".yaml", ".yml", ".mk", ".haml", ".pug", ".slim", ".sass", ".styl",
        ".coffee", ".nim", ".fs", ".fsx", ".fsi", ".hs", ".lhs", ".elm", ".purs"
    };

    /// <summary>A file where re-indenting a line changes what it means: there an indentation edit is an edit.</summary>
    internal static bool IndentationIsMeaning(string? fileName)
    {
        if (string.IsNullOrEmpty(fileName)) return true; // unknown: the exact check, as before
        string name = System.IO.Path.GetFileName(fileName);
        if (name.Equals("Makefile", StringComparison.OrdinalIgnoreCase) || name.Equals("GNUmakefile", StringComparison.OrdinalIgnoreCase)) return true;
        string ext = System.IO.Path.GetExtension(name);
        return IndentationSensitive.Contains(ext);
    }
}
