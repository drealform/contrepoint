using System;
using System.Threading.Tasks;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// What <see cref="CorrectionPassService"/> needs from the prompt pipeline: when a task starts and when its change set
/// is materialized, whether a run is active, and a way to submit the follow-up prompt.
/// <see cref="PromptPipelineCoordinator"/> implements it.
/// </summary>
public interface ICorrectionPipeline
{
    event Action<TaskStartInfo>? TaskStarting;
    event Action<ChangeSet, string>? ChangeSetMaterialized;

    bool IsGenerating { get; }

    /// <summary>
    /// Runs <paramref name="promptText"/> as a new <paramref name="promptType"/> prompt, whatever mode the prompt toggle
    /// shows. Returns false when refused (connection lost, another run active, or session switch cancelled).
    /// </summary>
    Task<bool> ExecuteAsync(string promptText, PromptType promptType);
}
