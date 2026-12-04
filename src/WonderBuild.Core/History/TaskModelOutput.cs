using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.History;

/// <summary>Whether a change the tool made alters what the model said, or only its form.</summary>
public enum ToolAdjustmentKind
{
    /// <summary>The result differs in substance from what the model produced (a dropped target, a changed action, a regenerated result).</summary>
    Meaning,

    /// <summary>Only the form changed (JSON repair, fences, quotes, whitespace); the content is what the model meant.</summary>
    Format
}

/// <summary>One change the tool made to what a model produced, decided where the change is made.</summary>
public sealed record ToolAdjustment(
    string Stage,
    ToolAdjustmentKind Kind,
    string Reason,
    string? TargetId = null,
    string? ScopeId = null)
{
    // Parameterless constructor for LiteDB BsonMapper & System.Text.Json
    public ToolAdjustment() : this(string.Empty, ToolAdjustmentKind.Format, string.Empty)
    {
    }

    /// <summary>
    /// Whether this adjustment concerns the given node. A null scope means the active plan (Phase 2 works on the
    /// active alternative and names targets by id alone).
    /// </summary>
    public bool Concerns(ScopedMutationId id, bool isActive) =>
        TargetId != null
        && string.Equals(TargetId, id.MutationId, StringComparison.OrdinalIgnoreCase)
        && (ScopeId == null ? isActive : string.Equals(ScopeId, id.ScopeId, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Text a model returned in one call, before the tool parsed or changed it.</summary>
public sealed record ModelOutputEntry(
    string Phase,
    string Content,
    string? Thinking = null,
    IReadOnlyList<string>? TargetIds = null)
{
    // Parameterless constructor for LiteDB BsonMapper & System.Text.Json
    public ModelOutputEntry() : this(string.Empty, string.Empty)
    {
    }
}

/// <summary>What the models produced for one Task and what the tool changed in it.</summary>
public sealed record TaskModelOutput(
    IReadOnlyList<ModelOutputEntry> Outputs,
    IReadOnlyList<ToolAdjustment> Adjustments)
{
    /// <summary>Raw text kept per call; longer output is cut (with a note) so one runaway answer cannot bloat history.</summary>
    public const int MaxContentChars = 200_000;
    public const int MaxThinkingChars = 50_000;
    public const int MaxEntries = 200;

    public static readonly TaskModelOutput Empty = new(Array.Empty<ModelOutputEntry>(), Array.Empty<ToolAdjustment>());

    // Parameterless constructor for LiteDB BsonMapper & System.Text.Json
    public TaskModelOutput() : this(Array.Empty<ModelOutputEntry>(), Array.Empty<ToolAdjustment>())
    {
    }

    public bool IsEmpty => Outputs.Count == 0 && Adjustments.Count == 0;

    /// <summary>The meaning changes for one node, in the order they were made.</summary>
    public IReadOnlyList<ToolAdjustment> MeaningChangesFor(ScopedMutationId id, bool isActive) =>
        Adjustments.Where(a => a.Kind == ToolAdjustmentKind.Meaning && a.Concerns(id, isActive)).ToList();

    /// <summary>The outputs that produced a node's code (Phase 2 calls naming it), oldest first.</summary>
    public IReadOnlyList<ModelOutputEntry> OutputsFor(string targetId) =>
        Outputs.Where(o => o.TargetIds?.Contains(targetId, StringComparer.OrdinalIgnoreCase) == true).ToList();

    public static string Cap(string? text, int maxChars) =>
        string.IsNullOrEmpty(text) || text.Length <= maxChars
            ? text ?? string.Empty
            : text[..maxChars] + $"\n… [cut: {text.Length - maxChars:N0} more characters not kept]";
}

/// <summary>
/// Streamed from the pipeline: a model's raw output and/or the tool's changes to it. The UI collects these per Task;
/// they never change the plan or the code themselves.
/// </summary>
public sealed record ModelOutputEvent(
    ModelOutputEntry? Output,
    IReadOnlyList<ToolAdjustment> Adjustments) : IStructuredPayload
{
    public static ModelOutputEvent Raw(string phase, string? content, string? thinking = null, IReadOnlyList<string>? targetIds = null) =>
        new(new ModelOutputEntry(
                phase,
                TaskModelOutput.Cap(content, TaskModelOutput.MaxContentChars),
                string.IsNullOrEmpty(thinking) ? null : TaskModelOutput.Cap(thinking, TaskModelOutput.MaxThinkingChars),
                targetIds),
            Array.Empty<ToolAdjustment>());

    public static ModelOutputEvent Changes(IReadOnlyList<ToolAdjustment> adjustments) => new(null, adjustments);

    public static ModelOutputEvent Change(ToolAdjustment adjustment) => new(null, new[] { adjustment });
}
