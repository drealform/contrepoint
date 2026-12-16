using System.Text.Json;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Telemetry;

namespace WonderBuild.Core.Tests.Configuration;

public sealed class ProfileLatencyThresholdsTests
{
    // Thresholds follow the call's phase id only: display names such as "Phase 2: Coding (T1)" or a schema name never
    // pick a pass (they once did, by any digit or word in them).
    [Theory]
    [InlineData(LlmDispatchPhases.Discovery, 5.0, 10.0)]
    [InlineData(LlmDispatchPhases.Design, 8.0, 20.0)]
    [InlineData(LlmDispatchPhases.Plan, 8.0, 20.0)]
    [InlineData(LlmDispatchPhases.Synthesis, 6.0, 12.0)]
    [InlineData("Ask", 7.0, 15.0)]
    [InlineData(LlmDispatchPhases.QuickAsk, 7.0, 15.0)]
    [InlineData("Phase 2: Coding (T1)", 7.0, 15.0)]
    [InlineData("TaskOutlineSchema", 7.0, 15.0)]
    public void PhaseLatencyThresholds_ResolveCorrectly(string phaseId, double warning, double danger)
    {
        var profile = new ModelProviderConfig
        {
            Phase0LatencyWarningSeconds = 5.0,
            Phase0LatencyDangerSeconds = 10.0,
            Phase1LatencyWarningSeconds = 8.0,
            Phase1LatencyDangerSeconds = 20.0,
            Phase2LatencyWarningSeconds = 6.0,
            Phase2LatencyDangerSeconds = 12.0,
            GeneralLatencyWarningSeconds = 7.0,
            GeneralLatencyDangerSeconds = 15.0
        };

        Assert.Equal((warning, danger), profile.GetLatencyThresholds(phaseId));
    }

    // The defaults are the values the global settings had before they moved onto each profile.
    [Theory]
    [InlineData(LlmDispatchPhases.Discovery, 10.0, 15.0)]
    [InlineData(LlmDispatchPhases.Design, 10.0, 20.0)]
    [InlineData(LlmDispatchPhases.Synthesis, 12.0, 22.0)]
    [InlineData("Ask", 12.0, 18.0)]
    [InlineData(null, 12.0, 18.0)]
    public void DefaultAndZeroedThresholds_ReturnTheDefaults(string? phaseId, double warning, double danger)
    {
        Assert.Equal((warning, danger), new ModelProviderConfig().GetLatencyThresholds(phaseId));

        var zeroed = new ModelProviderConfig
        {
            Phase0LatencyWarningSeconds = 0,
            Phase0LatencyDangerSeconds = 0,
            Phase1LatencyWarningSeconds = 0,
            Phase1LatencyDangerSeconds = 0,
            Phase2LatencyWarningSeconds = 0,
            Phase2LatencyDangerSeconds = 0,
            GeneralLatencyWarningSeconds = 0,
            GeneralLatencyDangerSeconds = 0
        };
        Assert.Equal((warning, danger), zeroed.GetLatencyThresholds(phaseId));
    }

    [Fact]
    public void LegacyGlobalSettings_MoveOntoEveryProfile_AndAreDroppedAfterwards()
    {
        const string legacyFile = """
            {
              "ParallelSynthesisBatches": false,
              "Phase1LatencyWarningSeconds": 30,
              "GeneralLatencyDangerSeconds": 40,
              "SomeRemovedSetting": true,
              "AgentProfiles": [ { "ProfileName": "A" }, { "ProfileName": "B" } ]
            }
            """;
        var settings = JsonSerializer.Deserialize<UserSettings>(legacyFile)!;

        Assert.True(settings.MigrateLegacyProfileSettings());

        Assert.All(settings.AgentProfiles, p =>
        {
            Assert.Equal(1, p.MaxConcurrentRequests);
            Assert.Equal(30.0, p.Phase1LatencyWarningSeconds);
            Assert.Equal(40.0, p.GeneralLatencyDangerSeconds);
            Assert.Equal(ModelProviderConfig.DefaultPhase1LatencyDangerSeconds, p.Phase1LatencyDangerSeconds);
        });
        Assert.Null(settings.LegacyFields);
        string saved = JsonSerializer.Serialize(settings);
        Assert.DoesNotContain("ParallelSynthesisBatches", saved);
        Assert.DoesNotContain("SomeRemovedSetting", saved);
    }

    [Fact]
    public void ParallelBatchesOn_KeepsTheDefaultConcurrency_AndACurrentFileMovesNothing()
    {
        var legacyOn = JsonSerializer.Deserialize<UserSettings>("""{ "ParallelSynthesisBatches": true, "AgentProfiles": [ { "ProfileName": "A" } ] }""")!;
        Assert.False(legacyOn.MigrateLegacyProfileSettings());
        Assert.Equal(ModelProviderConfig.DefaultMaxConcurrentRequests, Assert.Single(legacyOn.AgentProfiles).MaxConcurrentRequests);

        var current = JsonSerializer.Deserialize<UserSettings>("""{ "AgentProfiles": [ { "ProfileName": "A", "MaxConcurrentRequests": 5 } ] }""")!;
        Assert.False(current.MigrateLegacyProfileSettings());
        Assert.Equal(5, Assert.Single(current.AgentProfiles).MaxConcurrentRequests);
    }
}
