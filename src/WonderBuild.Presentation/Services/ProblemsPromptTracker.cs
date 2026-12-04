namespace WonderBuild.Presentation.Services;

/// <summary>
/// The last problems block the errors pill appended, shared between the pill (which writes it) and the run start
/// (which asks whether the prompt still lists those problems, to add the discovery hint).
/// </summary>
public sealed class ProblemsPromptTracker
{
    private volatile string? _lastBlock;

    /// <summary>The block the pill appended last; null before the first copy.</summary>
    public string? LastBlock => _lastBlock;

    public void Remember(string block) => _lastBlock = block;

    /// <summary>True while <paramref name="prompt"/> still holds at least one problem line of <see cref="LastBlock"/>.</summary>
    public bool ListsProblems(string? prompt) => ProblemsPromptBlock.ContainsAnyProblemLine(prompt, _lastBlock);
}
