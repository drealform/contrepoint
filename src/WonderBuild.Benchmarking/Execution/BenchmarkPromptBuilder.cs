using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using WonderBuild.Benchmarking.Models;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Orchestration.Pipelines;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Pipelines.Phases.Synthesis;
using WonderBuild.Core.Orchestration.PromptCache;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Benchmarking.Execution;

/// <summary>
/// Composes production-faithful prompts from a <see cref="BenchmarkFixture"/> using the live
/// <see cref="IPromptCatalog"/> and <see cref="PromptLayoutComposer"/>, without touching
/// <see cref="PromptCacheLedger"/> or the active workspace.
/// </summary>
public sealed class BenchmarkPromptBuilder
{
    private readonly IPromptCatalog _prompts;

    public BenchmarkPromptBuilder(IPromptCatalog prompts)
    {
        _prompts = prompts ?? throw new ArgumentNullException(nameof(prompts));
    }

    /// <summary>
    /// The prompt the app sends for this fixture. <paramref name="terminalPass"/> (change sets only) is the app's second,
    /// terminal planning pass, which the app runs after the first pass asked for files: no more files are loaded.
    /// </summary>
    public ComposedPrompt Build(BenchmarkFixture fixture, ModelProviderConfig profile, string? reasoningEffort, bool terminalPass = false)
    {
        ArgumentNullException.ThrowIfNull(fixture);
        ArgumentNullException.ThrowIfNull(profile);

        string systemInstruction = _prompts.Get(PromptIds.SystemInstruction);
        string knowledge = fixture.WorkspaceKnowledge ?? string.Empty;
        var ledger = new LedgerSnapshot(
            L0_SystemInstruction: systemInstruction,
            L1_WorkspaceKnowledge: knowledge);

        bool forcedTools = profile.UsesForcedToolChoice(reasoningEffort);
        bool sendSchemaInPrompt = profile.SendJsonSchemaInPrompt;

        return fixture.Category switch
        {
            BenchmarkCategory.Hydration => BuildHydration(fixture, ledger, forcedTools, sendSchemaInPrompt),
            BenchmarkCategory.PlanGoal => BuildPlanGoal(fixture, ledger, forcedTools, sendSchemaInPrompt),
            BenchmarkCategory.PlanChangeSet => BuildChangeSet(fixture, ledger, forcedTools, sendSchemaInPrompt, terminalPass),
            BenchmarkCategory.CodingSingle => BuildCodingSingle(fixture, ledger, forcedTools, sendSchemaInPrompt),
            BenchmarkCategory.CodingBatch => BuildCodingBatch(fixture, ledger, forcedTools, sendSchemaInPrompt),
            _ => throw new ArgumentOutOfRangeException(nameof(fixture), fixture.Category, "Unsupported benchmark category.")
        };
    }

    private ComposedPrompt BuildHydration(BenchmarkFixture fixture, LedgerSnapshot ledger, bool forcedTools, bool sendSchemaInPrompt)
    {
        string r0 = BuildOutlineContext(fixture, includeHydratedFiles: false);
        var runSegment = new RunSegment(R0_BaseContext: r0);
        var outputSpec = OrchestrationToolSpecs.RequestWorkspaceFiles(_prompts);
        var tail = new PhaseTail(
            UserPrompt: fixture.UserPrompt,
            TargetScope: _prompts.Get(PromptIds.TaskDiscoveryScope),
            OutputSpec: outputSpec);

        return PromptLayoutComposer.Compose(
            ledger, runSegment, tail,
            supportsForcedTools: forcedTools,
            phaseId: PipelinePhases.Discovery,
            phaseName: PipelinePhases.DiscoveryName,
            sendJsonSchemaInPrompt: sendSchemaInPrompt);
    }

    private ComposedPrompt BuildPlanGoal(BenchmarkFixture fixture, LedgerSnapshot ledger, bool forcedTools, bool sendSchemaInPrompt)
    {
        string r0 = BuildOutlineContext(fixture, includeHydratedFiles: false);
        var runSegment = new RunSegment(R0_BaseContext: r0);
        var tail = PlanDraftingPhase.BuildTail(_prompts, fixture.UserPrompt, attachments: null, fixture.IsQuickMode);

        return PromptLayoutComposer.Compose(
            ledger, runSegment, tail,
            supportsForcedTools: forcedTools,
            phaseId: PlanDraftingPhase.PhaseId,
            phaseName: PlanDraftingPhase.PhaseName,
            sendJsonSchemaInPrompt: sendSchemaInPrompt);
    }

    private ComposedPrompt BuildChangeSet(BenchmarkFixture fixture, LedgerSnapshot ledger, bool forcedTools, bool sendSchemaInPrompt, bool terminalPass)
    {
        string r0 = BuildOutlineContext(fixture, includeHydratedFiles: true);
        var runSegment = new RunSegment(R0_BaseContext: r0);
        var outputSpec = OrchestrationToolSpecs.SubmitChangeSet(_prompts);
        string directive = TaskPlanningPhase.BuildPlannerDirective(_prompts, fixture.IsQuickMode, isTerminalPass: terminalPass);
        if (fixture.HydratedFiles is { Count: > 0 })
        {
            string loadedList = string.Join(", ", fixture.HydratedFiles.Keys);
            directive += "\n\n" + _prompts.Format(PromptIds.TaskPlanningAlreadyLoaded, ("files", loadedList));
        }

        var tail = new PhaseTail(
            UserPrompt: fixture.UserPrompt,
            TargetScope: directive,
            OutputSpec: outputSpec);

        return PromptLayoutComposer.Compose(
            ledger, runSegment, tail,
            supportsForcedTools: forcedTools,
            phaseId: terminalPass ? PipelinePhases.PlanningPass2 : PipelinePhases.Planning,
            phaseName: terminalPass ? PipelinePhases.PlanningPass2Name : PipelinePhases.PlanningName,
            sendJsonSchemaInPrompt: sendSchemaInPrompt);
    }

    private ComposedPrompt BuildCodingSingle(BenchmarkFixture fixture, LedgerSnapshot ledger, bool forcedTools, bool sendSchemaInPrompt)
    {
        var targets = ConvertTargets(fixture);
        if (targets.Count == 0)
        {
            throw new InvalidOperationException($"CodingSingle fixture '{fixture.Id}' must define at least one synthesis target.");
        }

        var target = targets[0];
        var lookup = targets.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);

        string r0 = BuildOutlineContext(fixture, includeHydratedFiles: true);
        var runSegment = new RunSegment(R0_BaseContext: r0);
        string targetScope =
            $"{MutationSynthesisPromptFormatter.BuildSynthesizerPrompt(_prompts, PromptIds.TaskSynthesisRoleSingle)}\n\n" +
            $"Task Overview:\n{fixture.ArchitecturalNotes ?? string.Empty}\n\n" +
            MutationSynthesisPromptFormatter.FormatTargetBlock(_prompts, target, lookup);

        var outputSpec = OrchestrationToolSpecs.StageSynthesizedCode(_prompts);
        var tail = new PhaseTail(
            UserPrompt: fixture.UserPrompt,
            TargetScope: targetScope,
            OutputSpec: outputSpec);

        return PromptLayoutComposer.Compose(
            ledger, runSegment, tail,
            supportsForcedTools: forcedTools,
            phaseId: PipelinePhases.Synthesis,
            phaseName: $"{PipelinePhases.SynthesisName} ({target.Id})",
            sendJsonSchemaInPrompt: sendSchemaInPrompt);
    }

    private ComposedPrompt BuildCodingBatch(BenchmarkFixture fixture, LedgerSnapshot ledger, bool forcedTools, bool sendSchemaInPrompt)
    {
        var targets = ConvertTargets(fixture);
        if (targets.Count == 0)
        {
            throw new InvalidOperationException($"CodingBatch fixture '{fixture.Id}' must define synthesis targets.");
        }

        var lookup = targets.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);
        var sb = new StringBuilder();
        sb.AppendLine(MutationSynthesisPromptFormatter.BuildSynthesizerPrompt(_prompts, PromptIds.TaskSynthesisRoleBatch));
        sb.AppendLine();
        sb.AppendLine("Task Overview:");
        sb.AppendLine(fixture.ArchitecturalNotes ?? string.Empty);
        sb.AppendLine();
        foreach (var target in targets)
        {
            sb.AppendLine(MutationSynthesisPromptFormatter.FormatTargetBlock(_prompts, target, lookup));
            sb.AppendLine();
        }

        string r0 = BuildOutlineContext(fixture, includeHydratedFiles: true);
        var runSegment = new RunSegment(R0_BaseContext: r0);
        var outputSpec = OrchestrationToolSpecs.StageBatchSynthesizedCode(_prompts);
        var tail = new PhaseTail(
            UserPrompt: fixture.UserPrompt,
            TargetScope: sb.ToString().TrimEnd(),
            OutputSpec: outputSpec);

        return PromptLayoutComposer.Compose(
            ledger, runSegment, tail,
            supportsForcedTools: forcedTools,
            phaseId: PipelinePhases.Synthesis,
            phaseName: $"{PipelinePhases.SynthesisName} (Batch)",
            sendJsonSchemaInPrompt: sendSchemaInPrompt);
    }

    private static string BuildOutlineContext(BenchmarkFixture fixture, bool includeHydratedFiles)
    {
        var sb = new StringBuilder();

        if (fixture.FileInventory is { Count: > 0 })
        {
            sb.AppendLine("=== PROJECT FILE INVENTORY ===");
            foreach (string file in fixture.FileInventory)
            {
                sb.AppendLine(file);
            }
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(fixture.SymbolOutline))
        {
            sb.AppendLine("=== SYMBOL OUTLINE ===");
            sb.AppendLine(fixture.SymbolOutline.Trim());
            sb.AppendLine();
        }

        if (includeHydratedFiles && fixture.HydratedFiles is { Count: > 0 })
        {
            sb.AppendLine("=== HYDRATED FILES ===");
            foreach (var kv in fixture.HydratedFiles)
            {
                sb.AppendLine($"[File: {kv.Key}]");
                sb.AppendLine(kv.Value);
                sb.AppendLine();
            }
        }

        return sb.ToString().Trim();
    }

    private static List<TargetChangeItem> ConvertTargets(BenchmarkFixture fixture)
    {
        if (fixture.SynthesisTargets == null) return new List<TargetChangeItem>();

        return fixture.SynthesisTargets.Select((t, idx) => new TargetChangeItem(
            Id: t.Id,
            FilePath: t.FilePath,
            Description: t.Description,
            TargetSymbol: t.TargetSymbol,
            Action: t.Action,
            SearchAnchor: t.SearchAnchor,
            ExecutionOrder: idx + 1,
            DependsOn: t.DependsOn,
            Provides: t.Provides,
            Consumes: t.Consumes)).ToList();
    }
}
