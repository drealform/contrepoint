using System.Text.Json;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;

namespace WonderBuild.Core.Tests.Configuration;

public sealed class ProfileLatencyThresholdsTests
{
    [Theory]
    [InlineData("Phase 0 (Discovery & Hydration)", 5.0, 10.0)]
    [InlineData("Phase 1 - Task Planning", 8.0, 20.0)]
    [InlineData("Phase 2: Code Mutation", 6.0, 12.0)]
    [InlineData("Free-Text Consultation", 7.0, 15.0)]
    public void PhaseLatencyThresholds_ResolveCorrectly(string phaseName, double warning, double danger)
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

        Assert.Equal((warning, danger), profile.GetLatencyThresholds(phaseName));
    }

    // The defaults are the values the global settings had before they moved onto each profile.
    [Theory]
    [InlineData("Phase 0 (Discovery & Hydration)", 10.0, 15.0)]
    [InlineData("Phase 1 - Task Planning", 10.0, 20.0)]
    [InlineData("Phase 2: Code Mutation", 12.0, 22.0)]
    [InlineData("Free-Text Consultation", 12.0, 18.0)]
    [InlineData(null, 12.0, 18.0)]
    public void DefaultAndZeroedThresholds_ReturnTheDefaults(string? phaseName, double warning, double danger)
    {
        Assert.Equal((warning, danger), new ModelProviderConfig().GetLatencyThresholds(phaseName));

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
        Assert.Equal((warning, danger), zeroed.GetLatencyThresholds(phaseName));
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
