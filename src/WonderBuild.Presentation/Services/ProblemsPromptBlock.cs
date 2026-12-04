using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Presentation.Services;

/// <summary>The Problems-list text the errors pill appends below the prompt.</summary>
public static class ProblemsPromptBlock
{
    /// <summary>Above this many lines the pill asks before appending everything.</summary>
    public const int LargeListThreshold = 100;

    /// <summary>
    /// Errors only: "Fix these errors:" then one line per error. With warnings: "Fix these errors and warnings:" then an
    /// "Errors (n):" and a "Warnings (n):" section. Each line is <c>- path:line:column CODE: message</c>.
    /// </summary>
    public static string Format(IReadOnlyList<WorkspaceProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(problems);
        if (problems.Count == 0) throw new ArgumentException("There are no problems to format.", nameof(problems));

        int warningCount = 0;
        for (int i = 0; i < problems.Count; i++) if (problems[i].IsWarning) warningCount++;
        int errorCount = problems.Count - warningCount;

        if (warningCount == 0)
        {
            var errorsOnly = new StringBuilder("Fix these errors:");
            AppendLines(errorsOnly, problems, isWarning: false);
            return errorsOnly.ToString();
        }

        var sb = new StringBuilder(errorCount > 0 ? "Fix these errors and warnings:" : "Fix these warnings:");
        if (errorCount > 0)
        {
            sb.Append("\nErrors (").Append(errorCount).Append("):");
            AppendLines(sb, problems, isWarning: false);
        }
        sb.Append("\nWarnings (").Append(warningCount).Append("):");
        AppendLines(sb, problems, isWarning: true);
        return sb.ToString();
    }

    private static void AppendLines(StringBuilder sb, IReadOnlyList<WorkspaceProblem> problems, bool isWarning)
    {
        foreach (var p in problems)
        {
            if (p.IsWarning != isWarning) continue;
            sb.Append("\n- ").Append(p.FilePath).Append(':').Append(p.Line).Append(':').Append(p.Column).Append(' ');
            if (!string.IsNullOrWhiteSpace(p.Code)) sb.Append(p.Code).Append(": ");
            sb.Append(p.Message);
        }
    }

    /// <summary>
    /// Puts <paramref name="block"/> where <paramref name="previousBlock"/> (the last block copied) still stands
    /// unchanged, so repeated copies do not stack. INVARIANT: only an exact, single occurrence of the previous block is
    /// replaced; if the user edited it, removed it or it appears twice, the new block is appended and nothing is lost.
    /// </summary>
    public static string ReplaceOrAppend(string? prompt, string? previousBlock, string block)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(block);
        string text = prompt ?? string.Empty;
        if (!string.IsNullOrEmpty(previousBlock))
        {
            foreach (string candidate in new[] { previousBlock, previousBlock.Replace("\n", "\r\n") })
            {
                int at = text.IndexOf(candidate, StringComparison.Ordinal);
                if (at < 0 || text.IndexOf(candidate, at + 1, StringComparison.Ordinal) >= 0) continue;
                int end = at + candidate.Length;
                bool wholeLines = (at == 0 || text[at - 1] == '\n') && (end == text.Length || text[end] is '\r' or '\n');
                if (!wholeLines) continue;
                return string.Concat(text.AsSpan(0, at), block, text.AsSpan(end));
            }
        }
        return AppendTo(text, block);
    }

    /// <summary>
    /// True when <paramref name="prompt"/> still holds, as a whole line, at least one problem line (<c>- path:line…</c>)
    /// of <paramref name="block"/>. Edits around or between the lines, or removing some of them, keep it true.
    /// </summary>
    public static bool ContainsAnyProblemLine(string? prompt, string? block)
    {
        if (string.IsNullOrEmpty(prompt) || string.IsNullOrEmpty(block)) return false;
        var promptLines = new HashSet<string>(prompt.Split('\n').Select(l => l.TrimEnd('\r', ' ', '\t')), StringComparer.Ordinal);
        foreach (string line in block.Split('\n'))
        {
            if (line.StartsWith("- ", StringComparison.Ordinal) && promptLines.Contains(line.TrimEnd('\r', ' ', '\t'))) return true;
        }
        return false;
    }

    /// <summary>Appends <paramref name="block"/> below the existing prompt, separated by a blank line; never replaces it.</summary>
    public static string AppendTo(string? prompt, string block)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(block);
        string existing = (prompt ?? string.Empty).TrimEnd();
        return existing.Length == 0 ? block : existing + "\n\n" + block;
    }
}
