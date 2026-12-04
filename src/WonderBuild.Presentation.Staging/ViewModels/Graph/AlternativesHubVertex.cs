using System.Collections.Generic;
using System.Windows.Input;
using WonderBuild.Core.Attributes;

namespace WonderBuild.Presentation.Staging.ViewModels.Graph;

[GenViewModel]
public sealed partial class AlternativesHubVertex : StagingVertexBase
{
    public override string DisplayTitle => "Architectural Alternatives";

    public int TotalAlternativesCount { get; set; }
    public string RecommendedTitle { get; set; } = string.Empty;

    public List<AlternativeVertex> AllAlternatives { get; } = new();

    [GenProp]
    [AlsoNotify(nameof(ToggleButtonText))]
    private bool _isExpanded;

    [GenProp]
    private bool _isDone;

    public string ToggleButtonText => IsExpanded
        ? "Collapse Alternatives"
        : $"Explore Alternatives ({(TotalAlternativesCount > 0 ? TotalAlternativesCount : AllAlternatives.Count)})";

    public ICommand? ToggleCommand { get; set; }

    public AlternativesHubVertex()
    {
    }

    public AlternativesHubVertex(IEnumerable<AlternativeVertex> alternatives)
    {
        if (alternatives != null)
        {
            AllAlternatives.AddRange(alternatives);
            TotalAlternativesCount = AllAlternatives.Count;
        }
    }
}