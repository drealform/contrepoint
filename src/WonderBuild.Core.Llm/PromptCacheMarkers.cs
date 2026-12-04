using System;
using System.Collections.Generic;
using System.Linq;

namespace WonderBuild.Core.Llm;

/// <summary>Which marked messages get a provider cache marker when a request allows only a few.</summary>
public static class PromptCacheMarkers
{
    /// <summary>Claude's and OpenAI's limit of explicit cache markers per request.</summary>
    public const int MaxMarkers = 4;

    /// <summary>
    /// The indexes of <paramref name="messages"/> marked <see cref="LlmChatMessage.IsCacheBreakpoint"/>, at most
    /// <paramref name="max"/>: all of them when they fit, else the first and last and the rest spread evenly between.
    /// </summary>
    public static IReadOnlyList<int> Choose(IReadOnlyList<LlmChatMessage> messages, int max = MaxMarkers)
    {
        ArgumentNullException.ThrowIfNull(messages);
        if (max < 2) throw new ArgumentOutOfRangeException(nameof(max));

        var marked = Enumerable.Range(0, messages.Count).Where(i => messages[i].IsCacheBreakpoint).ToList();
        return marked.Count <= max
            ? marked
            : Enumerable.Range(0, max)
                .Select(k => marked[(int)Math.Round(k * (marked.Count - 1) / (double)(max - 1))])
                .Distinct()
                .ToList();
    }
}
