using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Architecture.Llm;

/// <summary>
/// The Level 1 extraction's answer (a JSON reply, never a registered tool): the subsystem's behavioral steps, the edges
/// between them and the portals to other subsystems. Field descriptions come from schema.md (<c>schema.arch.*</c>).
/// <see cref="ToDraft"/> skips null array entries (a model may emit them) and turns it into the <see cref="ArchLevel1Draft"/> that <see cref="ArchAnchorValidator"/> grounds.
/// </summary>
public sealed record ArchLevel1DraftSchema(
    [property: JsonPropertyName("steps"), SchemaPrompt(PromptIds.SchemaArchSteps)]
    IReadOnlyList<ArchStepDraftSchema>? Steps,
    [property: JsonPropertyName("edges"), SchemaPrompt(PromptIds.SchemaArchEdges)]
    IReadOnlyList<ArchEdgeDraftSchema>? Edges,
    [property: JsonPropertyName("portals"), SchemaPrompt(PromptIds.SchemaArchPortals)]
    IReadOnlyList<ArchPortalDraftSchema>? Portals = null,
    [property: JsonPropertyName("mainFlow"), SchemaPrompt(PromptIds.SchemaArchMainFlow)]
    string? MainFlow = null)
{
    public ArchLevel1Draft ToDraft() => new(
        (Steps ?? Array.Empty<ArchStepDraftSchema>()).OfType<ArchStepDraftSchema>().Select(s => new ArchStepDraft(
            s.Id,
            s.Title,
            s.BehaviorSummary,
            s.Kind.ToString(),
            (s.Anchors ?? Array.Empty<ArchAnchorDraftSchema>()).OfType<ArchAnchorDraftSchema>().Select(a => new ArchAnchorDraft(a.RelativeFilePath, a.SymbolPath)).ToList(),
            s.InvariantNote,
            s.Flow,
            s.RoomHint)).ToList(),
        (Edges ?? Array.Empty<ArchEdgeDraftSchema>()).OfType<ArchEdgeDraftSchema>().Select(e => new ArchStepEdgeDraft(
            e.SourceStepId, e.TargetStepId, e.ConditionLabel, e.IsErrorBranch, e.RunsInParallel)).ToList(),
        (Portals ?? Array.Empty<ArchPortalDraftSchema>()).OfType<ArchPortalDraftSchema>().Select(p => new ArchExternalPortalDraft(
            p.TargetSubsystemId, p.TargetStepId, p.Label, p.IsIncoming, p.FromStepId)).ToList(),
        MainFlow);
}

public sealed record ArchStepDraftSchema(
    [property: JsonPropertyName("id"), SchemaPrompt(PromptIds.SchemaArchStepId)]
    string Id,
    [property: JsonPropertyName("title"), SchemaPrompt(PromptIds.SchemaArchStepTitle)]
    string Title,
    [property: JsonPropertyName("behaviorSummary"), SchemaPrompt(PromptIds.SchemaArchStepSummary)]
    string BehaviorSummary,
    [property: JsonPropertyName("kind"), SchemaPrompt(PromptIds.SchemaArchStepKind)]
    ArchDraftStepKind Kind,
    [property: JsonPropertyName("anchors"), SchemaPrompt(PromptIds.SchemaArchStepAnchors)]
    IReadOnlyList<ArchAnchorDraftSchema>? Anchors,
    [property: JsonPropertyName("invariantNote"), SchemaPrompt(PromptIds.SchemaArchStepInvariant)]
    string? InvariantNote = null,
    [property: JsonPropertyName("flow"), SchemaPrompt(PromptIds.SchemaArchStepFlow)]
    string? Flow = null,
    [property: JsonPropertyName("roomHint"), SchemaPrompt(PromptIds.SchemaArchStepRoomHint)]
    string? RoomHint = null);

public sealed record ArchAnchorDraftSchema(
    [property: JsonPropertyName("relativeFilePath"), SchemaPrompt(PromptIds.SchemaArchAnchorFile)]
    string RelativeFilePath,
    [property: JsonPropertyName("symbolPath"), SchemaPrompt(PromptIds.SchemaArchAnchorSymbol)]
    string SymbolPath);

public sealed record ArchEdgeDraftSchema(
    [property: JsonPropertyName("sourceStepId"), SchemaPrompt(PromptIds.SchemaArchEdgeSource)]
    string SourceStepId,
    [property: JsonPropertyName("targetStepId"), SchemaPrompt(PromptIds.SchemaArchEdgeTarget)]
    string TargetStepId,
    [property: JsonPropertyName("conditionLabel"), SchemaPrompt(PromptIds.SchemaArchEdgeCondition)]
    string? ConditionLabel = null,
    [property: JsonPropertyName("isErrorBranch"), SchemaPrompt(PromptIds.SchemaArchEdgeError)]
    bool IsErrorBranch = false,
    [property: JsonPropertyName("runsInParallel"), SchemaPrompt(PromptIds.SchemaArchEdgeParallel)]
    bool RunsInParallel = false);

public sealed record ArchPortalDraftSchema(
    [property: JsonPropertyName("targetSubsystemId"), SchemaPrompt(PromptIds.SchemaArchPortalSubsystem)]
    string TargetSubsystemId,
    [property: JsonPropertyName("targetStepId"), SchemaPrompt(PromptIds.SchemaArchPortalStep)]
    string? TargetStepId,
    [property: JsonPropertyName("label"), SchemaPrompt(PromptIds.SchemaArchPortalLabel)]
    string Label,
    [property: JsonPropertyName("isIncoming"), SchemaPrompt(PromptIds.SchemaArchPortalIncoming)]
    bool IsIncoming = false,
    [property: JsonPropertyName("fromStepId"), SchemaPrompt(PromptIds.SchemaArchPortalFromStep)]
    string? FromStepId = null);

/// <summary>The step kinds the model may give, read strictly: an unknown kind fails the parse and is sent back once.</summary>
[JsonConverter(typeof(StrictEnumConverter<ArchDraftStepKind>))]
public enum ArchDraftStepKind
{
    Step,
    Decision,
    Boundary,
    ErrorHandler
}
