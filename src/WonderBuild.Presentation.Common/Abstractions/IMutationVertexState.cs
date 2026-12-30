using WonderBuild.Core.Models;

namespace WonderBuild.Presentation.Abstractions;

/// <summary>
/// Mutable-state contract for applying a persisted <see cref="Core.History.MutationOverlay"/>
/// onto a <see cref="ViewModels.Graph.MutationVertex"/>.
/// </summary>
public interface IMutationVertexState
{
    MutationAction Action { get; set; }
    string SearchAnchor { get; set; }
    string? ReplacementCode { get; set; }
    string? ErrorMessage { get; set; }
    MutationState State { get; set; }

    /// <summary>Applied by the user's word (Mark Done), not by the tool; see <see cref="Core.History.MutationOverlay.IsMarkedDone"/>.</summary>
    bool IsMarkedDone { get; set; }

    /// <summary>See <see cref="Core.History.MutationOverlay.ResumeStep"/>.</summary>
    int? ResumeStep { get; set; }

    /// <summary>The code the change replaces, as the editor found it; see <see cref="Core.History.MutationOverlay.ReplacedText"/>.</summary>
    string? ReplacedText { get; set; }
}
