using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace WonderBuild.Core.Logging;

public sealed record LogIssueEntry(
    DateTime Timestamp,
    string Level,
    string Subsystem,
    string Message,
    string? StackTrace,
    string RawText,
    int OccurrenceCount = 1,
    DateTime? LastTimestamp = null,
    IReadOnlyList<string>? OccurrenceDetails = null
);

public sealed record LogAnalysisResult(
    string LogFilePath,
    int TotalLinesAnalyzed,
    int ErrorCount,
    int WarningCount,
    IReadOnlyList<LogIssueEntry> Issues,
    DateTime AnalyzedAtUtc
)
{
    public static LogAnalysisResult Empty(string path) =>
        new(path, 0, 0, 0, Array.Empty<LogIssueEntry>(), DateTime.UtcNow);
}

public static class LogTailAnalyzer
{
    private static readonly Regex LogHeaderRegex = new(
        @"^\[(?<time>\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2}(?:\.\d{3})?)\]\s+\[(?<lvl>[A-Z]{3,4})\]\s+(?<msg>.*)$",
        RegexOptions.Compiled);

    private static readonly Regex SubsystemRegex = new(
        @"^\[(?<subsys>[A-Za-z0-9_\-\.\s]+)\]\s*(?<rest>.*)$",
        RegexOptions.Compiled);

    public static LogAnalysisResult AnalyzeTail(string logDirectory, int lineCount = 1000)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(logDirectory);

        if (!Directory.Exists(logDirectory))
        {
            return LogAnalysisResult.Empty(Path.Combine(logDirectory, "brain-latest.log"));
        }

        var latestFile = Directory.GetFiles(logDirectory, "brain-*.log")
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();

        if (latestFile == null || !File.Exists(latestFile))
        {
            return LogAnalysisResult.Empty(Path.Combine(logDirectory, "brain-latest.log"));
        }

        var lines = ReadLastLines(latestFile, Math.Max(20, lineCount));
        var rawIssues = ParseIssues(lines);

        int errCount = rawIssues.Count(i => string.Equals(i.Level, "ERR", StringComparison.OrdinalIgnoreCase) ||
                                         string.Equals(i.Level, "FTL", StringComparison.OrdinalIgnoreCase));
        int wrnCount = rawIssues.Count(i => string.Equals(i.Level, "WRN", StringComparison.OrdinalIgnoreCase));

        var groupedIssues = GroupIssues(rawIssues);

        return new LogAnalysisResult(
            latestFile,
            lines.Count,
            errCount,
            wrnCount,
            groupedIssues,
            DateTime.UtcNow);
    }

    private static List<string> ReadLastLines(string filePath, int lineCount)
    {
        var lines = new List<string>(lineCount);

        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fs, Encoding.UTF8);

            // Circular ring buffer to avoid allocating unbounded collections
            var ring = new string[lineCount];
            int totalRead = 0;

            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                ring[totalRead % lineCount] = line;
                totalRead++;
            }

            int count = Math.Min(totalRead, lineCount);
            int start = totalRead > lineCount ? totalRead % lineCount : 0;

            for (int i = 0; i < count; i++)
            {
                lines.Add(ring[(start + i) % lineCount]);
            }
        }
        catch (Exception ex)
        {
            lines.Add($"[Analysis Error] Failed reading log file: {ex.Message}");
        }

        return lines;
    }

    private static List<LogIssueEntry> ParseIssues(IReadOnlyList<string> lines)
    {
        var issues = new List<LogIssueEntry>();
        LogIssueEntry? current = null;
        var stackSb = new StringBuilder();

        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var match = LogHeaderRegex.Match(line);

            if (match.Success)
            {
                if (current != null)
                {
                    issues.Add(current with { StackTrace = stackSb.Length > 0 ? stackSb.ToString().Trim() : null });
                    current = null;
                    stackSb.Clear();
                }

                string lvl = match.Groups["lvl"].Value;
                bool isIssue = string.Equals(lvl, "WRN", StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(lvl, "ERR", StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(lvl, "FTL", StringComparison.OrdinalIgnoreCase);

                if (isIssue)
                {
                    DateTime.TryParse(match.Groups["time"].Value, out var timestamp);
                    string rawMsg = match.Groups["msg"].Value;
                    string subsystem = "General";
                    string cleanMsg = rawMsg;

                    var subMatch = SubsystemRegex.Match(rawMsg);
                    if (subMatch.Success)
                    {
                        subsystem = subMatch.Groups["subsys"].Value.Trim();
                        cleanMsg = subMatch.Groups["rest"].Value.Trim();
                    }

                    current = new LogIssueEntry(
                        timestamp != default ? timestamp : DateTime.Now,
                        lvl,
                        subsystem,
                        cleanMsg,
                        null,
                        line);
                }
            }
            else if (current != null)
            {
                // Multi-line stack trace / continuation for the active issue
                stackSb.AppendLine(line);
            }
        }

        if (current != null)
        {
            issues.Add(current with { StackTrace = stackSb.Length > 0 ? stackSb.ToString().Trim() : null });
        }

        return issues;
    }

    public static List<LogIssueEntry> GroupIssues(IReadOnlyList<LogIssueEntry> issues)
    {
        if (issues == null || issues.Count == 0)
        {
            return new List<LogIssueEntry>();
        }

        var result = new List<LogIssueEntry>(issues.Count);
        var groupMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var issue in issues)
        {
            string groupKey = GetGroupKey(issue);
            if (groupMap.TryGetValue(groupKey, out int existingIndex))
            {
                var existing = result[existingIndex];
                var details = existing.OccurrenceDetails != null 
                    ? new List<string>(existing.OccurrenceDetails) 
                    : new List<string> { FormatOccurrenceDetail(existing) };

                details.Add(FormatOccurrenceDetail(issue));

                result[existingIndex] = existing with
                {
                    OccurrenceCount = existing.OccurrenceCount + 1,
                    LastTimestamp = issue.Timestamp > (existing.LastTimestamp ?? existing.Timestamp) 
                        ? issue.Timestamp 
                        : (existing.LastTimestamp ?? existing.Timestamp),
                    OccurrenceDetails = details
                };
            }
            else
            {
                groupMap[groupKey] = result.Count;
                result.Add(issue);
            }
        }

        return result;
    }

    private static string GetGroupKey(LogIssueEntry issue)
    {
        if (string.Equals(issue.Subsystem, "JsonStabilizer", StringComparison.OrdinalIgnoreCase))
        {
            string type = ExtractJsonStabilizerType(issue.Message);
            return $"{issue.Level}:{issue.Subsystem}:{type}";
        }

        return $"{issue.Level}:{issue.Subsystem}:{issue.Message}";
    }

    private static string ExtractJsonStabilizerType(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return "General";
        }

        // 1. Check for "(... issue(s) fixed: <Issues>)" pattern
        int fixedIdx = message.IndexOf("fixed:", StringComparison.OrdinalIgnoreCase);
        if (fixedIdx >= 0)
        {
            string rest = message.Substring(fixedIdx + "fixed:".Length).Trim();
            int endParen = rest.IndexOf(')');
            if (endParen > 0)
            {
                rest = rest.Substring(0, endParen).Trim();
            }
            if (!string.IsNullOrEmpty(rest))
            {
                return rest;
            }
        }

        // 2. Check for "Reason: <reason>" pattern
        int reasonIdx = message.IndexOf("Reason:", StringComparison.OrdinalIgnoreCase);
        if (reasonIdx >= 0)
        {
            string rest = message.Substring(reasonIdx + "Reason:".Length).Trim();
            int delimiterIdx = rest.IndexOfAny(new[] { ':', '\'', '\r', '\n' });
            if (delimiterIdx > 0)
            {
                rest = rest.Substring(0, delimiterIdx).Trim();
            }
            if (!string.IsNullOrEmpty(rest))
            {
                return rest;
            }
        }

        if (message.StartsWith("Repaired malformed JSON payload", StringComparison.OrdinalIgnoreCase))
        {
            return "Repaired malformed JSON payload";
        }

        return message.Length > 50 ? message.Substring(0, 50).Trim() : message;
    }

    private static string FormatOccurrenceDetail(LogIssueEntry issue)
    {
        return $"[{issue.Timestamp:HH:mm:ss.fff}] {issue.Message}";
    }
}
