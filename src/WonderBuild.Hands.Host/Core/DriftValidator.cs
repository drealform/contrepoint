using System;
using System.Linq;
using WonderBuild.Core.Models;

namespace WonderBuild.Hands.Host.Core;

/// <summary>What the conflict check needs from a change: its action and target, and the baseline the Brain sent.</summary>
public sealed record DriftCheckedChange(string Action, string? TargetSymbol = null, string? BaselineText = null);

/// <summary>A target edited since its change was generated: the message of a refusal, and Arm &amp; Locate's warning.</summary>
public sealed record Drift(string Refusal, string Warning);

/// <summary>Refuses a change whose target was edited after the change was generated (core/driftValidator.ts).</summary>
public static class DriftValidator
{
    /// <summary>The lines a range covers: a range ending at column 0 of a later line does not cover that line.</summary>
    public static (int First, int Last) CoveredLines(Range range)
    {
        int last = range.End.Character == 0 && range.End.Line > range.Start.Line ? range.End.Line - 1 : range.End.Line;
        return (range.Start.Line, last);
    }

    /// <summary>Refuses (throws, with the message the user sees) a change <see cref="FindDrift"/> reports.</summary>
    public static void AssertNoDrift(TextSnapshot document, Range targetRange, DriftCheckedChange change)
    {
        if (FindDrift(document, targetRange, change) is { } drift) throw new InvalidOperationException(drift.Refusal);
    }

    /// <summary>
    /// A change whose target lines were edited after the change was generated, or null: every line it replaces or deletes
    /// must still read as in the baseline. Inserts remove nothing and are not checked; whole-file actions are checked by
    /// <see cref="AssertFileUnchanged"/>. Without a baseline there is nothing to compare, so the caller decides (see
    /// <see cref="HasBaseline"/>).
    /// </summary>
    public static Drift? FindDrift(TextSnapshot document, Range targetRange, DriftCheckedChange change)
    {
        var traits = MutationActions.TraitsOf(change.Action);
        if (traits.IsInsert || traits.Action is MutationAction.CreateFile or MutationAction.DeleteFile) return null;
        if (!HasBaseline(change)) return null;

        if (traits.Action == MutationAction.ReplaceFile)
        {
            return IsFileUnchanged(document.GetText(), change) ? null : new Drift(FileRefusal(document.FileName), "");
        }
        // INVARIANT: indentation alone is no edit, except where it is meaning (Python, YAML, makefiles). Visual Studio
        // re-indented the line under a pasted insert with tabs, and the next change on that line was refused as a
        // conflict (2026-12-19).
        var comparison = new BaselineComparison(change.BaselineText!, document.GetText(), ignoreIndentation: !IndentationIsMeaning(document.FileName));
        var (first, last) = CoveredLines(targetRange);
        if (comparison.IsRangeUnchanged(first, last)) return null;

        var changed = comparison.ChangedLines(first, last);
        string where = changed.Count > 0 ? $" (line {string.Join(", ", changed.Take(5))}{(changed.Count > 5 ? ", ..." : "")})" : "";
        string target = string.IsNullOrEmpty(change.TargetSymbol) ? "the target code" : change.TargetSymbol;
        return new Drift(
            $"Conflict: '{target}' was edited after this change was generated{where}. " +
            "Applying it would overwrite those edits. Regenerate it from the current code, or revise the task: its plan " +
            "was made from the old code.",
            $"'{target}' was edited after this change was generated{where}. {(traits.IsDelete ? "Deleting it removes" : "Pasting replaces")} those edits.");
    }

    /// <summary>Refuses (throws) deleting or overwriting a whole file whose text differs from its baseline.</summary>
    public static void AssertFileUnchanged(string liveText, DriftCheckedChange change, string fileName)
    {
        if (HasBaseline(change) && !IsFileUnchanged(liveText, change)) throw new InvalidOperationException(FileRefusal(fileName));
    }

    private static bool IsFileUnchanged(string liveText, DriftCheckedChange change) =>
        BaselineDiff.NormalizeText(change.BaselineText!) == BaselineDiff.NormalizeText(liveText);

    private static string FileRefusal(string fileName) => $"Conflict: '{fileName}' was edited after this change was generated; it is left as it is.";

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
