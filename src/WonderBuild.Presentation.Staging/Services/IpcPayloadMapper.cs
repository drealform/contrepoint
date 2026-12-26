using System;
using Riok.Mapperly.Abstractions;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Staging.Services;

[Mapper(RequiredMappingStrategy = RequiredMappingStrategy.Target)]
public static partial class IpcPayloadMapper
{
    [MapProperty(nameof(MutationVertex.Id), nameof(LocateMutationPayload.MutationId))]
    public static partial LocateMutationPayload ToLocatePayload(
        MutationVertex vertex,
        string filePath,
        MutationAction action,
        string anchor,
        string? expectedReplacement,
        Guid armSessionToken,
        string? baselineText = null,
        bool refuseIfEdited = false);

    [MapProperty(nameof(MutationItemState.Id), nameof(LocateMutationPayload.MutationId), Use = nameof(MapScopedIdToMutationId))]
    public static partial LocateMutationPayload ToLocatePayload(
        MutationItemState item,
        string filePath,
        MutationAction action,
        string anchor,
        string? expectedReplacement,
        Guid armSessionToken,
        string? baselineText = null,
        bool refuseIfEdited = false);

    private static string MapScopedIdToMutationId(ScopedMutationId id) => id.MutationId;
}