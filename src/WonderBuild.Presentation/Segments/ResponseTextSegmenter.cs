using System;
using System.Collections.Generic;
using System.Text;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.Segments;

public static class ResponseTextSegmenter
{
    public static IReadOnlyList<IResponseSegment> Segment(
        string? markdownText,
        IClipboardService clipboard,
        ICodeHighlightingService codeHighlighter,
        bool isError = false)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(codeHighlighter);

        if (string.IsNullOrWhiteSpace(markdownText))
        {
            return Array.Empty<IResponseSegment>();
        }

        var segments = new List<IResponseSegment>();
        var normalized = markdownText.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n');

        var currentTextBuffer = new StringBuilder();
        var currentCodeBuffer = new StringBuilder();
        string currentLanguage = string.Empty;
        bool inCodeBlock = false;
        char currentFenceChar = '\0';

        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.Trim();

            bool isFenceStart = !inCodeBlock && (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal));
            bool isFenceEnd = inCodeBlock && trimmed.StartsWith(currentFenceChar == '~' ? "~~~" : "```", StringComparison.Ordinal);

            if (isFenceStart)
            {
                if (currentTextBuffer.Length > 0)
                {
                    var text = currentTextBuffer.ToString().Trim();
                    if (!string.IsNullOrEmpty(text))
                    {
                        segments.Add(new ResponseTextSegment(text, isError: isError));
                    }
                    currentTextBuffer.Clear();
                }

                currentFenceChar = trimmed[0];
                currentLanguage = ExtractLanguageIdentifier(trimmed[3..]);
                currentCodeBuffer.Clear();
                inCodeBlock = true;
                continue;
            }

            if (isFenceEnd)
            {
                var code = currentCodeBuffer.ToString().TrimEnd();
                var tokens = codeHighlighter.Tokenize(code, currentLanguage);
                segments.Add(new ResponseCodeSegment(currentLanguage, code, tokens, clipboard));
                currentCodeBuffer.Clear();
                currentLanguage = string.Empty;
                inCodeBlock = false;
                currentFenceChar = '\0';
                continue;
            }

            if (inCodeBlock)
            {
                currentCodeBuffer.Append(line).Append('\n');
            }
            else
            {
                currentTextBuffer.Append(line).Append('\n');
            }
        }

        if (inCodeBlock && currentCodeBuffer.Length > 0)
        {
            var code = currentCodeBuffer.ToString().TrimEnd();
            var tokens = codeHighlighter.Tokenize(code, currentLanguage);
            segments.Add(new ResponseCodeSegment(currentLanguage, code, tokens, clipboard));
        }
        else if (currentTextBuffer.Length > 0)
        {
            var text = currentTextBuffer.ToString().Trim();
            if (!string.IsNullOrEmpty(text))
            {
                segments.Add(new ResponseTextSegment(text, isError: isError));
            }
        }

        return segments;
    }

    private static string ExtractLanguageIdentifier(string rawFence)
    {
        if (string.IsNullOrWhiteSpace(rawFence)) return string.Empty;

        var trimmed = rawFence.Trim();
        int delimiterIdx = trimmed.IndexOfAny([' ', '\t', ':', '{', '"', '\'']);
        string identifier = delimiterIdx >= 0 ? trimmed[..delimiterIdx] : trimmed;
        return identifier.Trim();
    }
}
