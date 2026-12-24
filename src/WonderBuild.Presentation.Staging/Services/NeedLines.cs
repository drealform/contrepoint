using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Staging.Services;

/// <summary>
/// Which need lines the staging graph draws, the same for a change's needs (Dependency edges) and a plan task's
/// (PlanNeed edges):
/// <list type="number">
/// <item>A line X → Y is implied when another need of Y already reaches X through needs: not drawn.</item>
/// <item>Above <see cref="MaxDrawnPerCard"/> lines left into a card, only the one from the need last in apply order is
/// drawn; the others are folded into the card's "depends on N more" chip.</item>
/// </list>
/// Both kinds of hidden line show, faint, while a card they join is pointed at (<see cref="StagingEdge.IsHoverOnlyNeed"/>).
/// </summary>
internal static class NeedLines
{
    /// <summary>The most need lines drawn into one card before the rest are folded.</summary>
    public const int MaxDrawnPerCard = 3;

    /// <summary>One need line into a card: the need it comes from, and whether it is implied or folded.</summary>
    public readonly record struct Line<T>(T Need, bool IsImplied, bool IsFolded)
    {
        public bool IsHoverOnly => IsImplied || IsFolded;
    }

    /// <summary>
    /// Classifies the lines into one card.
    /// </summary>
    /// <param name="needs">Every need of the card, those without a line of their own included (a same-file change).</param>
    /// <param name="lineNeeds">The needs that get a line, in the order the lines are made.</param>
    /// <param name="reach">What each node builds on, through needs only.</param>
    /// <param name="applyOrder">A need's place in apply order (the change queue, the plan's task order).</param>
    public static IReadOnlyList<Line<T>> Classify<T>(
        IReadOnlyCollection<T> needs,
        IReadOnlyList<T> lineNeeds,
        Reach<T> reach,
        Func<T, int> applyOrder)
        where T : notnull
    {
        var comparer = EqualityComparer<T>.Default;
        var implied = lineNeeds
            .Where(need => needs.Any(other => !comparer.Equals(other, need) && reach.From(other).Contains(need)))
            .ToHashSet(comparer);
        var drawn = lineNeeds.Where(need => !implied.Contains(need)).ToList();
        bool folds = drawn.Count > MaxDrawnPerCard;
        T? kept = folds ? drawn.MaxBy(applyOrder) : default;

        return lineNeeds
            .Select(need => new Line<T>(need, implied.Contains(need), folds && !implied.Contains(need) && !comparer.Equals(need, kept!)))
            .ToList();
    }

    /// <summary>
    /// Shows <paramref name="joining"/>'s hidden need lines while the card is pointed at (<c>true</c>) and hides them
    /// again after (<c>false</c>); null when none of them is hidden.
    /// </summary>
    public static ICommand? HoverCommand(IEnumerable<StagingEdge> joining)
    {
        var own = joining.Where(e => e.IsHoverOnlyNeed).Distinct().ToList();
        return own.Count == 0 ? null : new RelayCommand<bool>(pointed =>
        {
            foreach (var edge in own) edge.IsHidden = !pointed;
        });
    }

    /// <summary>The chip of a card with folded lines, "depends on 4 more"; null when none is folded.</summary>
    public static string? FoldedText(int folded) => folded > 0 ? $"depends on {folded} more" : null;

    /// <summary>The chip's tooltip; null when none is folded.</summary>
    public static string? FoldedToolTip(int folded) => folded > 0
        ? $"{folded} more dependency lines are not drawn, so the graph stays readable. Point at the card to show them."
        : null;

    /// <summary>Every node a node builds on, directly or through other needs (memoised; a cycle stops).</summary>
    public sealed class Reach<T> where T : notnull
    {
        private readonly IReadOnlyDictionary<T, List<T>> _needsOf;
        private readonly Dictionary<T, HashSet<T>> _reached = new();

        /// <param name="needsOf">Every node's direct needs; a node missing from it needs nothing.</param>
        public Reach(IReadOnlyDictionary<T, List<T>> needsOf)
        {
            _needsOf = needsOf ?? throw new ArgumentNullException(nameof(needsOf));
        }

        public HashSet<T> From(T node)
        {
            if (_reached.TryGetValue(node, out var known)) return known;
            var reached = new HashSet<T>();
            _reached[node] = reached; // a cycle meets this set while it is filled, never loops
            if (!_needsOf.TryGetValue(node, out var needs)) return reached;
            foreach (var need in needs)
            {
                if (reached.Add(need)) reached.UnionWith(From(need));
            }
            return reached;
        }
    }
}
