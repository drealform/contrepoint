using System.Collections.Generic;
using System.Windows.Input;
using WonderBuild.Core.Attributes;

namespace WonderBuild.Presentation.Staging.ViewModels.Graph;

[GenViewModel]
public sealed partial class ChallengesHubVertex : StagingVertexBase
{
    public override string DisplayTitle => "Proactive Defense Hub";

    public int TotalChallengesCount { get; init; }
    public int CriticalCount { get; init; }
    public int MajorCount { get; init; }
    public int MinorCount { get; init; }

    [GenProp]
    [AlsoNotify(nameof(ToggleCollapsedButtonText))]
    private bool _isCollapsedExpanded;

    public List<ChallengeVertex> CollapsedChallenges { get; } = new();
    public bool HasCollapsedChallenges => CollapsedChallenges.Count > 0;

    public string ToggleCollapsedButtonText => IsCollapsedExpanded
        ? $"▲ Hide Minor ({CollapsedChallenges.Count})"
        : $"▼ Show Minor ({CollapsedChallenges.Count})";

    public ICommand? ToggleCollapsedCommand { get; set; }
}