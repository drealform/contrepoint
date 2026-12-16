using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace WonderBuild.Presentation.Common;

/// <summary>What a diagnostics entry is about; the Diagnostics tab colours and filters by it.</summary>
public enum DiagnosticEntryKind
{
    Info,
    Run,
    Call,
    Pipeline,
    Cache,
    Warning,
    Error
}

/// <summary>
/// One entry of the diagnostics log: a tagged line ("[12:00:00.000] [P2 CACHE] …"), the start or end of a run, or one
/// model call, its dispatch and completion blocks folded together. Built by <see cref="DiagnosticLogParser"/>.
/// </summary>
public sealed class DiagnosticLogEntry
{
    public required string Key { get; init; }
    public required string Time { get; init; }
    public required DiagnosticEntryKind Kind { get; init; }
    public required string Tag { get; init; }
    public required string Summary { get; set; }
    public string Details { get; set; } = string.Empty;

    // A call's figures, from its dispatch and completion blocks; null until known.
    public string? CallId { get; set; }
    public string? Profile { get; set; }
    public string? Model { get; set; }
    public string? Thinking { get; set; }
    public double? ElapsedSeconds { get; set; }
    public int? TimeToFirstTokenMs { get; set; }
    public int? InputTokens { get; set; }
    public int? OutputTokens { get; set; }
    public int? CachedTokens { get; set; }
    public bool CachedHeldByChat { get; set; }
    public bool IsCompleted { get; set; }

    /// <summary>A call's figures on one line, e.g. "5.5 s · in 19,860 · out 91 · cached 0"; empty for other entries.</summary>
    public string Metrics
    {
        get
        {
            if (Kind != DiagnosticEntryKind.Call || CallId == null && Profile == null && InputTokens == null) return string.Empty;
            if (!IsCompleted) return "running…";
            var parts = new List<string>(4);
            if (ElapsedSeconds is { } s) parts.Add($"{s.ToString("0.0", CultureInfo.CurrentCulture)} s");
            if (InputTokens is { } input) parts.Add($"in {input:N0}");
            if (OutputTokens is { } output) parts.Add($"out {output:N0}");
            if (CachedTokens is { } cached)
            {
                string share = InputTokens is > 0 && cached > 0 ? $" ({Math.Clamp(cached * 100.0 / InputTokens.Value, 0, 100):0}%)" : string.Empty;
                parts.Add(CachedHeldByChat && cached > 0 ? $"~{cached:N0} held by chat{share}" : $"cached {cached:N0}{share}");
            }
            return string.Join(" · ", parts);
        }
    }

    public bool HasDetails => Details.Length > 0;
}

/// <summary>
/// Reads the diagnostics log's text into entries. The log is a stream of timestamped lines: tagged pipeline lines,
/// untagged lines that belong to a run's header, and multi-line "=== API DISPATCH START / API COMPLETED ===" blocks
/// that are joined into one call by their id (or in order, for logs written before the dispatch named its id).
/// </summary>
public static partial class DiagnosticLogParser
{
    public const string RunStartedMarker = "=== PROMPT EXECUTION STARTED ===";
    private const int SummaryLimit = 180;

    [GeneratedRegex(@"^\[(\d{1,2}:\d{2}:\d{2}(?:\.\d{1,3})?)\] ?(.*)$")]
    private static partial Regex TimestampedLine();

    [GeneratedRegex(@"^=== API DISPATCH START(?: \(ID: (\w+)\))? ===$")]
    private static partial Regex DispatchHeader();

    [GeneratedRegex(@"^=== API COMPLETED(?: \(ID: (\w+)\))? ===$")]
    private static partial Regex CompletedHeader();

    [GeneratedRegex(@"^=== PROMPT EXECUTION COMPLETED \((\d+) ms\) ===$")]
    private static partial Regex RunCompletedHeader();

    [GeneratedRegex(@"^\[([^\]]{1,48})\] ?(.*)$", RegexOptions.Singleline)]
    private static partial Regex TaggedMessage();

    [GeneratedRegex(@"Elapsed: ([\d.,]+)s.*?In=([\d,.\u00a0\u202f ]+), Out=([\d,.\u00a0\u202f ]+), Cached=([\d,.\u00a0\u202f ]+)")]
    private static partial Regex CompletionFigures();

    [GeneratedRegex(@"TTFT: (\d+)ms")]
    private static partial Regex TimeToFirstToken();

    public static IReadOnlyList<DiagnosticLogEntry> Parse(string? text)
    {
        var entries = new List<DiagnosticLogEntry>();
        if (string.IsNullOrEmpty(text)) return entries;

        var openCalls = new List<DiagnosticLogEntry>();
        var keyCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        DiagnosticLogEntry? current = null;
        DiagnosticLogEntry? runHeader = null;
        BlockState block = BlockState.None;
        var details = new Dictionary<DiagnosticLogEntry, StringBuilder>(ReferenceEqualityComparer.Instance);

        foreach (string rawLine in text.Replace("\r\n", "\n").Split('\n'))
        {
            string line = rawLine.TrimEnd();
            var stamped = TimestampedLine().Match(line);
            if (!stamped.Success)
            {
                if (line.Length == 0 && block == BlockState.None) continue;
                if (current == null)
                {
                    // Text before the first timestamp: the preview notice or a line cut by the preview's start.
                    current = Add(entries, keyCounts, "--", DiagnosticEntryKind.Info, "NOTE", line);
                    continue;
                }

                ReadContinuation(current, line, ref block);
                Append(details, current, line);
                continue;
            }

            string time = stamped.Groups[1].Value;
            string rest = stamped.Groups[2].Value.Trim();
            block = BlockState.None;

            if (DispatchHeader().Match(rest) is { Success: true } dispatch)
            {
                string? id = dispatch.Groups[1].Success ? dispatch.Groups[1].Value : null;
                var call = Add(entries, keyCounts, time, DiagnosticEntryKind.Call, "CALL", "Model call", id == null ? null : $"call:{id}");
                call.CallId = id;
                openCalls.Add(call);
                current = call;
                block = BlockState.Dispatch;
                runHeader = null;
                continue;
            }

            if (CompletedHeader().Match(rest) is { Success: true } completed)
            {
                string? id = completed.Groups[1].Success ? completed.Groups[1].Value : null;
                var call = TakeOpenCall(openCalls, id)
                    ?? Add(entries, keyCounts, time, DiagnosticEntryKind.Call, "CALL", "Model call", id == null ? null : $"call:{id}");
                call.CallId ??= id;
                call.IsCompleted = true;
                current = call;
                block = BlockState.Completion;
                runHeader = null;
                continue;
            }

            if (rest == RunStartedMarker)
            {
                // A call left open (cancelled, or failed without a completion) ended with its run: first-token times
                // are matched to the one open call, so it must not stay open into the next run.
                openCalls.Clear();
                runHeader = Add(entries, keyCounts, time, DiagnosticEntryKind.Run, "RUN", "Run started");
                current = runHeader;
                continue;
            }

            if (RunCompletedHeader().Match(rest) is { Success: true } runDone)
            {
                double seconds = int.Parse(runDone.Groups[1].Value, CultureInfo.InvariantCulture) / 1000.0;
                current = Add(entries, keyCounts, time, DiagnosticEntryKind.Run, "RUN",
                    $"Run completed in {seconds.ToString("0.0", CultureInfo.CurrentCulture)} s");
                openCalls.Clear();
                runHeader = null;
                continue;
            }

            var tagged = TaggedMessage().Match(rest);
            if (!tagged.Success && runHeader != null)
            {
                // The run header's own lines: profile, endpoint, scope and the prompt.
                ReadRunHeaderLine(runHeader, rest);
                Append(details, runHeader, rest);
                current = runHeader;
                continue;
            }

            runHeader = null;
            if (!tagged.Success)
            {
                current = Add(entries, keyCounts, time, DiagnosticEntryKind.Info, "INFO", rest);
                continue;
            }

            string tag = tagged.Groups[1].Value.Trim();
            string message = tagged.Groups[2].Value.Trim();
            // A failed call writes no completion: with one call open, the error is its end (a retry then opens the next).
            if (string.Equals(tag, "API ERROR", StringComparison.OrdinalIgnoreCase) && openCalls.Count == 1)
            {
                openCalls.Clear();
            }
            if (string.Equals(tag, "STREAM", StringComparison.OrdinalIgnoreCase) && openCalls.Count == 1
                && TimeToFirstToken().Match(message) is { Success: true } ttft)
            {
                openCalls[0].TimeToFirstTokenMs = int.Parse(ttft.Groups[1].Value, CultureInfo.InvariantCulture);
                continue;
            }

            current = Add(entries, keyCounts, time, KindOf(tag), tag, message);
        }

        foreach (var (entry, builder) in details)
        {
            entry.Details = builder.ToString().Trim();
        }

        foreach (var entry in entries)
        {
            if (entry.Kind == DiagnosticEntryKind.Call)
            {
                entry.Summary = CallSummary(entry);
                if (entry.TimeToFirstTokenMs is { } ms)
                {
                    entry.Details = $"First token after {(ms / 1000.0).ToString("0.0", CultureInfo.CurrentCulture)} s\n{entry.Details}".Trim();
                }
            }
            else if (entry.Summary.Length > SummaryLimit || entry.Summary.Contains('\n'))
            {
                // A long line keeps its whole text under the row.
                if (entry.Details.Length == 0) entry.Details = entry.Summary;
                else entry.Details = $"{entry.Summary}\n{entry.Details}";
                string first = entry.Summary.Split('\n')[0];
                entry.Summary = first.Length > SummaryLimit ? $"{first[..SummaryLimit].TrimEnd()}…" : first;
            }
        }

        return entries;
    }

    /// <summary>What an entry with <paramref name="tag"/> is about.</summary>
    public static DiagnosticEntryKind KindOf(string tag)
    {
        string t = tag.ToUpperInvariant();
        if (t.Contains("ERROR", StringComparison.Ordinal) || t.Contains("FAIL", StringComparison.Ordinal)) return DiagnosticEntryKind.Error;
        if (t.Contains("WARN", StringComparison.Ordinal) || t == "STOPPED") return DiagnosticEntryKind.Warning;
        if (t.Contains("CACHE", StringComparison.Ordinal) || t == "RUN CHAT") return DiagnosticEntryKind.Cache;
        if (t == "STREAM") return DiagnosticEntryKind.Call;
        if (t.StartsWith("PHASE", StringComparison.Ordinal) || t.StartsWith("MUTATION", StringComparison.Ordinal)
            || t is "P0" or "P1" or "P2" or "COMPLETE" or "TIMING" or "STAGING" or "PLANNED CALLERS" or "USAGE EXCERPTS"
                or "ARCH SCOPE" or "DESIGN" or "CODING" or "MODELS")
        {
            return DiagnosticEntryKind.Pipeline;
        }

        return DiagnosticEntryKind.Info;
    }

    private enum BlockState { None, Dispatch, Completion, LogicSummary }

    private static DiagnosticLogEntry Add(
        List<DiagnosticLogEntry> entries, Dictionary<string, int> keyCounts, string time, DiagnosticEntryKind kind, string tag,
        string summary, string? key = null)
    {
        if (key == null)
        {
            string baseKey = $"{time}|{tag}";
            keyCounts.TryGetValue(baseKey, out int n);
            keyCounts[baseKey] = n + 1;
            key = $"{baseKey}|{n}";
        }

        var entry = new DiagnosticLogEntry { Key = key, Time = time, Kind = kind, Tag = tag, Summary = summary };
        entries.Add(entry);
        return entry;
    }

    private static DiagnosticLogEntry? TakeOpenCall(List<DiagnosticLogEntry> openCalls, string? id)
    {
        int index = id == null ? -1 : openCalls.FindIndex(c => c.CallId == id);
        // A dispatch written without its id (older logs) is completed in order.
        if (index < 0) index = openCalls.FindIndex(c => c.CallId == null);
        if (index < 0) return null;
        var call = openCalls[index];
        openCalls.RemoveAt(index);
        return call;
    }

    private static void ReadContinuation(DiagnosticLogEntry entry, string line, ref BlockState block)
    {
        if (block == BlockState.Dispatch)
        {
            if (line.StartsWith("Profile: ", StringComparison.Ordinal))
            {
                var fields = Fields(line);
                entry.Profile = fields.GetValueOrDefault("Profile");
                entry.Model = fields.GetValueOrDefault("Model");
            }
            else if (line.StartsWith("Thinking: ", StringComparison.Ordinal))
            {
                entry.Thinking = Fields(line).GetValueOrDefault("Thinking");
            }
            else if (line.StartsWith("Proxy chat: continue", StringComparison.Ordinal) && line.Contains("counted as cached", StringComparison.Ordinal))
            {
                entry.CachedHeldByChat = true;
            }
        }
        else if (block == BlockState.Completion)
        {
            if (CompletionFigures().Match(line) is { Success: true } figures)
            {
                entry.ElapsedSeconds = Seconds(figures.Groups[1].Value);
                entry.InputTokens = Number(figures.Groups[2].Value);
                entry.OutputTokens = Number(figures.Groups[3].Value);
                entry.CachedTokens = Number(figures.Groups[4].Value);
            }
            else if (line.StartsWith("--- LOGIC SUMMARY", StringComparison.Ordinal))
            {
                block = BlockState.LogicSummary;
            }
        }
    }

    private static void ReadRunHeaderLine(DiagnosticLogEntry run, string line)
    {
        if (line.StartsWith("Prompt: ", StringComparison.Ordinal))
        {
            run.Summary = $"Run started · {line["Prompt: ".Length..].Trim()}";
        }
        else if (line.StartsWith("Active Profile: ", StringComparison.Ordinal))
        {
            run.Profile = Fields(line).GetValueOrDefault("Active Profile");
            run.Model = Fields(line).GetValueOrDefault("Model");
        }
    }

    private static string CallSummary(DiagnosticLogEntry call)
    {
        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(call.Profile)) parts.Add(call.Profile!);
        if (!string.IsNullOrWhiteSpace(call.Model)) parts.Add(call.Model!);
        if (!string.IsNullOrWhiteSpace(call.Thinking) && call.Thinking is not ("disabled" or "off")) parts.Add(call.Thinking!);
        return parts.Count > 0 ? string.Join(" · ", parts) : "Model call";
    }

    private static Dictionary<string, string> Fields(string line)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string part in line.Split(" | "))
        {
            int colon = part.IndexOf(": ", StringComparison.Ordinal);
            if (colon > 0) fields[part[..colon].Trim()] = part[(colon + 2)..].Trim();
        }
        return fields;
    }

    // Written with the app's culture ("5.54" or "5,54"): the last separator is the decimal one.
    private static double? Seconds(string text)
    {
        int separator = text.LastIndexOfAny(['.', ',']);
        string whole = separator < 0 ? text : text[..separator];
        string fraction = separator < 0 ? "0" : text[(separator + 1)..];
        return double.TryParse($"{Number(whole) ?? 0}.{fraction}", NumberStyles.Float, CultureInfo.InvariantCulture, out double s) ? s : null;
    }

    private static int? Number(string text)
    {
        var digits = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (char.IsDigit(c)) digits.Append(c);
        }
        return int.TryParse(digits.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : null;
    }

    private static void Append(Dictionary<DiagnosticLogEntry, StringBuilder> details, DiagnosticLogEntry entry, string line)
    {
        if (line.StartsWith("=====", StringComparison.Ordinal)) return;
        if (!details.TryGetValue(entry, out var builder))
        {
            builder = new StringBuilder();
            details[entry] = builder;
        }
        builder.AppendLine(line);
    }
}
