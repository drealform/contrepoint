using System.Windows.Input;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Llm.Schemas;

namespace WonderBuild.Presentation.Staging.ViewModels.Graph;

[GenViewModel]
public sealed partial class ChallengeVertex : StagingVertexBase
{
    public override string DisplayTitle => $"{Category} (#{Index})";

    public int Index { get; init; }
    public string Category { get; init; } = string.Empty;
    public ChallengeSeverity Severity { get; init; } = ChallengeSeverity.Minor;
    public string Description { get; init; } = string.Empty;

    /// <summary>Push back (adds the challenge to the revision note) or Use this (a plan's alternative); none when read-only.</summary>
    public ICommand? SparCommand { get; init; }

    public bool HasSpar => SparCommand != null;

    /// <summary>The action button's text: pushing back on a challenge, or using a plan's alternative.</summary>
    public string SparLabel { get; init; } = "Push back";

    // --- A plan challenge passed to the plan's tasks (added to each task's prompt when it runs) ---

    /// <summary>The challenge can be passed to tasks at all: a plan's challenge, not an Alternative.</summary>
    public bool OffersPassToTasks { get; init; }

    /// <summary>The choice can still change (an editable draft); otherwise it is only shown when made.</summary>
    public bool CanChangePassToTasks { get; init; }

    [GenProp]
    [AlsoNotify(nameof(PassToTasksLabel))]
    [AlsoNotify(nameof(PassToTasksTooltip))]
    [AlsoNotify(nameof(ShowsPassToTasks))]
    private bool _isPassedToTasks;

    /// <summary>Shown while it can change, and afterwards only as a record that it was passed.</summary>
    public bool ShowsPassToTasks => OffersPassToTasks && (CanChangePassToTasks || IsPassedToTasks);

    public string PassToTasksLabel => IsPassedToTasks ? "✓ In task prompts" : "+ Pass to tasks";

    public string PassToTasksTooltip => IsPassedToTasks
        ? (CanChangePassToTasks ? "Every task's prompt includes this challenge. Click to stop passing it." : "Every task's prompt included this challenge.")
        : "Add this challenge to every task's prompt, so the tasks handle it.";

    public ICommand? TogglePassToTasksCommand { get; set; }
}
