using System.Collections.Generic;
using WonderBuild.Core.Models;

namespace WonderBuild.Presentation.Abstractions;

/// <summary>
/// Projection contract for <see cref="ViewModels.Graph.MutationVertex"/>.
/// Exposes the subset of properties needed to map the viewmodel into domain and snapshot models.
/// </summary>
public interface IMutationVertexProjection
{
    string Id { get; }
    string ScopeId { get; }
    ScopedMutationId ScopedId { get; }
    string FilePath { get; }
    string TargetSymbol { get; }

    /// <summary>What the change is for, in the model's words; can be empty.</summary>
    string Description { get; }

    MutationAction Action { get; }
    bool ReplacesEntireSymbol { get; }
    bool IsFileLevel { get; }
    string SearchAnchor { get; }
    string? ReplacementCode { get; }
    IReadOnlyList<string> DependsOn { get; }
    MutationState State { get; }
    string? ErrorMessage { get; }
    string? ValidationWarning { get; }
    bool IsLoaded { get; }
    bool IsRejected { get; }

    /// <summary>Applied by the user's word (Mark Done), not by the tool.</summary>
    bool IsMarkedDone { get; }

    /// <summary>The step of a Manual change the user marked to continue from (1-based); null when none is.</summary>
    int? ResumeStep { get; }

    /// <summary>The code the change replaces, as the editor found it when it located or applied it; null until then.</summary>
    string? ReplacedText { get; }
}
