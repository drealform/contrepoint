using System;
using Riok.Mapperly.Abstractions;
using WonderBuild.Core.History;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.Staging.Services;

[Mapper]
public static partial class MutationVertexMapper
{
    /// <summary>The change as history keeps it, with how it ended: applied, marked done, rejected.</summary>
    public static MutationOverlay ToOverlay(this IMutationVertexProjection vertex)
    {
        ArgumentNullException.ThrowIfNull(vertex);
        return MapToOverlay(vertex);
    }

    public static MutationItemState ToDomainItem(this IMutationVertexProjection vertex, int sequence)
    {
        ArgumentNullException.ThrowIfNull(vertex);

        return MapToDomainItemCore(vertex, sequence);
    }

    [MapProperty(nameof(IMutationVertexProjection.Id), nameof(MutationOverlay.MutationId))]
    [MapProperty(nameof(IMutationVertexProjection.ScopeId), nameof(MutationOverlay.ScopeId))]
    [MapperIgnoreSource(nameof(IMutationVertexProjection.ScopedId))]
    [MapperIgnoreSource(nameof(IMutationVertexProjection.FilePath))]
    [MapperIgnoreSource(nameof(IMutationVertexProjection.TargetSymbol))]
    [MapperIgnoreSource(nameof(IMutationVertexProjection.Description))]
    [MapperIgnoreSource(nameof(IMutationVertexProjection.ReplacesEntireSymbol))]
    [MapperIgnoreSource(nameof(IMutationVertexProjection.IsFileLevel))]
    [MapperIgnoreSource(nameof(IMutationVertexProjection.DependsOn))]
    [MapperIgnoreSource(nameof(IMutationVertexProjection.IsLoaded))]
    [MapperIgnoreSource(nameof(IMutationVertexProjection.ValidationWarning))]
    private static partial MutationOverlay MapToOverlay(IMutationVertexProjection vertex);

    [MapperIgnoreSource(nameof(IMutationVertexProjection.Id))]
    [MapperIgnoreSource(nameof(IMutationVertexProjection.ScopeId))]
    [MapperIgnoreSource(nameof(IMutationVertexProjection.State))]
    [MapperIgnoreSource(nameof(IMutationVertexProjection.ErrorMessage))]
    [MapperIgnoreSource(nameof(IMutationVertexProjection.IsLoaded))]
    [MapperIgnoreSource(nameof(IMutationVertexProjection.IsRejected))]
    [MapperIgnoreSource(nameof(IMutationVertexProjection.IsMarkedDone))]
    [MapperIgnoreSource(nameof(IMutationVertexProjection.ResumeStep))]
    [MapperIgnoreSource(nameof(IMutationVertexProjection.ValidationWarning))]
    [MapPropertyFromSource(nameof(MutationItemState.State), Use = nameof(MapLifecycleState))]
    [MapperIgnoreTarget(nameof(MutationItemState.IsManuallyOverridden))]
    [MapperIgnoreTarget(nameof(MutationItemState.CurrentArmSessionToken))]
    [MapperIgnoreTarget(nameof(MutationItemState.IsBlockedByDiscardedPrerequisite))]
    [MapperIgnoreTarget(nameof(MutationItemState.StateReason))]
    [MapProperty(nameof(IMutationVertexProjection.ScopedId), nameof(MutationItemState.Id))]
    [MapperIgnoreSource(nameof(IMutationVertexProjection.ReplacesEntireSymbol))]
    [MapperIgnoreSource(nameof(IMutationVertexProjection.IsFileLevel))]
    [MapProperty(nameof(IMutationVertexProjection.SearchAnchor), nameof(MutationItemState.Anchor))]
    private static partial MutationItemState MapToDomainItemCore(IMutationVertexProjection vertex, int sequence);

    private static MutationLifecycleState MapLifecycleState(IMutationVertexProjection vertex) =>
        vertex.State.ToLifecycleState(vertex.IsLoaded);
}