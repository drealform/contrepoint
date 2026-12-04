using System;
using System.Collections.Generic;
using System.Linq;

namespace WonderBuild.Architecture;

/// <summary>
/// Finds the loops in a directed graph (Level 0 dependencies, a Level 1 flow): each strongly connected group of nodes
/// that can reach itself, with one concrete path around it for display ("A → B → A"). An acyclic graph returns none.
/// </summary>
public static class ArchGraphCycles
{
    /// <summary>One loop: its nodes (a strongly connected group) and one path through them back to the start.</summary>
    public sealed record Cycle(IReadOnlyList<string> NodeIds, IReadOnlyList<string> Path);

    public static IReadOnlyList<Cycle> Find(IEnumerable<string> nodeIds, IEnumerable<(string Source, string Target)> edges)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        var successors = new Dictionary<string, List<string>>(comparer);
        foreach (var id in nodeIds) successors.TryAdd(id, new List<string>());
        foreach (var (source, target) in edges)
        {
            // Edges to nodes outside the graph (portals, removed nodes) cannot close a loop here.
            if (!successors.ContainsKey(source) || !successors.ContainsKey(target)) continue;
            if (!successors[source].Contains(target, comparer)) successors[source].Add(target);
        }

        var cycles = new List<Cycle>();
        foreach (var group in StronglyConnected(successors, comparer))
        {
            bool selfLoop = group.Count == 1 && successors[group[0]].Contains(group[0], comparer);
            if (group.Count < 2 && !selfLoop) continue;
            cycles.Add(new Cycle(group, PathAround(group, successors, comparer)));
        }
        return cycles;
    }

    // Tarjan's algorithm, iterative so a long chain cannot overflow the stack. Groups come out in a stable order.
    private static List<List<string>> StronglyConnected(Dictionary<string, List<string>> successors, StringComparer comparer)
    {
        var index = new Dictionary<string, int>(comparer);
        var low = new Dictionary<string, int>(comparer);
        var onStack = new HashSet<string>(comparer);
        var stack = new Stack<string>();
        var groups = new List<List<string>>();
        int next = 0;

        foreach (var root in successors.Keys.OrderBy(k => k, comparer))
        {
            if (index.ContainsKey(root)) continue;
            var work = new Stack<(string Node, int Child)>();
            work.Push((root, 0));
            index[root] = low[root] = next++;
            stack.Push(root);
            onStack.Add(root);

            while (work.Count > 0)
            {
                var (node, child) = work.Pop();
                var outs = successors[node];
                if (child < outs.Count)
                {
                    work.Push((node, child + 1));
                    string target = outs[child];
                    if (!index.ContainsKey(target))
                    {
                        index[target] = low[target] = next++;
                        stack.Push(target);
                        onStack.Add(target);
                        work.Push((target, 0));
                    }
                    else if (onStack.Contains(target))
                    {
                        low[node] = Math.Min(low[node], index[target]);
                    }
                    continue;
                }

                if (work.Count > 0)
                {
                    var parent = work.Peek().Node;
                    low[parent] = Math.Min(low[parent], low[node]);
                }

                if (low[node] != index[node]) continue;
                var group = new List<string>();
                string member;
                do
                {
                    member = stack.Pop();
                    onStack.Remove(member);
                    group.Add(member);
                } while (!comparer.Equals(member, node));
                group.Sort(comparer);
                groups.Add(group);
            }
        }
        return groups;
    }

    // The shortest way from the group's first node back to itself, staying inside the group.
    private static IReadOnlyList<string> PathAround(List<string> group, Dictionary<string, List<string>> successors, StringComparer comparer)
    {
        string start = group[0];
        var inGroup = new HashSet<string>(group, comparer);
        var cameFrom = new Dictionary<string, string>(comparer);
        var queue = new Queue<string>();
        foreach (var first in successors[start].Where(inGroup.Contains))
        {
            if (comparer.Equals(first, start)) return new[] { start, start };
            if (cameFrom.TryAdd(first, start)) queue.Enqueue(first);
        }

        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            foreach (var target in successors[node].Where(inGroup.Contains))
            {
                if (comparer.Equals(target, start))
                {
                    var path = new List<string> { start };
                    for (var at = node; !comparer.Equals(at, start); at = cameFrom[at]) path.Add(at);
                    path.Add(start);
                    path.Reverse(1, path.Count - 2);
                    return path;
                }
                if (cameFrom.TryAdd(target, node)) queue.Enqueue(target);
            }
        }
        return group;
    }
}
