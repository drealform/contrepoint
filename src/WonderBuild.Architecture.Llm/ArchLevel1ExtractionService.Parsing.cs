using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Contracts.Workspace;
using WonderBuild.Architecture;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Orchestration;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Core.Prompts;
using WonderBuild.Core.Telemetry;

namespace WonderBuild.Architecture.Llm;

/// <summary>Reply parsing of <see cref="ArchLevel1ExtractionService"/>.</summary>
public sealed partial class ArchLevel1ExtractionService
{
    /// <summary>
    /// Reads the model's Level 1 answer. A full extraction needs at least one titled step; with
    /// <paramref name="allowNoStep"/> (Map the rest only, whose prompt allows no step for trivial files) an explicit
    /// empty step list is a valid answer too.
    /// </summary>
    internal static (ArchLevel1Draft? Draft, string? Error) ParseDraft(string? raw, bool allowNoStep = false)
    {
        if (!JsonExtraction.TryDeserializeBalancedJson<ArchLevel1DraftSchema>(
                raw ?? string.Empty, ArchStructuredLlmRunner.DraftJsonOptions, ScoreDraft, out var schema, out string? parseError))
        {
            return (null, $"The Level 1 flow could not be read: {parseError ?? "no flow JSON in the answer"}.");
        }

        if (allowNoStep && schema.Steps is { Count: 0 }) return (schema.ToDraft(), null);

        if (schema.Steps == null || !schema.Steps.Any(s => !string.IsNullOrWhiteSpace(s?.Title)))
        {
            return (null, "The Level 1 flow has no step: give at least one step with a title.");
        }

        return (schema.ToDraft(), null);
    }

    // A fragment without a step list scores 0 and is rejected; a full flow outscores a stray step object.
    private static int ScoreDraft(ArchLevel1DraftSchema draft) => draft.Steps == null ? 0 : draft.Steps.Count + 1;
}
