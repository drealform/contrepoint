using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.Pipelines;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Core.Models;

namespace WonderBuild.Presentation.Staging.Services;

/// <summary>Where <see cref="StagingPayloadDispatcher"/> puts a payload: one task's staging session.</summary>
public interface IStagingPayloadTarget
{
    void MountDraftChangeSetRoot(DraftChangeSetRootPayload draft);
    void BuildInitialGraph(ChangeSet plan);
    void RecordModelOutput(WonderBuild.Core.History.ModelOutputEvent modelEvent, string? scopeId = null);
    void UpdateMutationResult(MutationCodeResult result);
}

/// <summary>
/// Unpacks structured LLM payloads and dispatches them to the staging orchestrator.
/// </summary>
public static class StagingPayloadDispatcher
{
    /// <param name="isOutsideScope">
    /// The run's scope test for a target file (true = outside the scope it was given); null when it had no scope. The
    /// change set records the target files it flags (<see cref="ChangeSet.OutOfScopeFiles"/>), which the graph marks.
    /// </param>
    public static ChangeSet? Dispatch(
        IStructuredPayload payload,
        IStagingPayloadTarget coordinator,
        IReadOnlyList<string>? hydratedFiles = null,
        IReadOnlyList<KeptChatHandle>? keptChats = null,
        Func<string, bool>? isOutsideScope = null)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(coordinator);

        switch (payload)
        {
            case DraftChangeSetRootPayload draft:
                coordinator.MountDraftChangeSetRoot(draft);
                return null;

            case TaskOutlineSchema outline:
                var plan = ChangeSetMapper.ToDomain(outline);
                if (hydratedFiles is { Count: > 0 })
                {
                    plan = plan with { HydratedFiles = hydratedFiles };
                }
                if (keptChats is { Count: > 0 })
                {
                    plan = plan with { KeptChats = keptChats.ToArray() };
                }
                if (isOutsideScope != null)
                {
                    var outside = plan.DirectTargets
                        .Concat(plan.Alternatives.SelectMany(a => a.Targets ?? (IReadOnlyList<MutationTarget>)Array.Empty<MutationTarget>()))
                        .Select(t => t.FilePath)
                        .Where(f => !string.IsNullOrWhiteSpace(f) && isOutsideScope(f))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    plan = plan with { OutOfScopeFiles = outside };
                }
                coordinator.BuildInitialGraph(plan);
                return plan;

            case WonderBuild.Core.History.ModelOutputEvent modelOutput:
                coordinator.RecordModelOutput(modelOutput);
                return null;

            case MutationCodeResult single:
                coordinator.UpdateMutationResult(single);
                return null;

            case BatchMutationCodeResultSchema batch when batch.Mutations != null:
                foreach (var mutation in batch.Mutations)
                {
                    coordinator.UpdateMutationResult(mutation);
                }
                return null;

            case SovereignFlowResponse flow when flow.FilesToCurate != null:
                foreach (var file in flow.FilesToCurate)
                {
                    foreach (var mutation in file.Mutations)
                    {
                        if (mutation.Action.NeedsNoCode() ||!string.IsNullOrEmpty(mutation.ReplacementCode))
                        {
                            coordinator.UpdateMutationResult(new MutationCodeResult(
                                TargetId: mutation.Id,
                                ReplacementCode: mutation.ReplacementCode ?? string.Empty,
                                SearchAnchor: mutation.SearchAnchor,
                                Warning: mutation.Warning
                            ));
                        }
                    }
                }
                return null;

            default:
                return null;
        }
    }
}