using WonderBuild.Core.Logging;

namespace WonderBuild.Core.Tests.Logging;

public sealed class LogTailAnalyzerTests
{
    [Fact]
    public void LogTailAnalyzer_ParsesJsonStabilizerWarningsCorrectly()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "wb_test_log_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            string logFile = Path.Combine(tempDir, "brain-20261025.log");
            string logContent =
                "[2026-10-25 10:00:00.000] [INF] [App] Starting WonderBuild Brain\n" +
                "[2026-10-25 10:00:01.123] [WRN] [JsonStabilizer] Repaired malformed JSON payload (2 issue(s) fixed: Stripped markdown code fences; Removed 1 trailing comma(s))\n" +
                "[2026-10-25 10:00:02.456] [INF] [App] Processing completed\n";

            File.WriteAllText(logFile, logContent);

            var result = LogTailAnalyzer.AnalyzeTail(tempDir, 100);

            Assert.Equal(1, result.WarningCount);
            Assert.Equal(0, result.ErrorCount);
            Assert.Single(result.Issues);

            var issue = result.Issues[0];
            Assert.Equal("WRN", issue.Level);
            Assert.Equal("JsonStabilizer", issue.Subsystem);
            Assert.Contains("Repaired malformed JSON payload", issue.Message);
            Assert.Contains("Stripped markdown code fences", issue.Message);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Fact]
    public void LogTailAnalyzer_ParsesErrorsAndWarningsCorrectly()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "wb_health_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var logFile = Path.Combine(tempDir, "brain-20261025.log");
            File.WriteAllLines(logFile, new[]
            {
                "[2026-10-25 10:00:00.000] [INF] [Engine] System startup complete.",
                "[2026-10-25 10:00:01.000] [WRN] [Ast] Token limit approaching 10,000.",
                "[2026-10-25 10:00:02.000] [ERR] [Llm] Rate limit HTTP 429 encountered.",
                "   at Transport.Dispatch() in C:\\src\\Transport.cs:line 42",
                "[2026-10-25 10:00:03.000] [INF] [Engine] Heartbeat ok."
            });

            var result = LogTailAnalyzer.AnalyzeTail(tempDir, 100);

            Assert.Equal(5, result.TotalLinesAnalyzed);
            Assert.Equal(1, result.ErrorCount);
            Assert.Equal(1, result.WarningCount);
            Assert.Equal(2, result.Issues.Count);

            var err = result.Issues.First(i => i.Level == "ERR");
            Assert.Equal("Llm", err.Subsystem);
            Assert.Contains("Rate limit HTTP 429", err.Message);
            Assert.NotNull(err.StackTrace);
            Assert.Contains("Transport.Dispatch", err.StackTrace);

            var wrn = result.Issues.First(i => i.Level == "WRN");
            Assert.Equal("Ast", wrn.Subsystem);
            Assert.Contains("Token limit approaching", wrn.Message);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Fact]
    public void LogTailAnalyzer_GroupsJsonStabilizerWarningsByType()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "wb_health_group_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var logFile = Path.Combine(tempDir, "brain-20261025.log");
            var testLines = new List<string>();

            // 10 occurrences of trimmed leading noise
            for (int i = 0; i < 10; i++)
            {
                testLines.Add($"[2026-10-25 10:00:{i:D2}.000] [WRN] [JsonStabilizer] Repaired malformed JSON payload (Length: 2167 -> 2170, Delta: +3). Reason: Trimmed leading noise before first JSON marker: '```json\\n{{foo: {i}}}'");
            }

            // 3 occurrences of balanced brackets
            for (int i = 0; i < 3; i++)
            {
                testLines.Add($"[2026-10-25 10:01:{i:D2}.000] [WRN] [JsonStabilizer] Repaired malformed JSON payload (1 issue(s) fixed: Balanced unclosed brackets (appended 1 '}}', 0 ']'))");
            }

            // 1 general warning from another subsystem
            testLines.Add("[2026-10-25 10:02:00.000] [WRN] [Ast] Token limit approaching 10,000.");

            File.WriteAllLines(logFile, testLines);

            var result = LogTailAnalyzer.AnalyzeTail(tempDir, 100);

            // Total warnings count should reflect all 14 occurrences
            Assert.Equal(14, result.WarningCount);
            Assert.Equal(0, result.ErrorCount);

            // But the grouped issues list should contain only 3 entries
            Assert.Equal(3, result.Issues.Count);

            var trimmedGroup = result.Issues[0];
            Assert.Equal("JsonStabilizer", trimmedGroup.Subsystem);
            Assert.Equal(10, trimmedGroup.OccurrenceCount);
            Assert.NotNull(trimmedGroup.OccurrenceDetails);
            Assert.Equal(10, trimmedGroup.OccurrenceDetails.Count);

            var bracketGroup = result.Issues[1];
            Assert.Equal("JsonStabilizer", bracketGroup.Subsystem);
            Assert.Equal(3, bracketGroup.OccurrenceCount);
            Assert.NotNull(bracketGroup.OccurrenceDetails);
            Assert.Equal(3, bracketGroup.OccurrenceDetails.Count);

            var astIssue = result.Issues[2];
            Assert.Equal("Ast", astIssue.Subsystem);
            Assert.Equal(1, astIssue.OccurrenceCount);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }
}
