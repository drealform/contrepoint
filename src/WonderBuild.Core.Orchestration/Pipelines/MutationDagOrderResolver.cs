using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.Orchestration.Pipelines;

public static class MutationDagOrderResolver
{
    private interface IDagOrderable
    {
        string Id { get; }
        ChangeLane Lane { get; }
        int ExecutionOrder { get; }
        IReadOnlyList<string>? DependsOn { get; }
    }

    private readonly record struct TargetChangeItemAdapter(TargetChangeItem Item) : IDagOrderable
    {
        public string Id => Item.Id;
        public ChangeLane Lane => ChangeLane.Of(Item.Action, Item.FilePath);
        public int ExecutionOrder => Item.ExecutionOrder;
        public IReadOnlyList<string>? DependsOn => Item.DependsOn;
    }

    private readonly record struct MutationTargetAdapter(MutationTarget Item) : IDagOrderable
    {
        public string Id => Item.Id;
        public ChangeLane Lane => ChangeLane.Of(Item.Action, Item.FilePath);
        public int ExecutionOrder => Item.ExecutionOrder;
        public IReadOnlyList<string>? DependsOn => Item.DependsOn;
    }

    /// <summary>
    /// Orders raw LLM DTOs within pipeline synthesis and plan assembly.
    /// </summary>
    public static List<TargetChangeItem> ResolveExecutionOrder(IEnumerable<TargetChangeItem> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var adapters = targets.Select(t => new TargetChangeItemAdapter(t)).ToList();
        var sorted = ResolveTopologicalOrder(adapters);
        return sorted.Select((a, index) => a.Item with { ExecutionOrder = index + 1 }).ToList();
    }

    /// <summary>
    /// Orders pure domain MutationTarget entities in Presentation and Graph layout.
    /// </summary>
    public static List<MutationTarget> ResolveExecutionOrder(IEnumerable<MutationTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var adapters = targets.Select(t => new MutationTargetAdapter(t)).ToList();
        var sorted = ResolveTopologicalOrder(adapters);
        return sorted.Select((a, index) => a.Item with { ExecutionOrder = index + 1 }).ToList();
    }

    private static List<T> ResolveTopologicalOrder<T>(List<T> list) where T : IDagOrderable
    {
        if (list.Count <= 1) return list;

        var itemsById = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
        var inDegree = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var dependents = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in list)
        {
            itemsById[item.Id] = item;
            inDegree[item.Id] = 0;
            dependents[item.Id] = new List<string>();
        }

        foreach (var item in list)
        {
            if (item.DependsOn is { Count: > 0 })
            {
                foreach (var depId in item.DependsOn)
                {
                    // A null entry the model wrote in "needs" is ignored, like an unknown id.
                    if (depId != null && itemsById.ContainsKey(depId))
                    {
                        dependents[depId].Add(item.Id);
                        inDegree[item.Id]++;
                    }
                }
            }
        }

        var readyPool = new List<T>(
            itemsById.Values.Where(item => inDegree[item.Id] == 0)
        );

        var orderedResult = new List<T>(list.Count);
        ChangeLane? currentLane = null;

        while (readyPool.Count > 0)
        {
            T chosen;

            // Finish a file, or the Manual lane, before going to another one.
            var sameLaneCandidates = currentLane is { } lane
                ? readyPool.Where(x => x.Lane.Equals(lane)).ToList()
                : null;

            if (sameLaneCandidates != null && sameLaneCandidates.Count > 0)
            {
                chosen = sameLaneCandidates
                    .OrderBy(x => x.ExecutionOrder)
                    .First();
            }
            else
            {
                chosen = readyPool
                    .OrderBy(x => x.ExecutionOrder)
                    .ThenBy(x => x.Lane.FilePath, StringComparer.OrdinalIgnoreCase)
                    .First();
            }

            readyPool.Remove(chosen);
            orderedResult.Add(chosen);
            currentLane = chosen.Lane;

            foreach (var dependentId in dependents[chosen.Id])
            {
                inDegree[dependentId]--;
                if (inDegree[dependentId] == 0)
                {
                    readyPool.Add(itemsById[dependentId]);
                }
            }
        }

        if (orderedResult.Count < list.Count)
        {
            var scheduledIds = new HashSet<string>(orderedResult.Select(x => x.Id), StringComparer.OrdinalIgnoreCase);
            var remaining = list
                .Where(x => !scheduledIds.Contains(x.Id))
                .OrderBy(x => x.Lane.FilePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.ExecutionOrder);

            foreach (var rem in remaining)
            {
                orderedResult.Add(rem);
            }
        }

        return orderedResult;
    }
}
