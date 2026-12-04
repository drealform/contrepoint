using System;
using WonderBuild.Core.Plans;

namespace WonderBuild.Presentation.Services;

/// <summary>The start policy <see cref="PlanCoordinator"/> asks before each start: the one place that picks it.</summary>
public interface IPlanStartPolicySource
{
    IPlanStartPolicy Current { get; }
}

/// <summary>Always the same policy (tests; the app without chaining).</summary>
public sealed class FixedPlanStartPolicy : IPlanStartPolicySource
{
    public FixedPlanStartPolicy(IPlanStartPolicy policy) => Current = policy ?? throw new ArgumentNullException(nameof(policy));

    public IPlanStartPolicy Current { get; }
}
