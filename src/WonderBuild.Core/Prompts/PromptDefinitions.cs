using System;
using System.Collections.Generic;
using System.Linq;

namespace WonderBuild.Core.Prompts;

/// <summary>A prompt the app uses: its id, the file it lives in and the placeholders its text must contain.</summary>
public sealed record PromptDefinition(string Id, string FileName, IReadOnlyList<string> Placeholders);

/// <summary>Every prompt the app uses. Only these ids are read from the prompt files, and only these placeholders filled in.</summary>
public static class PromptDefinitions
{
    public const string SystemFile = "system.md";
    public const string TaskFile = "task.md";
    public const string PlanFile = "plan.md";
    public const string AskFile = "ask.md";
    public const string SchemaFile = "schema.md";

    public static IReadOnlyList<string> FileNames { get; } = new[] { SystemFile, TaskFile, PlanFile, AskFile, SchemaFile };

    public static IReadOnlyList<PromptDefinition> All { get; } = new[]
    {
        Define(PromptIds.SystemInstruction, SystemFile),
        Define(PromptIds.SystemOutputTool, SystemFile, "tool_name"),
        Define(PromptIds.SystemOutputJson, SystemFile),
        Define(PromptIds.SystemOutputJsonEscaping, SystemFile),
        Define(PromptIds.SystemToolRequestWorkspaceFiles, SystemFile),
        Define(PromptIds.SystemToolSubmitChangeSet, SystemFile),
        Define(PromptIds.SystemToolStageSynthesizedCode, SystemFile),
        Define(PromptIds.SystemToolStageBatchSynthesizedCode, SystemFile),
        Define(PromptIds.SystemToolSubmitTaskPlan, SystemFile),

        Define(PromptIds.TaskDiscoveryScope, TaskFile),
        Define(PromptIds.TaskDiscoveryProblems, TaskFile),
        Define(PromptIds.TaskPlanningRole, TaskFile),
        Define(PromptIds.TaskPlanningQuick, TaskFile),
        Define(PromptIds.TaskPlanningRules, TaskFile),
        Define(PromptIds.TaskPlanningTerminal, TaskFile),
        Define(PromptIds.TaskPlanningAlreadyLoaded, TaskFile, "files"),
        Define(PromptIds.TaskPlanningScope, TaskFile, "scope"),
        Define(PromptIds.TaskSynthesisRoleSingle, TaskFile),
        Define(PromptIds.TaskSynthesisRoleBatch, TaskFile),
        Define(PromptIds.TaskSynthesisRules, TaskFile),
        Define(PromptIds.TaskSynthesisRejected, TaskFile, "reason"),
        Define(PromptIds.TaskSynthesisPrerequisiteCode, TaskFile, "code"),
        Define(PromptIds.TaskSynthesisPlannedCallers, TaskFile, "callers"),
        Define(PromptIds.TaskSynthesisContinueChat, TaskFile),
        Define(PromptIds.TaskActionInsertBefore, TaskFile),
        Define(PromptIds.TaskActionReplaceBlock, TaskFile),
        Define(PromptIds.TaskActionDeleteBlock, TaskFile),
        Define(PromptIds.TaskActionReplaceSymbol, TaskFile, "symbol"),
        Define(PromptIds.TaskActionDeleteSymbol, TaskFile),
        Define(PromptIds.TaskActionCreateFile, TaskFile, "path"),
        Define(PromptIds.TaskActionReplaceFile, TaskFile, "path"),
        Define(PromptIds.TaskActionDeleteFile, TaskFile),
        Define(PromptIds.TaskActionManual, TaskFile),
        Define(PromptIds.TaskCorrectionIntro, TaskFile),
        Define(PromptIds.TaskCorrectionPrevious, TaskFile),
        Define(PromptIds.TaskCorrectionErrors, TaskFile),
        Define(PromptIds.BugDiscovery, TaskFile),
        Define(PromptIds.BugPlanning, TaskFile),
        Define(PromptIds.BugSynthesis, TaskFile),
        Define(PromptIds.BugCorrection, TaskFile),
        Define(PromptIds.TaskCraftPlanning, TaskFile),
        Define(PromptIds.TaskCraftSynthesis, TaskFile),
        Define(PromptIds.TaskCraftCorrection, TaskFile),

        Define(PromptIds.PlanRole, PlanFile),
        Define(PromptIds.PlanQuick, PlanFile),
        Define(PromptIds.PlanRules, PlanFile, "max_files_per_task", "max_tasks"),
        Define(PromptIds.PlanRulesDirection, PlanFile),
        Define(PromptIds.PlanRulesExact, PlanFile),
        Define(PromptIds.PlanDiscoveryScope, PlanFile),
        Define(PromptIds.PlanCraft, PlanFile),
        Define(PromptIds.PlanRevisionIntro, PlanFile),
        Define(PromptIds.PlanRevisionPinned, PlanFile, "ids"),
        Define(PromptIds.PlanRevisionNotes, PlanFile),
        Define(PromptIds.PlanRevisionCurrent, PlanFile),
        Define(PromptIds.PlanRetry, PlanFile, "error"),

        Define(PromptIds.AskConsultAsk, AskFile),
        Define(PromptIds.AskConsultBug, AskFile),
        Define(PromptIds.AskConsultQuick, AskFile),
        Define(PromptIds.AskQuickInstruction, AskFile),
        Define(PromptIds.AskDiscoveryScope, AskFile),
        Define(PromptIds.AskContinueChat, AskFile),
        Define(PromptIds.AskJournalCompact, AskFile),
        Define(PromptIds.AskCommitMessage, AskFile),
        Define(PromptIds.AskArchitectureExtract, AskFile),
        Define(PromptIds.AskArchitectureOutlineTrimmed, AskFile, "budget", "reduced", "names"),
        Define(PromptIds.AskArchitectureFlows, AskFile, "files"),
        Define(PromptIds.AskArchitectureRest, AskFile, "steps"),
        Define(PromptIds.AskArchitectureFocus, AskFile, "focus"),
        Define(PromptIds.AskArchitectureRoom, AskFile, "step", "stepId", "flow", "summary", "steps"),
        Define(PromptIds.AskArchitectureRoomRemap, AskFile, "room", "steps", "others"),
        Define(PromptIds.AskArchitectureRetry, AskFile, "error"),
        Define(PromptIds.AskArchitectureRefine, AskFile),
        Define(PromptIds.AskArchitectureRefineRetry, AskFile, "error"),
        Define(PromptIds.AskBenchmarkJudge, AskFile),

        Define(PromptIds.SchemaDiscoveryIntent, SchemaFile),
        Define(PromptIds.SchemaDiscoveryRequiredFiles, SchemaFile),
        Define(PromptIds.SchemaDiscoveryUsageSymbols, SchemaFile),
        Define(PromptIds.SchemaChangeSetMissingFiles, SchemaFile),
        Define(PromptIds.SchemaChangeSetNotes, SchemaFile),
        Define(PromptIds.SchemaChangeSetRisks, SchemaFile),
        Define(PromptIds.SchemaMutationId, SchemaFile),
        Define(PromptIds.SchemaMutationPath, SchemaFile),
        Define(PromptIds.SchemaMutationDesc, SchemaFile),
        Define(PromptIds.SchemaMutationSymbol, SchemaFile),
        Define(PromptIds.SchemaMutationAction, SchemaFile),
        Define(PromptIds.SchemaMutationAnchor, SchemaFile),
        Define(PromptIds.SchemaMutationLevel, SchemaFile),
        Define(PromptIds.SchemaMutationKind, SchemaFile),
        Define(PromptIds.SchemaMutationNeeds, SchemaFile),
        Define(PromptIds.SchemaMutationProvides, SchemaFile),
        Define(PromptIds.SchemaMutationConsumes, SchemaFile),
        Define(PromptIds.SchemaSynthesisMissingFiles, SchemaFile),
        Define(PromptIds.SchemaPlanLevel, SchemaFile),
        Define(PromptIds.SchemaPlanNotes, SchemaFile),
        Define(PromptIds.SchemaPlanRisks, SchemaFile),
        Define(PromptIds.SchemaPlanTasks, SchemaFile),
        Define(PromptIds.SchemaPlanRiskDescription, SchemaFile),
        Define(PromptIds.SchemaPlanTaskId, SchemaFile),
        Define(PromptIds.SchemaPlanTaskTitle, SchemaFile),
        Define(PromptIds.SchemaPlanTaskPrompt, SchemaFile),
        Define(PromptIds.SchemaPlanTaskFiles, SchemaFile),
        Define(PromptIds.SchemaPlanTaskNeeds, SchemaFile),
        Define(PromptIds.SchemaPlanTaskLevel, SchemaFile),
        Define(PromptIds.SchemaPlanTaskCreates, SchemaFile),
        Define(PromptIds.SchemaPlanTaskCheck, SchemaFile),
        Define(PromptIds.SchemaArchSteps, SchemaFile),
        Define(PromptIds.SchemaArchEdges, SchemaFile),
        Define(PromptIds.SchemaArchPortals, SchemaFile),
        Define(PromptIds.SchemaArchStepId, SchemaFile),
        Define(PromptIds.SchemaArchStepTitle, SchemaFile),
        Define(PromptIds.SchemaArchStepSummary, SchemaFile),
        Define(PromptIds.SchemaArchStepKind, SchemaFile),
        Define(PromptIds.SchemaArchStepAnchors, SchemaFile),
        Define(PromptIds.SchemaArchStepInvariant, SchemaFile),
        Define(PromptIds.SchemaArchStepFlow, SchemaFile),
        Define(PromptIds.SchemaArchStepRoomHint, SchemaFile),
        Define(PromptIds.SchemaArchMainFlow, SchemaFile),
        Define(PromptIds.SchemaArchPortalFromStep, SchemaFile),
        Define(PromptIds.SchemaArchAnchorFile, SchemaFile),
        Define(PromptIds.SchemaArchAnchorSymbol, SchemaFile),
        Define(PromptIds.SchemaArchEdgeSource, SchemaFile),
        Define(PromptIds.SchemaArchEdgeTarget, SchemaFile),
        Define(PromptIds.SchemaArchEdgeCondition, SchemaFile),
        Define(PromptIds.SchemaArchEdgeError, SchemaFile),
        Define(PromptIds.SchemaArchEdgeParallel, SchemaFile),
        Define(PromptIds.SchemaArchPortalSubsystem, SchemaFile),
        Define(PromptIds.SchemaArchPortalStep, SchemaFile),
        Define(PromptIds.SchemaArchPortalLabel, SchemaFile),
        Define(PromptIds.SchemaArchPortalIncoming, SchemaFile),
        Define(PromptIds.SchemaArchRefineGroups, SchemaFile),
        Define(PromptIds.SchemaArchRefineRenames, SchemaFile),
        Define(PromptIds.SchemaArchRefineGroupTitle, SchemaFile),
        Define(PromptIds.SchemaArchRefineGroupSummary, SchemaFile),
        Define(PromptIds.SchemaArchRefineGroupMembers, SchemaFile),
        Define(PromptIds.SchemaArchRefineRenameId, SchemaFile),
        Define(PromptIds.SchemaArchRefineRenameTitle, SchemaFile),
        Define(PromptIds.SchemaArchRefineRenameSummary, SchemaFile),
        Define(PromptIds.SchemaBenchmarkCriteria, SchemaFile),
        Define(PromptIds.SchemaBenchmarkDriftFlags, SchemaFile),
        Define(PromptIds.SchemaBenchmarkSummary, SchemaFile),
        Define(PromptIds.SchemaBenchmarkCriterionId, SchemaFile),
        Define(PromptIds.SchemaBenchmarkCriterionVerdict, SchemaFile),
        Define(PromptIds.SchemaBenchmarkCriterionReason, SchemaFile),
    };

    private static readonly Dictionary<string, PromptDefinition> _byId = All.ToDictionary(d => d.Id, StringComparer.Ordinal);

    public static PromptDefinition? Find(string id) => _byId.GetValueOrDefault(id);

    public static PromptDefinition Require(string id) =>
        _byId.TryGetValue(id, out var definition)
            ? definition
            : throw new KeyNotFoundException($"'{id}' is not a defined prompt id.");

    private static PromptDefinition Define(string id, string fileName, params string[] placeholders) => new(id, fileName, placeholders);
}
