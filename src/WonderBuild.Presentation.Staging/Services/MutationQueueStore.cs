using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Staging.Services;

public sealed class MutationQueueStore : IMutationQueueStore
{
    private readonly object _lock = new();
    private readonly Dictionary<ScopedMutationId, MutationVertex> _lookup = new();
    private readonly List<MutationVertex> _activeQueue = new();

    public IReadOnlyList<MutationVertex> OrderedQueue
    {
        get
        {
            lock (_lock)
            {
                return _activeQueue.ToList();
            }
        }
    }

    public MutationVertex? GetNextPending()
    {
        lock (_lock)
        {
            return _activeQueue.FirstOrDefault(m => m.State == MutationState.Pending);
        }
    }

    public MutationVertex? Find(ScopedMutationId scopedId)
    {
        lock (_lock)
        {
            return _lookup.GetValueOrDefault(scopedId);
        }
    }

    public MutationVertex? Find(string mutationId, string scopeId = ScopedMutationId.DirectScope)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mutationId);
        return Find(new ScopedMutationId(scopeId, mutationId));
    }

    public bool TryGet(ScopedMutationId scopedId, out MutationVertex? vertex)
    {
        lock (_lock)
        {
            return _lookup.TryGetValue(scopedId, out vertex);
        }
    }

    public void Register(IEnumerable<MutationVertex> mutations)
    {
        ArgumentNullException.ThrowIfNull(mutations);

        lock (_lock)
        {
            foreach (var mutation in mutations)
            {
                _lookup[mutation.ScopedId] = mutation;
            }
        }
    }

    public void Register(MutationVertex mutation)
    {
        ArgumentNullException.ThrowIfNull(mutation);

        lock (_lock)
        {
            _lookup[mutation.ScopedId] = mutation;
        }
    }

    public void SetActiveQueue(IEnumerable<MutationVertex> mutations)
    {
        ArgumentNullException.ThrowIfNull(mutations);

        lock (_lock)
        {
            _activeQueue.Clear();
            foreach (var mutation in mutations)
            {
                _lookup[mutation.ScopedId] = mutation;
                _activeQueue.Add(mutation);
            }

            // The cards show their place in the queue; changes of an inactive branch show none.
            var queued = new HashSet<MutationVertex>(_activeQueue);
            foreach (var mutation in _lookup.Values)
            {
                if (!queued.Contains(mutation)) mutation.QueuePosition = 0;
            }
            for (int i = 0; i < _activeQueue.Count; i++)
            {
                _activeQueue[i].QueuePosition = i + 1;
            }
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _activeQueue.Clear();
            _lookup.Clear();
        }
    }

    public void TryActivateHead(Action<MutationVertex>? onActivated = null)
    {
        MutationVertex? target = null;

        lock (_lock)
        {
            // If already armed/active, do not mutate state
            if (_activeQueue.Any(m => m.State is MutationState.Active or MutationState.Copied))
            {
                return;
            }

            target = _activeQueue.FirstOrDefault(m => m.State == MutationState.Pending);
            if (target != null)
            {
                target.State = MutationState.Active;
            }
        }

        if (target != null)
        {
            onActivated?.Invoke(target);
        }
    }

    public MutationVertex? TransitionStatus(MutationStatusEventPayload statusEvent, out bool allApplied)
    {
        ArgumentNullException.ThrowIfNull(statusEvent);

        MutationVertex? target = null;
        allApplied = false;

        lock (_lock)
        {
            // 1. Resolve target against the active queue first (hot path)
            target = _activeQueue.FirstOrDefault(m =>
                string.Equals(m.Id, statusEvent.MutationId, StringComparison.OrdinalIgnoreCase));

            // 2. Fall back to composite key lookup or global registry if not in active queue
            if (target == null)
            {
                var scopedId = ScopedMutationId.Parse(statusEvent.MutationId);
                _lookup.TryGetValue(scopedId, out target);
            }

            if (target != null)
            {
                target.State = statusEvent.State;
            }

            allApplied = _activeQueue.Count > 0 &&
                         _activeQueue.All(m => m.State is MutationState.Applied or MutationState.Skipped);
        }

        return target;
    }
}