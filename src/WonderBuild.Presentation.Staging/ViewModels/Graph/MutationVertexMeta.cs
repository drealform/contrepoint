// ================= SEQUENTIAL & STATUS TELEMETRY =================
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.Staging.ViewModels.Graph;

public sealed partial class MutationVertex
{
    private int _sequenceNumber = 1;
    public int SequenceNumber
    {
        get => _sequenceNumber;
        set
        {
            if (SetProperty(ref _sequenceNumber, value))
            {
                OnPropertyChanged(nameof(SequenceDisplay));
            }
        }
    }

    public string SequenceDisplay => $"#{SequenceNumber:D2}";

    public string ComplexityColorHex => ChallengeLevel.ToLowerInvariant() switch
    {
        "trivial" or "low" => "#4EC9B0",   // Emerald Teal
        "moderate" => "#3B82F6",          // Arcane Blue
        "high" => "#E5C07B",              // Amber Sun
        "complex" => "#F43F5E",           // Crimson Abyssal
        _ => "#94A3B8"
    };

    public string ComplexityGlyph => ChallengeLevel.ToLowerInvariant() switch
    {
        "trivial" or "low" => "●",
        "moderate" => "◆",
        "high" => "▲",
        "complex" => "★",
        _ => "■"
    };

    public string StatusGlyph => State switch
    {
        MutationState.Active or MutationState.Copied => "▶",
        MutationState.Applied => "✓",
        MutationState.Skipped => "↷",
        MutationState.Conflict => "⚠",
        MutationState.Error => "✕",
        _ when IsSynthesizing => "⟳",
        _ when IsLoaded => "◈",
        _ => "◌"
    };

    public string StatusGlyphColorHex => State switch
    {
        MutationState.Active or MutationState.Copied => "#00F0FF",
        MutationState.Applied => "#4EC9B0",
        MutationState.Skipped => "#858585",
        MutationState.Conflict => "#F97316",
        MutationState.Error => "#F14C4C",
        _ when IsSynthesizing => "#E5C07B",
        _ when IsLoaded => "#38BDF8",
        _ => "#64748B"
    };

    public bool HasDisplayCode => !string.IsNullOrWhiteSpace(DisplayCode);

    public bool HasKind => Kind.HasValue;
    public string KindBadgeText => MutationBadgeFormatter.FormatKindBadge(Kind);
    public string KindLabel => MutationBadgeFormatter.FormatKindLabel(Kind);
    public string KindToolTip => MutationBadgeFormatter.FormatKindToolTip(Kind);
    public string KindColorHex => MutationBadgeFormatter.KindColorHex(Kind);

    /// <summary>The card's hover summary: target, action, file, status, and the first lines of anchor and code.</summary>
    public MutationCardToolTip CardTip => MutationCardToolTip.For(this);
}