using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Level0;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Architecture.Llm;

/// <summary>
/// The Refine Subsystems answer (a JSON reply, never a registered tool): subsystem groups and optional subsystem renames.
/// Field descriptions come from schema.md (<c>schema.arch.refine.*</c>). <see cref="ArchSubsystemGrouping.ApplyRefinement"/>
/// validates it against the record.
/// </summary>
public sealed record ArchRefineDraftSchema(
    [property: JsonPropertyName("groups"), SchemaPrompt(PromptIds.SchemaArchRefineGroups)]
    IReadOnlyList<ArchRefineGroupSchema>? Groups,
    [property: JsonPropertyName("renames"), SchemaPrompt(PromptIds.SchemaArchRefineRenames)]
    IReadOnlyList<ArchRefineRenameSchema>? Renames = null)
{
    public IReadOnlyList<ArchGroupProposal> ToGroupProposals() =>
        (Groups ?? Array.Empty<ArchRefineGroupSchema>())
            .Where(g => g != null)
            .Select(g => new ArchGroupProposal(g.Title ?? string.Empty, g.Summary, g.MemberIds ?? Array.Empty<string>()))
            .ToList();

    public IReadOnlyList<ArchSubsystemRenameProposal> ToRenameProposals() =>
        (Renames ?? Array.Empty<ArchRefineRenameSchema>())
            .Where(r => r != null)
            .Select(r => new ArchSubsystemRenameProposal(r.Id ?? string.Empty, r.Title, r.Summary))
            .ToList();
}

public sealed record ArchRefineGroupSchema(
    [property: JsonPropertyName("title"), SchemaPrompt(PromptIds.SchemaArchRefineGroupTitle)]
    string Title,
    [property: JsonPropertyName("summary"), SchemaPrompt(PromptIds.SchemaArchRefineGroupSummary)]
    string? Summary,
    [property: JsonPropertyName("memberIds"), SchemaPrompt(PromptIds.SchemaArchRefineGroupMembers)]
    IReadOnlyList<string>? MemberIds);

public sealed record ArchRefineRenameSchema(
    [property: JsonPropertyName("id"), SchemaPrompt(PromptIds.SchemaArchRefineRenameId)]
    string Id,
    [property: JsonPropertyName("title"), SchemaPrompt(PromptIds.SchemaArchRefineRenameTitle)]
    string? Title = null,
    [property: JsonPropertyName("summary"), SchemaPrompt(PromptIds.SchemaArchRefineRenameSummary)]
    string? Summary = null);
