using System;
using System.Collections.Generic;
using WonderBuild.Hands.Host.Editor;

namespace WonderBuild.Hands.Host.Core;

/// <summary>
/// The depth limit on symbol trees entering the core. The core walks a tree recursively (symbol paths, matching, the
/// anchor's declaration, the post-edit check); in .NET a deep enough tree ends that walk in a StackOverflowException,
/// which no catch stops and which ends the process. Real code nests a few dozen levels at most, so a tree is cut at
/// <see cref="DefaultMax"/> levels once, where it enters (CoreLocator), and every walk after that is bounded.
/// </summary>
public static class SymbolDepth
{
    /// <summary>The levels kept: the top-level symbols are level 1, and a symbol at this level keeps no children.</summary>
    public const int DefaultMax = 256;

    /// <summary>The tree without the children below level <paramref name="max"/> (the same list when none are that deep); logged once when cut.</summary>
    public static IReadOnlyList<SymbolNode> Cap(IReadOnlyList<SymbolNode> symbols, int max = DefaultMax) =>
        Cap(symbols, max, s => s.Children, (s, children) => s with { Children = children });

    /// <summary>The editor's symbols without the children below level <paramref name="max"/> (the same list when none are that deep); logged once when cut.</summary>
    public static IReadOnlyList<DocumentSymbol> Cap(IReadOnlyList<DocumentSymbol> symbols, int max = DefaultMax) =>
        Cap(symbols, max, s => s.Children, (s, children) => s with { Children = children });

    private static IReadOnlyList<T> Cap<T>(IReadOnlyList<T> symbols, int max, Func<T, IReadOnlyList<T>?> childrenOf, Func<T, IReadOnlyList<T>, T> withChildren)
        where T : class
    {
        if (max < 1) throw new ArgumentOutOfRangeException(nameof(max));
        if (!IsDeeper(symbols, max, childrenOf)) return symbols;
        Logger.Warn("symbolDepth", $"The symbol tree is deeper than {max} levels; the symbols below level {max} are left out.");
        return Copy(symbols, 1, max, childrenOf, withChildren);
    }

    /// <summary>Whether a symbol at level <paramref name="max"/> has children. Walks no deeper than that, without recursion.</summary>
    private static bool IsDeeper<T>(IReadOnlyList<T> symbols, int max, Func<T, IReadOnlyList<T>?> childrenOf) where T : class
    {
        var pending = new Stack<(IReadOnlyList<T> List, int Level)>();
        pending.Push((symbols, 1));
        while (pending.Count > 0)
        {
            var (list, level) = pending.Pop();
            foreach (var symbol in list)
            {
                var children = symbol == null ? null : childrenOf(symbol);
                if (children == null || children.Count == 0) continue;
                if (level >= max) return true;
                pending.Push((children, level + 1));
            }
        }
        return false;
    }

    /// <summary>The list with its symbols copied down to level <paramref name="max"/>; recursion stays within max levels.</summary>
    private static IReadOnlyList<T> Copy<T>(IReadOnlyList<T> list, int level, int max, Func<T, IReadOnlyList<T>?> childrenOf, Func<T, IReadOnlyList<T>, T> withChildren)
        where T : class
    {
        var copy = new T[list.Count];
        for (int i = 0; i < copy.Length; i++)
        {
            var symbol = list[i];
            var children = symbol == null ? null : childrenOf(symbol);
            copy[i] = children == null || children.Count == 0
                ? symbol!
                : withChildren(symbol!, level >= max ? Array.Empty<T>() : Copy(children, level + 1, max, childrenOf, withChildren));
        }
        return copy;
    }
}
