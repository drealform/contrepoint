using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using WonderBuild.Benchmarking.Models;

namespace WonderBuild.Benchmarking.Fixtures;

/// <summary>
/// Extracts real dispatched prompts and responses from WonderBuild's <c>prompts.log</c>
/// (written by <c>LlmPayloadLogger</c>) into draft <see cref="BenchmarkFixture"/> records ready for rubric curation.
/// </summary>
public static class BenchmarkLogFixtureExtractor
{
    private static readonly Regex DispatchHeaderRegex = new(
        @"\[PROMPT DISPATCH\]\s+ID:\s+(?<id>[A-Za-z0-9]+).*?Schema:\s+(?<schema>\S+)",
        RegexOptions.Singleline | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(250));

    private static readonly Regex ResponseBlockRegex = new(
        @"\[RESPONSE RECEIVED\]\s+ID:\s+(?<id>[A-Za-z0-9]+).*?>>> FULL RESPONSE CONTENT[^\r\n]*>>>\r?\n(?<body>.*?)<<< END RESPONSE <<<",
        RegexOptions.Singleline | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(500));

    private static readonly Regex MessageBlockRegex = new(
        @">>> MESSAGE #\d+\s+\[(?<role>[^\]]+)\][^\r\n]*>>>\r?\n(?<content>.*?)<<< END MESSAGE #\d+ <<<",
        RegexOptions.Singleline | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(500));

    private static readonly Regex HydratedFileRegex = new(
        @"\[File:\s*(?<path>[^\]]+)\]\r?\n(?<body>.*?)(?=\r?\n\[File:|\r?\n===|$)",
        RegexOptions.Singleline | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(500));

    public static IReadOnlyList<BenchmarkFixture> ExtractDraftFixtures(string promptsLogText)
    {
        if (string.IsNullOrWhiteSpace(promptsLogText))
        {
            return Array.Empty<BenchmarkFixture>();
        }

        var responsesById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match rm in ResponseBlockRegex.Matches(promptsLogText))
        {
            responsesById[rm.Groups["id"].Value] = rm.Groups["body"].Value.Trim();
        }

        var blocks = promptsLogText.Split(
            "================================================================================",
            StringSplitOptions.RemoveEmptyEntries);

        var fixtures = new List<BenchmarkFixture>();
        foreach (string block in blocks)
        {
            var header = DispatchHeaderRegex.Match(block);
            if (!header.Success) continue;

            string id = header.Groups["id"].Value;
            string schema = header.Groups["schema"].Value;
            if (!TryMapSchemaToCategory(schema, out var category)) continue;

            var userMessages = MessageBlockRegex.Matches(block)
                .Where(m => string.Equals(m.Groups["role"].Value, "user", StringComparison.OrdinalIgnoreCase))
                .Select(m => m.Groups["content"].Value)
                .ToList();

            string combinedUser = string.Join("\n\n", userMessages);
            string userPrompt = ExtractRequestLine(combinedUser);
            if (string.IsNullOrWhiteSpace(userPrompt)) continue;

            var hydrated = ExtractHydratedFiles(combinedUser);
            var inventory = ExtractFileInventory(combinedUser);
            responsesById.TryGetValue(id, out string? goldenCandidate);

            fixtures.Add(new BenchmarkFixture(
                Id: $"log-{category.ToString().ToLowerInvariant()}-{id}",
                Title: $"Captured {category} ({id})",
                Category: category,
                Language: "mixed",
                Description: $"Extracted from prompts.log correlation ID {id} (schema {schema}). Trim outline and curate rubric before shipping.",
                UserPrompt: userPrompt,
                FileInventory: inventory.Count > 0 ? inventory : null,
                HydratedFiles: hydrated.Count > 0 ? hydrated : null,
                GoldenAnswer: string.IsNullOrWhiteSpace(goldenCandidate) ? "{}" : goldenCandidate));
        }

        return fixtures;
    }

    private static bool TryMapSchemaToCategory(string schema, out BenchmarkCategory category)
    {
        switch (schema)
        {
            case "FileRequisitionSchema":
                category = BenchmarkCategory.Hydration;
                return true;
            case "PlanDraftSchema":
                category = BenchmarkCategory.PlanGoal;
                return true;
            case "TaskOutlineSchema":
                category = BenchmarkCategory.PlanChangeSet;
                return true;
            case "MutationCodeResult":
                category = BenchmarkCategory.CodingSingle;
                return true;
            case "BatchMutationCodeResultSchema":
                category = BenchmarkCategory.CodingBatch;
                return true;
            default:
                category = default;
                return false;
        }
    }

    private static string ExtractRequestLine(string text)
    {
        int idx = text.LastIndexOf("Request:", StringComparison.Ordinal);
        if (idx < 0) return string.Empty;

        string tail = text[(idx + "Request:".Length)..].Trim();
        int nextSection = tail.IndexOf("\n\n", StringComparison.Ordinal);
        return nextSection > 0 ? tail[..nextSection].Trim() : tail;
    }

    private static List<string> ExtractFileInventory(string text)
    {
        const string marker = "=== PROJECT FILE INVENTORY ===";
        int start = text.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0) return new List<string>();

        string rest = text[(start + marker.Length)..];
        int end = rest.IndexOf("===", StringComparison.Ordinal);
        string section = end >= 0 ? rest[..end] : rest;

        return section
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static Dictionary<string, string> ExtractHydratedFiles(string text)
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in HydratedFileRegex.Matches(text))
        {
            string path = m.Groups["path"].Value.Trim();
            string body = m.Groups["body"].Value.Trim();
            if (!string.IsNullOrWhiteSpace(path) && !string.IsNullOrWhiteSpace(body))
            {
                files[path] = body;
            }
        }
        return files;
    }
}
