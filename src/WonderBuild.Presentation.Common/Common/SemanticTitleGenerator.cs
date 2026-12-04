using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace WonderBuild.Presentation.Common;

public static class SemanticTitleGenerator
{
    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "is", "in", "to", "for", "of", "with", "on", "this", "that",
        "please", "help", "can", "you", "me", "write", "create", "make", "how", "what",
        "i", "want", "need", "do", "a", "an", "it", "as", "code", "from", "are",
        "file", "files", "class", "method"
    };

    public static string ExtractTelemetryTitle(string prompt, int maxWords = 6)
    {
        if (string.IsNullOrWhiteSpace(prompt)) return "EMPTY • SIGNAL";

        string opening = prompt.Length > 200 ? prompt[..200] : prompt;

        var words = Regex.Matches(prompt, @"\b[a-zA-Z]{3,}\b")
                         .Cast<Match>()
                         .Select(m => m.Value)
                         .Where(w => !StopWords.Contains(w))
                         .ToList();

        if (words.Count == 0) return "DIRECTIVE";

        var weightedWords = words
            .GroupBy(w => w.ToLowerInvariant())
            .Select(g => new
            {
                Word = g.First(),
                Score = g.Count() + (opening.Contains(g.First(), StringComparison.OrdinalIgnoreCase) ? 2 : 0)
            })
            .OrderByDescending(x => x.Score)
            .Take(maxWords)
            .Select(x => x.Word.ToUpperInvariant())
            .ToList();

        return string.Join(" • ", weightedWords);
    }
}