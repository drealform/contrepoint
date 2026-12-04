using System;
using Riok.Mapperly.Abstractions;
using WonderBuild.Core.History;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.Staging.Services;

[Mapper]
public static partial class MutationOverlayMapper
{
    public static void ApplyOverlayToVertex(MutationOverlay overlay, IMutationVertexState vertex)
    {
        ArgumentNullException.ThrowIfNull(overlay);
        ArgumentNullException.ThrowIfNull(vertex);

        ApplyOverlayCore(overlay, vertex);
        vertex.State = overlay.State is MutationState.Active or MutationState.Copied
            ? MutationState.Pending
            : overlay.State;
    }

    [MapperIgnoreSource(nameof(MutationOverlay.ScopeId))]
    [MapperIgnoreSource(nameof(MutationOverlay.MutationId))]
    [MapperIgnoreSource(nameof(MutationOverlay.IsRejected))]
    private static partial void ApplyOverlayCore(MutationOverlay overlay, IMutationVertexState vertex);
}
