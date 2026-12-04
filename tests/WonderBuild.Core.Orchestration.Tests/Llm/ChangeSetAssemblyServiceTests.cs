using WonderBuild.Core.Llm.Schemas;

namespace WonderBuild.Core.Tests.Llm;

public sealed class ChangeSetAssemblyServiceTests
{
    private readonly ChangeSetAssemblyService _service = new();

    [Fact]
    public void ApplyAnchorOverrides_ReplacesOnlyTargetsWithOverride()
    {
        var targets = new List<TargetChangeItem>
        {
            new("a", "src/A.cs", "d", "M", MutationAction.ReplaceBlock, "old anchor"),
            new("b", "src/B.cs", "d", "M", MutationAction.ReplaceBlock, "keep anchor")
        };
        var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["A"] = "corrected anchor" };

        var result = ChangeSetAssemblyService.ApplyAnchorOverrides(targets, overrides);

        Assert.Equal("corrected anchor", result[0].SearchAnchor);
        Assert.Equal("keep anchor", result[1].SearchAnchor);
        Assert.Equal("old anchor", targets[0].SearchAnchor);
    }

    [Fact]
    public void AssembleChangeSet_ValidInputs_GroupsFilesAndOrdersMutationsCorrectly()
    {
        var outline = new TaskOutlineSchema(
            ChallengeLevel: ChallengeLevel.High,
            ArchitecturalNotes: "Refactor order pipeline",
            Challenges: new List<ChallengeItem>
            {
                new(ChallengeCategory.Concurrency, "Lock contention", ChallengeSeverity.Critical)
            },
            Alternatives: null,
            TargetChanges: null
        );

        var targets = new List<TargetChangeItem>
        {
            new(
                Id: "mut-2",
                FilePath: "src/Service.cs",
                Description: "Second step",
                TargetSymbol: "DoStep2",
                Action: MutationAction.ReplaceBlock,
                SearchAnchor: "// anchor 2",
                ExecutionOrder: 2
            ),
            new(
                Id: "mut-1",
                FilePath: "src/Service.cs",
                Description: "First step",
                TargetSymbol: "DoStep1",
                Action: MutationAction.ReplaceBlock,
                SearchAnchor: "// anchor 1",
                ExecutionOrder: 1
            ),
            new(
                Id: "mut-3",
                FilePath: "src/Other.cs",
                Description: "Other change",
                TargetSymbol: "OtherMethod",
                Action: MutationAction.InsertBefore,
                SearchAnchor: "// anchor 3",
                ExecutionOrder: 1
            )
        };

        var snippets = new Dictionary<string, string>
        {
            ["mut-1"] = "Console.WriteLine(1);",
            ["mut-2"] = "Console.WriteLine(2);",
            ["mut-3"] = "Console.WriteLine(3);"
        };

        var response = _service.AssembleChangeSet(outline, targets, snippets);

        Assert.Equal(ChallengeLevel.High, response.ChallengeLevel);
        Assert.Equal("Refactor order pipeline", response.ArchitecturalNotes);
        Assert.Single(response.Challenges);
        Assert.Equal(ChallengeSeverity.Critical, response.Challenges[0].Severity);

        // Grouped files
        Assert.Equal(2, response.FilesToCurate.Count);

        var serviceFile = response.FilesToCurate.First(f => f.FilePath.Equals("src/Service.cs", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(
            new[]
            {
                ("mut-1", "First step", "// anchor 1", "Console.WriteLine(1);", MutationAction.ReplaceBlock),
                ("mut-2", "Second step", "// anchor 2", "Console.WriteLine(2);", MutationAction.ReplaceBlock)
            },
            serviceFile.Mutations.Select(m => (m.Id, m.Description, m.SearchAnchor, m.ReplacementCode, m.Action)));

        var otherFile = response.FilesToCurate.First(f => f.FilePath.Equals("src/Other.cs", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(
            new[] { ("mut-3", "Other change", "// anchor 3", "Console.WriteLine(3);", MutationAction.InsertBefore) },
            otherFile.Mutations.Select(m => (m.Id, m.Description, m.SearchAnchor, m.ReplacementCode, m.Action)));
    }

    [Fact]
    public void AssembleChangeSet_SnippetNotFound_FallsBackToEmptyString()
    {
        var outline = new TaskOutlineSchema(ChallengeLevel.Low, "Notes", null, null, null);
        var targets = new List<TargetChangeItem>
        {
            new("missing-mut", "file.cs", "desc", "sym", MutationAction.ReplaceBlock, "anchor")
        };
        var snippets = new Dictionary<string, string>(); // empty

        var response = _service.AssembleChangeSet(outline, targets, snippets);

        Assert.Single(response.FilesToCurate);
        Assert.Equal(string.Empty, response.FilesToCurate[0].Mutations[0].ReplacementCode);
    }

    [Fact]
    public void AssembleChangeSet_WithWarnings_AttachesWarningToMatchingTargetOnly()
    {
        var outline = new TaskOutlineSchema(ChallengeLevel.Low, "Notes", null, null, null);
        var targets = new List<TargetChangeItem>
        {
            new("mut-1", "file.cs", "desc", "sym", MutationAction.ReplaceBlock, "anchor"),
            new("mut-2", "file.cs", "desc2", "sym2", MutationAction.ReplaceBlock, "anchor2")
        };
        var snippets = new Dictionary<string, string> { ["mut-1"] = "code1", ["mut-2"] = "code2" };
        var warnings = new Dictionary<string, string> { ["mut-1"] = "anchor matches 3 locations in file" };

        var response = _service.AssembleChangeSet(outline, targets, snippets, warnings);

        var mutations = response.FilesToCurate[0].Mutations;
        Assert.Equal("anchor matches 3 locations in file", mutations.First(m => m.Id == "mut-1").Warning);
        Assert.Null(mutations.First(m => m.Id == "mut-2").Warning);
    }
}
