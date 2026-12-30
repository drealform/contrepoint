using System.ComponentModel;

namespace WonderBuild.Presentation.Abstractions;

/// <summary>
/// Defines the contract for interactive direct-apply operations requiring complexity-based hold verification.
/// </summary>
public interface IDirectApplyTarget : INotifyPropertyChanged
{
    string DirectApplyButtonText { get; }
    string DirectApplyToolTip { get; }

    /// <summary>True when the button reads a plain Apply: the views draw the wax seal (LineIcons.WaxSeal) before it.</summary>
    bool ShowsApplySeal { get; }
    bool RequiresHoldToApply { get; }
    bool IsHoldingApply { get; }
    double HoldApplyProgress { get; }
    bool CanArm { get; }
    bool CanDirectApply { get; }
    bool CanRetry { get; }

    /// <summary>Arm &amp; Locate and Apply are offered: a failed change offers Retry instead, a Manual one Done.</summary>
    bool ShowsArmAndApply { get; }

    void BeginDirectApply();
    void CancelDirectApply();
}
