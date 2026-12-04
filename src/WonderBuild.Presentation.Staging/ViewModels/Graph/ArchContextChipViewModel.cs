using System;
using System.Windows.Input;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.Staging.ViewModels.Graph;

/// <summary>
/// Compact clickable <c>▣ Subsystem ▸ Step</c> context chip shown on <see cref="FileGroupVertex"/> and
/// <see cref="PlanTaskVertex"/> when Architecture DAG is enabled.
/// </summary>
public sealed class ArchContextChipViewModel : ViewModelBase
{
    public string NodeId { get; }
    public string SubsystemId { get; }
    public string Label { get; }
    public ICommand? NavigateCommand { get; }

    /// <summary>The subsystem's colour (#RRGGBB); the card's left stripe uses its first chip's colour.</summary>
    public string? AccentColor { get; }

    /// <summary>
    /// The step was found only because it anchors the same file, not the changed symbol: the chip is drawn muted so it
    /// reads as "near this step", never as a precise link.
    /// </summary>
    public bool IsApproximate { get; }

    public string ToolTip => IsApproximate
        ? "Near this step: it anchors the same file, not the changed code. Click to open it in the Architecture map tab"
        : "Open this node in the Architecture map tab";

    public ArchContextChipViewModel(string nodeId, string subsystemId, string label, ICommand? navigateCommand = null, string? accentColor = null, bool isApproximate = false)
    {
        AccentColor = accentColor;
        IsApproximate = isApproximate;
        NodeId = nodeId ?? throw new ArgumentNullException(nameof(nodeId));
        SubsystemId = subsystemId ?? throw new ArgumentNullException(nameof(subsystemId));
        Label = label ?? throw new ArgumentNullException(nameof(label));
        NavigateCommand = navigateCommand;
    }
}
