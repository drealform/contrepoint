using System;
using System.Collections.Generic;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Abstractions;

public interface IMutationQueueStore
{
    IReadOnlyList<MutationVertex> OrderedQueue { get; }

    MutationVertex? GetNextPending();

    MutationVertex? Find(ScopedMutationId scopedId);

    MutationVertex? Find(string mutationId, string scopeId = ScopedMutationId.DirectScope);

    bool TryGet(ScopedMutationId scopedId, out MutationVertex? vertex);

    void Register(IEnumerable<MutationVertex> mutations);

    void Register(MutationVertex mutation);

    void SetActiveQueue(IEnumerable<MutationVertex> mutations);

    void Clear();

    void TryActivateHead(Action<MutationVertex>? onActivated = null);

    MutationVertex? TransitionStatus(MutationStatusEventPayload statusEvent, out bool allApplied);
}