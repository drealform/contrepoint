using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Benchmarking.Models;
using WonderBuild.Benchmarking.Scoring;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Benchmarking.Execution;

/// <summary>
/// Runs the Layer 2 structured rubric judge as a JSON-only call (never registering a tool in
/// <see cref="UnifiedToolRegistry"/> so normal Task/Plan T0 prompt caches remain untouched).
/// </summary>
public sealed class BenchmarkJudgeRunner
{
    public const string OutputName = "submit_benchmark_judgment";
    public const int MaxAttempts = 2;

    private static readonly JsonSerializerOptions JudgeJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver()
    };

    private static readonly JsonTypeInfo<BenchmarkJudgeSchema> JudgeTypeInfo =
        (JsonTypeInfo<BenchmarkJudgeSchema>)JudgeJsonOptions.GetTypeInfo(typeof(BenchmarkJudgeSchema));

    private readonly BenchmarkTransportDelegate _transport;
    private readonly IPromptCatalog _prompts;

    public BenchmarkJudgeRunner(BenchmarkTransportDelegate transport, IPromptCatalog prompts)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _prompts = prompts ?? throw new ArgumentNullException(nameof(prompts));
    }

    public static StructuredOutputSpec CreateOutputSpec(IPromptCatalog prompts)
    {
        ArgumentNullException.ThrowIfNull(prompts);
        var schema = ModelSchemaFactory.Create(typeof(BenchmarkJudgeSchema), prompts);
        return new StructuredOutputSpec(typeof(BenchmarkJudgeSchema), schema, OutputName, string.Empty)
        {
            Prompts = new StructuredOutputPrompts(
                prompts.Format(PromptIds.SystemOutputTool, ("tool_name", OutputName)),
                prompts.Get(PromptIds.SystemOutputJson),
                prompts.Get(PromptIds.SystemOutputJsonEscaping))
        };
    }

    /// <summary>
    /// Disables forced tool calling so the judge call uses JSON mode / response_format without sending T0 tools.
    /// </summary>
    public static ModelProviderConfig AsJsonReplyProfile(ModelProviderConfig profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return profile with
        {
            SupportsForcedToolChoice = false,
            ForcedToolChoiceOnlyWithoutReasoning = false,
            KeepProxyChats = false,
            CacheRunContext = false,
            CacheDiscoveryOutline = false,
            SendJsonSchemaInPrompt = true
        };
    }

    public async Task<BenchmarkJudgeResult> EvaluateAsync(
        BenchmarkFixture fixture,
        string rawSubjectAnswer,
        BenchmarkMechanicalResult mechanical,
        ModelProviderConfig judgeProfile,
        string? judgeReasoningEffort,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fixture);
        ArgumentNullException.ThrowIfNull(mechanical);
        ArgumentNullException.ThrowIfNull(judgeProfile);

        var rubric = fixture.Rubric ?? Array.Empty<BenchmarkRubricCriterion>();
        if (rubric.Count == 0)
        {
            return new BenchmarkJudgeResult(
                Succeeded: false,
                SemanticScore: null,
                Grades: Array.Empty<BenchmarkCriterionGrade>(),
                DriftFlags: Array.Empty<string>(),
                Summary: "Fixture defines no rubric criteria.",
                InputTokens: 0,
                OutputTokens: 0,
                ElapsedSeconds: 0,
                Error: "No rubric criteria.");
        }

        var outputSpec = CreateOutputSpec(_prompts);
        var jsonProfile = AsJsonReplyProfile(judgeProfile);
        string systemPrompt = _prompts.Get(PromptIds.AskBenchmarkJudge);
        string userBody = BuildJudgePromptBody(fixture, rawSubjectAnswer, mechanical, rubric);

        int totalIn = 0;
        int totalOut = 0;
        double totalElapsed = 0;
        string? lastError = null;

        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();

            string attemptUser = attempt == 1
                ? userBody
                : $"{userBody}\n\nPrevious response could not be parsed ({lastError}). Return only valid JSON matching the schema.";

            var messages = new List<LlmChatMessage>
            {
                new(LlmRole.System, systemPrompt),
                new(LlmRole.User, attemptUser)
            };

            BenchmarkTransportResponse response;
            try
            {
                response = await _transport(
                    jsonProfile,
                    judgeReasoningEffort,
                    messages,
                    outputSpec,
                    $"Benchmark Judge ({fixture.Id})",
                    ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // A provider that throws (a timeout, a broken stream) is a failed grade, not a failed run: the paid
                // subject answer and the cases already graded are kept.
                lastError = $"Judge call failed: {ex.Message}";
                break;
            }

            totalIn += response.InputTokens;
            totalOut += response.OutputTokens;
            totalElapsed += response.ElapsedSeconds;

            if (!response.Succeeded)
            {
                // Do not retry after a transport/timeout failure so slow providers are not double-billed.
                lastError = response.Error ?? "Judge transport call failed.";
                break;
            }

            var expectedIds = rubric.Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            int ScoreJudge(BenchmarkJudgeSchema j)
            {
                if (j.Criteria == null || j.Criteria.Count == 0) return 0;
                int matched = j.Criteria.Count(c => !string.IsNullOrWhiteSpace(c.Id) && expectedIds.Contains(c.Id.Trim()));
                return matched == 0 ? 0 : matched * 10 + (string.IsNullOrWhiteSpace(j.Summary) ? 0 : 1);
            }

            if (JsonExtraction.TryDeserializeBalancedJson(
                    response.Content,
                    JudgeTypeInfo,
                    ScoreJudge,
                    out var parsed,
                    out var parseErr) && parsed != null)
            {
                var grades = MapGrades(rubric, parsed.Criteria, rawSubjectAnswer);
                double score = BenchmarkCompositeScorer.ComputeSemanticScoreFromGrades(grades);
                var flags = (parsed.DriftFlags ?? Array.Empty<string>())
                    .Where(f => !string.IsNullOrWhiteSpace(f))
                    .Select(f => f.Trim().ToLowerInvariant().Replace(' ', '_'))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                return new BenchmarkJudgeResult(
                    Succeeded: true,
                    SemanticScore: score,
                    Grades: grades,
                    DriftFlags: flags,
                    Summary: parsed.Summary ?? string.Empty,
                    InputTokens: totalIn,
                    OutputTokens: totalOut,
                    ElapsedSeconds: Math.Round(totalElapsed, 2, MidpointRounding.AwayFromZero));
            }

            lastError = parseErr ?? "Invalid judge JSON.";
        }

        return new BenchmarkJudgeResult(
            Succeeded: false,
            SemanticScore: null,
            Grades: Array.Empty<BenchmarkCriterionGrade>(),
            DriftFlags: Array.Empty<string>(),
            Summary: string.Empty,
            InputTokens: totalIn,
            OutputTokens: totalOut,
            ElapsedSeconds: Math.Round(totalElapsed, 2, MidpointRounding.AwayFromZero),
            Error: lastError ?? "Judge evaluation failed.");
    }

    private static string BuildJudgePromptBody(
        BenchmarkFixture fixture,
        string rawSubjectAnswer,
        BenchmarkMechanicalResult mechanical,
        IReadOnlyList<BenchmarkRubricCriterion> rubric)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"=== BENCHMARK CASE: {fixture.Id} ({fixture.Category}, {fixture.Language}) ===");
        sb.AppendLine($"Title: {fixture.Title}");
        sb.AppendLine($"Task Prompt:\n{fixture.UserPrompt}");
        sb.AppendLine();

        if (!string.IsNullOrWhiteSpace(fixture.JudgeNotes))
        {
            sb.AppendLine($"=== GRADING NOTES ===\n{fixture.JudgeNotes}");
            sb.AppendLine();
        }

        sb.AppendLine("=== AUTOMATED MECHANICAL CHECKS (ALREADY RUN) ===");
        sb.AppendLine($"Mechanical Score: {mechanical.MechanicalScore:0.0}/10 (ParsedCleanly={mechanical.ParsedCleanly})");
        foreach (var check in mechanical.Checks)
        {
            sb.AppendLine($"- [{(check.Passed ? "PASS" : "FAIL")}] {check.Name}: {check.Detail}");
        }
        sb.AppendLine();

        sb.AppendLine("=== GOLDEN REFERENCE SOLUTION ===");
        sb.AppendLine(fixture.GoldenAnswer);
        sb.AppendLine();

        sb.AppendLine("=== CANDIDATE MODEL ANSWER ===");
        sb.AppendLine(rawSubjectAnswer);
        sb.AppendLine();

        sb.AppendLine("=== RUBRIC CRITERIA (GRADE EVERY ID) ===");
        foreach (var c in rubric)
        {
            sb.AppendLine($"- {c.Id} (weight {c.Weight:0.#}): {c.Description}");
        }

        return sb.ToString();
    }

    internal const string UnsupportedPassNote = "[No quote from the answer backs this Pass: counted as Partial.]";

    private static readonly string[] QuoteElisions = { "...", "…" };

    private static readonly System.Text.RegularExpressions.Regex JsonEscape =
        new(@"\\([\\""rnt])", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// A Pass must quote a snippet that appears in the candidate's answer: in backticks, as the prompt asks, or in
    /// double quotes (straight or curly), which judges also use. A lenient judge otherwise passes anything that sounds
    /// right; a Pass it cannot back with the answer's own text counts as Partial, and the reason says so (the judge's
    /// verdict is kept visible, not rewritten silently).
    /// </summary>
    internal static (RubricVerdict Verdict, string Reason) RequireEvidence(RubricVerdict verdict, string? reason, string candidateAnswer)
    {
        string text = reason ?? string.Empty;
        if (verdict != RubricVerdict.Pass) return (verdict, text);

        string haystack = NormalizeForQuote(candidateAnswer, unescapeJson: true);
        // Every backtick span is matched, short ones too: skipping a short span like `c6` would pair its closing
        // backtick with the next span's opening one and test the prose between them. A double-quoted span must be long
        // enough to identify the answer: prose puts short words in quotes ("reason") that any answer contains.
        if (QuotesFromAnswer(text, "`([^`]+)`", 3, haystack)
            || QuotesFromAnswer(text, "\"([^\"]+)\"", 12, haystack)
            || QuotesFromAnswer(text, "\u201C([^\u201D]+)\u201D", 12, haystack))
        {
            return (verdict, text);
        }
        return (RubricVerdict.Partial, $"{text} {UnsupportedPassNote}".Trim());
    }

    /// <summary>
    /// Whether a span the pattern finds in the reason appears in the answer. Judges shorten long quotes with "...", so
    /// each elided piece is checked on its own, and must be at least 12 characters: a piece can be a bare word ("and").
    /// </summary>
    private static bool QuotesFromAnswer(string reason, string pattern, int minWholeLength, string haystack)
    {
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(reason, pattern))
        {
            string[] pieces = m.Groups[1].Value.Split(QuoteElisions, StringSplitOptions.None);
            int minLength = pieces.Length > 1 ? Math.Max(12, minWholeLength) : minWholeLength;
            foreach (string piece in pieces)
            {
                string quote = NormalizeForQuote(piece, unescapeJson: false).Trim();
                if (quote.Length >= minLength && haystack.Contains(quote, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static string NormalizeForQuote(string? value, bool unescapeJson)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        string s = value;
        if (unescapeJson)
        {
            // The answer is the raw JSON reply; the judge quotes the code as it reads it. One pass, so an escaped
            // backslash before an n (a literal \n in the code) stays \n instead of turning into a line break.
            s = JsonEscape.Replace(s, m => m.Groups[1].Value switch
            {
                "r" or "n" or "t" => " ",
                var other => other
            });
        }
        var sb = new StringBuilder(s.Length);
        bool space = false;
        foreach (char c in s)
        {
            if (char.IsWhiteSpace(c))
            {
                if (!space && sb.Length > 0) sb.Append(' ');
                space = true;
            }
            else
            {
                sb.Append(c);
                space = false;
            }
        }
        return sb.ToString().TrimEnd();
    }

    private static IReadOnlyList<BenchmarkCriterionGrade> MapGrades(
        IReadOnlyList<BenchmarkRubricCriterion> rubric,
        IReadOnlyList<BenchmarkJudgeCriterionItem>? returned,
        string candidateAnswer)
    {
        var byId = (returned ?? Array.Empty<BenchmarkJudgeCriterionItem>())
            .Where(c => !string.IsNullOrWhiteSpace(c.Id))
            .GroupBy(c => c.Id.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var grades = new List<BenchmarkCriterionGrade>(rubric.Count);
        foreach (var criterion in rubric)
        {
            if (byId.TryGetValue(criterion.Id, out var item))
            {
                var (verdict, reason) = RequireEvidence(item.Verdict, item.Reason, candidateAnswer);
                grades.Add(new BenchmarkCriterionGrade(
                    criterion.Id,
                    criterion.Description,
                    criterion.Weight,
                    verdict,
                    reason));
            }
            else
            {
                grades.Add(new BenchmarkCriterionGrade(
                    criterion.Id,
                    criterion.Description,
                    criterion.Weight,
                    RubricVerdict.Fail,
                    "Criterion omitted by judge."));
            }
        }

        return grades;
    }
}
