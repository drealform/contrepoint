using System.Collections.Generic;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using Xunit;

namespace WonderBuild.Core.Tests.Llm;

/// <summary>
/// Discovery (Phase 0) and code generation (Phase 2) resolve their dedicated profile and effort the same way,
/// so every case runs for both phases.
/// </summary>
public sealed class PhaseProfileResolverTests
{
    private const bool Discovery = true;
    private const bool Synthesis = false;

    private readonly ModelProviderConfig _mainProfile = new()
    {
        ProfileName = "Main Planner",
        ProviderId = "openai",
        ModelName = "gpt-4o"
    };

    private readonly ModelProviderConfig _dedicatedProfile = new()
    {
        ProfileName = "Gemini Flash-Lite",
        ProviderId = "gemini",
        ModelName = "gemini-2.5-flash-lite"
    };

    private ModelProviderConfig ResolveProfile(bool hydration, string? dedicatedName)
    {
        var profiles = new List<ModelProviderConfig> { _mainProfile, _dedicatedProfile };
        return hydration
            ? PhaseProfileResolver.ResolveDiscoveryProfile(_mainProfile with { DiscoveryProfileName = dedicatedName }, profiles)
            : PhaseProfileResolver.ResolveSynthesisProfile(_mainProfile with { SynthesisProfileName = dedicatedName }, profiles);
    }

    private string? ResolveEffort(bool hydration, string? dedicatedEffort, string selectedEffort) =>
        hydration
            ? PhaseProfileResolver.ResolveDiscoveryReasoningEffort(_mainProfile with { DiscoveryReasoningEffort = dedicatedEffort }, selectedEffort)
            : PhaseProfileResolver.ResolveSynthesisReasoningEffort(_mainProfile with { SynthesisReasoningEffort = dedicatedEffort }, selectedEffort);

    [Theory]
    [InlineData(Discovery, null)]
    [InlineData(Discovery, "   ")]
    [InlineData(Discovery, "[None]")]
    [InlineData(Synthesis, null)]
    [InlineData(Synthesis, "   ")]
    [InlineData(Synthesis, "[none]")]
    public void ResolveProfile_WhenNoneOrEmpty_ReusesCurrentProfile(bool hydration, string? dedicatedName)
    {
        Assert.Equal(_mainProfile.ProfileName, ResolveProfile(hydration, dedicatedName).ProfileName);
    }

    [Theory]
    [InlineData(Discovery)]
    [InlineData(Synthesis)]
    public void ResolveProfile_WhenMatched_ReturnsDedicatedProfile(bool hydration)
    {
        var resolved = ResolveProfile(hydration, "Gemini Flash-Lite");

        Assert.Equal("Gemini Flash-Lite", resolved.ProfileName);
        Assert.Equal("gemini-2.5-flash-lite", resolved.ModelName);
    }

    [Theory]
    [InlineData(Discovery, null)]
    [InlineData(Discovery, "   ")]
    [InlineData(Discovery, "[Use Selected]")]
    [InlineData(Synthesis, null)]
    [InlineData(Synthesis, "   ")]
    [InlineData(Synthesis, "[use selected]")]
    public void ResolveReasoningEffort_WhenUseSelectedOrEmpty_ReusesSelectedEffort(bool hydration, string? dedicatedEffort)
    {
        Assert.Equal("High", ResolveEffort(hydration, dedicatedEffort, "High"));
    }

    [Theory]
    [InlineData(Discovery)]
    [InlineData(Synthesis)]
    public void ResolveReasoningEffort_WhenSet_ReturnsDedicatedEffort(bool hydration)
    {
        Assert.Equal("Low", ResolveEffort(hydration, "Low", "High"));
    }

    [Theory]
    [InlineData(null, "Medium")]
    [InlineData("[Use Selected]", "Medium")]
    [InlineData("High", "High")]
    public void ResolvePlanningReasoningEffort_PlansOnTheOverrideElseTheSelectedLevel(string? planning, string expected)
    {
        Assert.Equal(expected, PhaseProfileResolver.ResolvePlanningReasoningEffort(_mainProfile with { PlanningReasoningEffort = planning }, "Medium"));
    }
}
