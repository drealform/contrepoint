using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Brain.Terminal;

/// <summary>The phases a run has reached, and the row that shows them: what each one did, and how far the last one is.</summary>
public sealed class RunPhases
{
    private readonly List<string> _reached = new();

    public void Reset() => _reached.Clear();

    /// <summary>The run is in this phase now. Back in an earlier one (a design that asks for more files), the later ones are undone.</summary>
    public void Enter(string phase)
    {
        int index = _reached.IndexOf(phase);
        if (index < 0) _reached.Add(phase);
        else _reached.RemoveRange(index + 1, _reached.Count - index - 1);
    }

    public bool HasReached(string phase) => _reached.Contains(phase);

    /// <summary>What a phase has to show: files read, changes designed, changes with their code; empty when nothing is known yet.</summary>
    public static string CountOf(string phase, int? files, IReadOnlyList<IMutationVertexProjection> changes) => phase switch
    {
        PromptPhaseLabels.Hydration when files is { } read => read == 1 ? "1 file" : $"{read} files",
        PromptPhaseLabels.Design when changes.Count > 0 => changes.Count == 1 ? "1 change" : $"{changes.Count} changes",
        PromptPhaseLabels.Coding when changes.Count > 0 => $"{changes.Count(c => c.IsLoaded)}/{changes.Count}",
        _ => string.Empty,
    };

    /// <summary>One row: the finished phases ticked, the current one after <paramref name="glyph"/>
    /// (<paramref name="status"/> before the first). In a narrow window the earliest go first.</summary>
    public string Row(string glyph, Func<string, string> countOf, string status, string tail, int width)
    {
        string Named(string phase) => $"{Term.CleanLine(phase)} {countOf(phase)}".TrimEnd();

        string current = $"{Term.Paint(Term.Accent, $"{glyph} {Named(_reached.Count > 0 ? _reached[^1] : status)}")} {Term.Paint(Term.Dim, tail)}";
        var done = _reached.SkipLast(1).Select(phase => $"{Term.Paint(Term.Green, "✓")} {Term.Paint(Term.Dim, Named(phase))}  ").ToList();
        while (done.Count > 0 && 1 + done.Sum(Term.Width) + Term.Width(current) > width) done.RemoveAt(0);
        return Term.Fit(" " + string.Concat(done) + current, width);
    }
}
