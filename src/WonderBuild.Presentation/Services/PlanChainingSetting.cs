using System;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Plans;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// Picks the start policy from <see cref="UserSettings.StartPlanTasksBeforeApply"/>, read at every start, so a change of
/// the setting takes effect at the next start (docs/plan-feature.md, step 2.4).
/// </summary>
public sealed class PlanChainingSetting : IPlanStartPolicySource
{
    private static readonly IPlanStartPolicy Sequential = new SequentialStartPolicy();
    private static readonly IPlanStartPolicy Chained = new ChainedStartPolicy();

    private readonly Func<bool> _isOn;

    public PlanChainingSetting(Func<bool> isOn) => _isOn = isOn ?? throw new ArgumentNullException(nameof(isOn));

    public static PlanChainingSetting From(UserSettingsManager settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new PlanChainingSetting(() => settings.Current.StartPlanTasksBeforeApply);
    }

    public IPlanStartPolicy Current => _isOn() ? Chained : Sequential;
}
