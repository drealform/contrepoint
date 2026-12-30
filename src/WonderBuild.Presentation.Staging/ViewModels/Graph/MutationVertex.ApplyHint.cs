// ================= HINT BEFORE APPLYING =================
using WonderBuild.Core.Attributes;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.Staging.ViewModels.Graph;

public sealed partial class MutationVertex
{
    /// <summary>What to check because an earlier plan task changed the same member; set by the plan, null when nothing is.</summary>
    [GenProp]
    [AlsoNotify(nameof(ApplyHint))]
    [AlsoNotify(nameof(HasApplyHint))]
    private string? _earlierTaskNote;

    /// <summary>What to know before applying the change, one line each; null when nothing is. Only hints: nothing is locked.</summary>
    public string? ApplyHint
    {
        get
        {
            string? manual = string.IsNullOrEmpty(ManualNeedHint) ? null : $"{MutationBadgeFormatter.ManualGlyph} {ManualNeedHint}";
            string? earlier = string.IsNullOrEmpty(EarlierTaskNote) ? null : $"⚠ {EarlierTaskNote}";
            return manual == null ? earlier : earlier == null ? manual : $"{manual}\n{earlier}";
        }
    }

    public bool HasApplyHint => ApplyHint != null;
}
