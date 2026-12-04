namespace WonderBuild.Core.Tests.Pipelines;

public sealed class DraftChangeSetRootExtractorTests
{
    [Fact]
    public void TryExtract_ReturnsFalse_WhenEmptyOrWhitespace()
    {
        Assert.False(DraftChangeSetRootExtractor.TryExtract(null, out _));
        Assert.False(DraftChangeSetRootExtractor.TryExtract("", out _));
        Assert.False(DraftChangeSetRootExtractor.TryExtract("   ", out _));
        Assert.False(DraftChangeSetRootExtractor.TryExtract("Thinking about architecture...", out _));
    }

    [Fact]
    public void TryExtract_ReturnsFalse_WhenNotesStringIsIncomplete()
    {
        string partial = "{\"level\": \"complex\", \"notes\": \"We are refactoring the aut";
        bool result = DraftChangeSetRootExtractor.TryExtract(partial, out var payload);

        Assert.False(result);
        Assert.Null(payload);
    }

    public static TheoryData<string, string, ChallengeLevel, string[]> SuccessCases => new()
    {
        { "notes string closed", "{\"level\": \"complex\", \"notes\": \"We are refactoring the auth pipeline.\", \"risks\": [", ChallengeLevel.Complex, ["We are refactoring the auth pipeline."] },
        { "markdown fenced json", "Sure! Here is the plan:\n```json\n{\n  \"level\": \"trivial\",\n  \"notes\": \"Direct fix in repository.\"\n", ChallengeLevel.Trivial, ["Direct fix in repository."] },
        { "level omitted defaults to moderate", "{\"notes\": \"Initial architecture rationale without level.\"}", ChallengeLevel.Moderate, ["Initial architecture rationale without level."] },
        { "array notes", "{\"level\": \"high\", \"notes\": [\"Phase A: Prepare interfaces\", \"Phase B: Implement adapters\"], \"changes\": [", ChallengeLevel.High, ["Phase A: Prepare interfaces", "Phase B: Implement adapters"] },
    };

    [Theory]
    [MemberData(nameof(SuccessCases))]
    public void TryExtract_ExtractsDraftRoot(string caseName, string partial, ChallengeLevel level, string[] notesContains)
    {
        bool result = DraftChangeSetRootExtractor.TryExtract(partial, out var payload);

        Assert.True(result, caseName);
        Assert.NotNull(payload);
        Assert.Equal(level, payload.ChallengeLevel);
        foreach (string fragment in notesContains)
        {
            Assert.Contains(fragment, payload.ArchitecturalNotes);
        }
    }
}
