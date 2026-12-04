using System.Linq;
using System.Text;
using WonderBuild.Core.History;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Pipelines.Phases;

namespace WonderBuild.Presentation.Staging.Services;

/// <summary>
/// The text behind a node's "view raw" link: the tool's changes to it, then what the model returned for it (code calls
/// first, then the plan it came from), each with the model's thinking when there was any.
/// </summary>
public static class RawOutputReport
{
    public static string Build(TaskModelOutput output, ScopedMutationId targetId, bool isActive)
    {
        var text = new StringBuilder();

        var changes = output.Adjustments.Where(a => a.Concerns(targetId, isActive)).ToList();
        text.AppendLine(changes.Count == 0 ? "TOOL CHANGES: none" : "TOOL CHANGES:");
        foreach (var change in changes)
        {
            text.AppendLine($"  [{change.Kind}] {change.Stage}: {change.Reason}");
        }

        var codeCalls = output.OutputsFor(targetId.MutationId);
        if (codeCalls.Count == 0)
        {
            text.AppendLine().AppendLine("(No code-generation output was kept for this node.)");
        }

        foreach (var entry in codeCalls.Concat(output.Outputs.Where(o => o.Phase == ModelOutputRecording.PlanStage)))
        {
            string batch = entry.TargetIds is { Count: > 1 } ids ? $" (one call for: {string.Join(", ", ids)})" : string.Empty;
            text.AppendLine().AppendLine($"===== {entry.Phase}{batch} =====");
            if (!string.IsNullOrWhiteSpace(entry.Thinking))
            {
                text.AppendLine("--- thinking ---").AppendLine(entry.Thinking).AppendLine("--- answer ---");
            }

            text.AppendLine(entry.Content);
        }

        return text.ToString();
    }
}
