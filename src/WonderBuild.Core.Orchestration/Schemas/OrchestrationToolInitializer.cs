using System;
using System.Collections.Generic;
using WonderBuild.Core.Context;
using WonderBuild.Core.Models;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Core.Orchestration.Schemas
{
    /// <summary>
    /// The orchestration tools (name, schema, description). Descriptions and output instructions are read from the
    /// prompt catalog each time a spec is built, so a reload reaches the next run.
    /// </summary>
    public static class OrchestrationToolSpecs
    {
        public const string RequestWorkspaceFilesTool = "request_workspace_files";
        public const string SubmitChangeSetTool = "submit_change_set";
        public const string StageSynthesizedCodeTool = "stage_synthesized_code";
        public const string StageBatchSynthesizedCodeTool = "stage_batch_synthesized_code";
        public const string SubmitTaskPlanTool = "submit_task_plan";

        public static StructuredOutputSpec RequestWorkspaceFiles(IPromptCatalog prompts) =>
            StructuredOutputSpec.FromCatalog(prompts, typeof(FileRequisitionSchema), RequestWorkspaceFilesTool, PromptIds.SystemToolRequestWorkspaceFiles);

        public static StructuredOutputSpec SubmitChangeSet(IPromptCatalog prompts) =>
            StructuredOutputSpec.FromCatalog(prompts, typeof(TaskOutlineSchema), SubmitChangeSetTool, PromptIds.SystemToolSubmitChangeSet);

        public static StructuredOutputSpec StageSynthesizedCode(IPromptCatalog prompts) =>
            StructuredOutputSpec.FromCatalog(prompts, typeof(MutationCodeResult), StageSynthesizedCodeTool, PromptIds.SystemToolStageSynthesizedCode);

        public static StructuredOutputSpec StageBatchSynthesizedCode(IPromptCatalog prompts) =>
            StructuredOutputSpec.FromCatalog(prompts, typeof(BatchMutationCodeResultSchema), StageBatchSynthesizedCodeTool, PromptIds.SystemToolStageBatchSynthesizedCode);

        public static StructuredOutputSpec SubmitTaskPlan(IPromptCatalog prompts) =>
            StructuredOutputSpec.FromCatalog(prompts, typeof(PlanDraftSchema), SubmitTaskPlanTool, PromptIds.SystemToolSubmitTaskPlan);

        /// <summary>Every tool, in the registry's order (the T0 manifest and every tool list send them in this order).</summary>
        public static IReadOnlyList<StructuredOutputSpec> All(IPromptCatalog prompts) => new[]
        {
            RequestWorkspaceFiles(prompts),
            SubmitChangeSet(prompts),
            StageSynthesizedCode(prompts),
            StageBatchSynthesizedCode(prompts),
            SubmitTaskPlan(prompts)
        };
    }

    /// <summary>Registers the orchestration tools in the unified tool registry.</summary>
    public static class OrchestrationToolInitializer
    {
        /// <summary>Registers every tool with the catalog's current descriptions; the catalog must be loaded.</summary>
        public static void Register(IPromptCatalog prompts)
        {
            ArgumentNullException.ThrowIfNull(prompts);
            UnifiedToolRegistry.RegisterSpecs(OrchestrationToolSpecs.All(prompts));
        }

        /// <summary>
        /// Builds every tool's schema once with placeholder descriptions and publishes nothing. Almost all of the first
        /// <see cref="Register"/>'s cost (~100 ms at startup) is one-time code and JSON-metadata warm-up, so running this
        /// on a worker before the prompts load leaves the real registration on the UI thread cheap.
        /// </summary>
        public static void WarmUp()
        {
            try
            {
                foreach (var spec in OrchestrationToolSpecs.All(PlaceholderCatalog.Instance))
                {
                    UnifiedToolRegistry.ConvertToGeminiResponseSchema(spec.Schema);
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "[Tools] Tool schema warm-up skipped.");
            }
        }

        private sealed class PlaceholderCatalog : IPromptCatalog
        {
            public static readonly PlaceholderCatalog Instance = new();

            public bool IsLoaded => true;
            public string Get(string id) => id;
            public string Format(string id, params (string Name, string Value)[] values) => id;
            public event EventHandler? Reloaded { add { } remove { } }
        }
    }

    /// <summary>
    /// Keeps the unified tool registry in step with the prompt catalog: registers the tools when the catalog is (or
    /// becomes) loaded and again after every reload, so the next request sends the edited descriptions.
    /// </summary>
    public sealed class OrchestrationToolRegistration : IDisposable
    {
        private readonly IPromptCatalog _prompts;
        private bool _disposed;

        public OrchestrationToolRegistration(IPromptCatalog prompts)
        {
            _prompts = prompts ?? throw new ArgumentNullException(nameof(prompts));
            _prompts.Reloaded += OnReloaded;
            if (_prompts.IsLoaded) OrchestrationToolInitializer.Register(_prompts);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _prompts.Reloaded -= OnReloaded;
        }

        private void OnReloaded(object? sender, EventArgs e) => OrchestrationToolInitializer.Register(_prompts);
    }
}
