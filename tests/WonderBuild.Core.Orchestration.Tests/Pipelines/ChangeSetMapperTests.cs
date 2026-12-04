using WonderBuild.Core.Llm.Schemas;

namespace WonderBuild.Core.Tests.Pipelines;

public sealed class ChangeSetMapperTests
{
    // ToDomain is TaskOutlineNormalizer.NormalizePlan and ToDomainTarget ends in NormalizeTarget: their defaults and
    // missing-file handling are covered in TaskOutlineNormalizerTests. These tests cover the generated field mappings.

    [Fact]
    public void ToDomain_MapsChallengesAndAlternativesProperly()
    {
        var challenge = new ChallengeItem(
            Category: ChallengeCategory.Concurrency,
            Description: "Race condition risk",
            Severity: ChallengeSeverity.Critical
        );

        var altChange = new TargetChangeItem(
            Id: "alt_1",
            FilePath: "Repo.cs",
            Description: "Add lock",
            TargetSymbol: "SyncLock",
            Action: MutationAction.InsertBefore,
            SearchAnchor: "class Repo"
        );

        var alt = new AlternativeOption(
            Id: "opt_1",
            Title: "Alternative Lock",
            Description: "Use ReaderWriterLockSlim",
            IsRecommended: true,
            TargetChanges: new[] { altChange }
        );

        var directChange = new TargetChangeItem(
            Id: "direct_1",
            FilePath: "Service.cs",
            Description: "Update method",
            TargetSymbol: "Execute",
            Action: MutationAction.ReplaceSymbol,
            SearchAnchor: "void Execute()",
            ChallengeLevel: ChallengeLevel.High,
            ExecutionOrder: 2,
            DependsOn: new[] { "alt_1" }
        );

        var outline = new TaskOutlineSchema(
            ChallengeLevel: ChallengeLevel.Complex,
            ArchitecturalNotes: "Refactor concurrency layer",
            Challenges: new[] { challenge },
            Alternatives: new[] { alt },
            TargetChanges: new[] { directChange }
        );

        var domain = ChangeSetMapper.ToDomain(outline);

        Assert.Equal("Complex", domain.ChallengeLevel);
        Assert.Equal("Refactor concurrency layer", domain.ArchitecturalNotes);

        // Challenges
        Assert.Single(domain.Challenges);
        Assert.Equal("Concurrency", domain.Challenges[0].Category);
        Assert.Equal("Race condition risk", domain.Challenges[0].Description);
        Assert.Equal("Critical", domain.Challenges[0].Severity);

        // Alternatives
        Assert.Single(domain.Alternatives);
        Assert.Equal("opt_1", domain.Alternatives[0].Id);
        Assert.Equal("Alternative Lock", domain.Alternatives[0].Title);
        Assert.True(domain.Alternatives[0].IsRecommended);
        Assert.Single(domain.Alternatives[0].Targets);
        Assert.Equal("Repo.cs", domain.Alternatives[0].Targets[0].FilePath);

        // Direct targets
        Assert.Single(domain.DirectTargets);
        var target = domain.DirectTargets[0];
        Assert.Equal("direct_1", target.Id);
        Assert.Equal("Service.cs", target.FilePath);
        Assert.Equal("Update method", target.Description);
        Assert.Equal("Execute", target.TargetSymbol);
        Assert.Equal(MutationAction.ReplaceSymbol, target.Action);
        Assert.Equal("void Execute()", target.SearchAnchor);
        Assert.Equal("High", target.ChallengeLevel);
        Assert.Equal(2, target.ExecutionOrder);
        Assert.NotNull(target.DependsOn);
        Assert.Contains("alt_1", target.DependsOn);
    }

    [Fact]
    public void ToDto_WithUnrecognizedLevel_FallsBackToModerate()
    {
        var target = new MutationTarget(
            Id: "level_fallback_test",
            FilePath: "Foo.cs",
            Description: "Test level default",
            TargetSymbol: "Foo",
            Action: MutationAction.ReplaceSymbol,
            SearchAnchor: "bar",
            ChallengeLevel: "SuperUnrecognizedLevel",
            ExecutionOrder: 1,
            DependsOn: Array.Empty<string>()
        );

        var dto = ChangeSetMapper.ToDto(target);

        Assert.Equal(ChallengeLevel.Moderate, dto.ChallengeLevel);
    }

    [Fact]
    public void ToDto_RoundTrip_PreservesData()
    {
        var original = new MutationTarget(
            Id: "round_trip_1",
            FilePath: "C:/App/Service.cs",
            Description: "Refactor validation",
            TargetSymbol: "Validate",
            Action: MutationAction.InsertBefore,
            SearchAnchor: "public void Validate",
            ChallengeLevel: "High",
            ExecutionOrder: 5,
            DependsOn: new[] { "dep_1", "dep_2" });

        var dto = ChangeSetMapper.ToDto(original);
        var roundTripped = ChangeSetMapper.ToDomainTarget(dto);

        Assert.Equal(original.Id, roundTripped.Id);
        Assert.Equal(original.FilePath, roundTripped.FilePath);
        Assert.Equal(original.Description, roundTripped.Description);
        Assert.Equal(original.TargetSymbol, roundTripped.TargetSymbol);
        Assert.Equal(original.Action, roundTripped.Action);
        Assert.Equal(original.SearchAnchor, roundTripped.SearchAnchor);
        Assert.Equal(original.ChallengeLevel, roundTripped.ChallengeLevel);
        Assert.Equal(original.ExecutionOrder, roundTripped.ExecutionOrder);
        Assert.Equal(original.DependsOn, roundTripped.DependsOn);
    }

}
