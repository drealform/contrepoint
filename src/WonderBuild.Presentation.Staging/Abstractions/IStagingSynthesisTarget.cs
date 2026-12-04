using WonderBuild.Core.History;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.Staging.Abstractions;

/// <summary>
/// The one staging session a synthesis (a retried change, missing code, an alternative branch) writes its results to:
/// the session whose graph the user acted on, shown or not (step 2.4).
/// </summary>
public interface IStagingSynthesisTarget
{
    IMutationQueueStore QueueStore { get; }

    void UpdateMutationResult(MutationCodeResult result);

    void MarkMutationError(ScopedMutationId scopedId, string errorMessage);

    void RecordModelOutput(ModelOutputEvent modelEvent, string? scopeId = null);

    /// <summary>A retry generated <paramref name="scopedId"/> from <paramref name="text"/>: the change's own baseline from now on.</summary>
    void StoreChangeBaseline(ScopedMutationId scopedId, string filePath, string text);
}
