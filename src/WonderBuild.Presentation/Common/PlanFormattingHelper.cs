using System;
using System.IO;
using System.Text;
using System.Text.Json;
using WonderBuild.Core.Llm.Schemas;

namespace WonderBuild.Presentation.Common;

public static class PlanFormattingHelper
{
    private static readonly JsonSerializerOptions SharedJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public static string FormatTaskPlanResponse(string rawResponse)
    {
        if (string.IsNullOrWhiteSpace(rawResponse)) return string.Empty;

        string fallbackBanner = string.Empty;
        var text = rawResponse.Trim();

        if (text.StartsWith("[Fallback:", StringComparison.OrdinalIgnoreCase))
        {
            int bannerEnd = text.IndexOf(']');
            if (bannerEnd != -1)
            {
                fallbackBanner = text[..(bannerEnd + 1)].Trim();
                text = text[(bannerEnd + 1)..].TrimStart();
            }
        }

        if (text.StartsWith("```"))
        {
            int firstNewline = text.IndexOf('\n');
            if (firstNewline != -1) text = text[(firstNewline + 1)..];
            if (text.EndsWith("```")) text = text[..^3];
            text = text.Trim();
        }

        int firstBrace = text.IndexOf('{');
        int lastBrace = text.LastIndexOf('}');
        if (firstBrace == -1 || lastBrace <= firstBrace) return rawResponse;

        string jsonPayload = text.Substring(firstBrace, (lastBrace - firstBrace) + 1);

        int openBraces = 0, closeBraces = 0, openBrackets = 0, closeBrackets = 0;
        for (int i = 0; i < jsonPayload.Length; i++)
        {
            char c = jsonPayload[i];
            if (c == '{') openBraces++;
            else if (c == '}') closeBraces++;
            else if (c == '[') openBrackets++;
            else if (c == ']') closeBrackets++;
        }
        if (openBraces != closeBraces || openBrackets != closeBrackets) return rawResponse;

        try
        {
            using var doc = JsonDocument.Parse(jsonPayload);
            var root = doc.RootElement;
            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(fallbackBanner)) sb.AppendLine(fallbackBanner).AppendLine();

            if (root.TryGetProperty("options", out _) || root.TryGetProperty("changes", out _))
            {
                var outline = JsonSerializer.Deserialize(jsonPayload, OrchestrationJsonContext.Default.TaskOutlineSchema);
                return outline != null ? FormatTaskOutlinePlan(outline, sb) : rawResponse;
            }

            if (root.TryGetProperty("files", out _))
            {
                var plan = JsonSerializer.Deserialize(jsonPayload, OrchestrationJsonContext.Default.SovereignFlowResponse);
                return plan != null ? FormatSovereignFlowPlan(plan, sb) : rawResponse;
            }

            return rawResponse;
        }
        catch (JsonException)
        {
            return rawResponse;
        }
    }

    private static string FormatTaskOutlinePlan(TaskOutlineSchema outline, StringBuilder sb)
    {
        sb.AppendLine("╔═══════════════════════════════════════════════════════════════════╗");
        sb.AppendLine($"║  ARCHITECTURAL OUTLINE  [DIFFICULTY: {outline.ChallengeLevel.ToString().ToUpperInvariant()}]");
        sb.AppendLine("╚═══════════════════════════════════════════════════════════════════╝");
        if (!string.IsNullOrWhiteSpace(outline.ArchitecturalNotes))
        {
            sb.AppendLine(outline.ArchitecturalNotes).AppendLine();
        }

        if (outline.Challenges is { Count: > 0 })
        {
            sb.AppendLine($"--- BIDIRECTIONAL SPARRING & DEFENSE ({outline.Challenges.Count}) ---");
            for (int i = 0; i < outline.Challenges.Count; i++)
            {
                var ch = outline.Challenges[i];
                sb.AppendLine($"[{i + 1}] [{ch.Category.ToString().ToUpperInvariant()} / {ch.Severity.ToString().ToUpperInvariant()}] {ch.Description}");
            }
            sb.AppendLine();
        }

        if (outline.Alternatives is { Count: > 0 })
        {
            sb.AppendLine($"--- PROPOSED ARCHITECTURAL ALTERNATIVES ({outline.Alternatives.Count}) ---");
            for (int a = 0; a < outline.Alternatives.Count; a++)
            {
                var alt = outline.Alternatives[a];
                var recMarker = alt.IsRecommended ? " (RECOMMENDED)" : string.Empty;
                sb.AppendLine($"[Alternative {a + 1}{recMarker}]: {alt.Title}");
                sb.AppendLine($"  {alt.Description}");

                if (alt.TargetChanges is { Count: > 0 })
                {
                    sb.AppendLine("  Target Changes:");
                    for (int c = 0; c < alt.TargetChanges.Count; c++)
                    {
                        var tc = alt.TargetChanges[c];
                        sb.AppendLine($"    • [{tc.Action.ToString().ToUpperInvariant()}] {tc.FilePath} Target: {tc.TargetSymbol ?? "Symbol"}");
                        sb.AppendLine($"      Anchor : {tc.SearchAnchor}");
                        sb.AppendLine($"      Summary: {tc.Description}");
                    }
                }
                sb.AppendLine();
            }
        }

        return sb.ToString().TrimEnd();
    }

    private static string FormatSovereignFlowPlan(SovereignFlowResponse plan, StringBuilder sb)
    {
        sb.AppendLine("╔═══════════════════════════════════════════════════════════════════╗");
        sb.AppendLine($"║  TASK PLAN OVERVIEW  [GLOBAL DIFFICULTY: {plan.ChallengeLevel.ToString().ToUpperInvariant()}]");
        sb.AppendLine("╚═══════════════════════════════════════════════════════════════════╝");
        if (!string.IsNullOrWhiteSpace(plan.ArchitecturalNotes))
        {
            sb.AppendLine(plan.ArchitecturalNotes).AppendLine();
        }

        if (plan.Challenges is { Count: > 0 })
        {
            sb.AppendLine($"--- BIDIRECTIONAL SPARRING & DEFENSE ({plan.Challenges.Count}) ---");
            for (int i = 0; i < plan.Challenges.Count; i++)
            {
                var ch = plan.Challenges[i];
                sb.AppendLine($"[{i + 1}] [{ch.Category.ToString().ToUpperInvariant()}] {ch.Description}");
            }
            sb.AppendLine();
        }

        if (plan.FilesToCurate is { Count: > 0 })
        {
            int mutationIndex = 1;
            sb.AppendLine("--- TACTILE CURATION MUTATIONS ---");
            foreach (var file in plan.FilesToCurate)
            {
                sb.AppendLine(file.FilePath.Length > 0 ? $"File: {file.FilePath}" : $"{ChangeLane.ManualName} (no file)");

                foreach (var mutation in file.Mutations)
                {
                    string kindTag = mutation.Kind.HasValue ? $" [{mutation.Kind.Value.ToString().ToUpperInvariant()}]" : string.Empty;
                    sb.AppendLine($"  [{mutationIndex++}] {mutation.Action.ToString().ToUpperInvariant()}{kindTag} [DIFF: {mutation.ChallengeLevel.ToString().ToUpperInvariant()}] Target: {mutation.TargetSymbol ?? "Symbol"}");
                    sb.AppendLine($"      Anchor : {mutation.SearchAnchor}");
                    sb.AppendLine("      Replacement Snippet:");
                    if (!string.IsNullOrWhiteSpace(mutation.Description))
                    {
                        sb.AppendLine($"      Summary: {mutation.Description}");
                    }                    
                    using var reader = new StringReader(mutation.ReplacementCode ?? string.Empty);
                    string? line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        sb.AppendLine($"        | {line}");
                    }
                }
                sb.AppendLine();
            }
        }

        return sb.ToString().TrimEnd();
    }
}