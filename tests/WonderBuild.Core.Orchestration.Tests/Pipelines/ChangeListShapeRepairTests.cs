using System.Linq;
using System.Text.Json;
using WonderBuild.Core.Orchestration.Pipelines;
using WonderBuild.Core.Orchestration.Schemas;
using Xunit;

namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

/// <summary>Claude Haiku nested its changes in an option-shaped entry of the change list (2026-11-25, twice).</summary>
public sealed class ChangeListShapeRepairTests
{
    // Haiku's Phase 1 answer from the e2e run (core-exclusion-negation), long strings trimmed.
    private const string HaikuAnswer = @"{""level"": ""Moderate"", ""notes"": ""Rewrite IsExcluded to evaluate patterns in order with last-match-wins, where a leading '!' flips the result of a match; the per-pattern matching moves into a private helper. Add xUnit theories and facts covering negation ordering to ExclusionPatternMatcherTests, keeping existing tests unchanged."", ""risks"": [{""category"": ""Logic"", ""description"": ""Existing early-return semantics change: a later non-negated pattern now overrides an earlier negation, and a negation after a match un-excludes the path. Callers relying on 'any pattern matches' must be checked when default patterns are combined with user patterns."", ""severity"": ""Major""}, {""category"": ""ExceptionHandling"", ""description"": ""The regex timeout catch in the wildcard branch silently treats a timed-out match as non-matching, which violates the visible-fallback rule in agents.md; it is kept as-is here but should log or report."", ""severity"": ""Minor""}, {""category"": ""Performance"", ""description"": ""Pattern matching runs per file over the whole pattern list; the helper must not allocate per pattern beyond the existing string operations, and the regex construction could be cached per pattern in a future pass."", ""severity"": ""Minor""}], ""changes"": [{""id"": ""c1"", ""title"": ""Negation-aware IsExcluded"", ""options"": null, ""changes"": [{""id"": ""c1"", ""path"": ""src/WonderBuild.Core/Configuration/ExclusionPatternMatcher.cs"", ""desc"": ""Replace the file contents: IsExcluded iterates patterns in order, skips blank ones, treats a leading '!' as a re-include"", ""symbol"": ""ExclusionPatternMatcher"", ""action"": ""ReplaceFile"", ""anchor"": """", ""kind"": ""CoreLogic"", ""level"": ""Moderate"", ""needs"": [], ""provides"": [""ExclusionPatternMatcher.IsExcluded negation support""], ""consumes"": []}, {""id"": ""c2"", ""path"": ""tests/WonderBuild.Core.Tests/Configuration/ExclusionPatternMatcherTests.cs"", ""desc"": ""Replace the file contents: keep the two existing tests verbatim and add tests for gitignore-style negation: '**/bin/**' "", ""symbol"": ""ExclusionPatternMatcherTests"", ""action"": ""ReplaceFile"", ""anchor"": """", ""kind"": ""Test"", ""level"": ""Low"", ""needs"": [""c1""], ""provides"": [""ExclusionPatternMatcherTests negation coverage""], ""consumes"": [""ExclusionPatternMatcher.IsExcluded negation support""]}]}]}";

    private static TaskOutlineSchema Parse(string json) =>
        JsonSerializer.Deserialize(json, OrchestrationJsonContext.Default.TaskOutlineSchema)!;

    [Fact]
    public void One_wrapper_becomes_the_plans_changes_and_the_notes_and_risks_stay()
    {
        var outline = Parse(ChangeListShapeRepair.Repair(HaikuAnswer, out int repaired));

        Assert.Equal(1, repaired);
        Assert.StartsWith("Rewrite IsExcluded", outline.ArchitecturalNotes);
        Assert.NotEmpty(outline.Challenges!);
        Assert.Equal(new[] { "c1", "c2" }, outline.TargetChanges!.Select(t => t.Id));
        Assert.All(outline.TargetChanges!, t => Assert.False(string.IsNullOrWhiteSpace(t.FilePath)));
        Assert.Null(outline.Alternatives);
    }

    [Fact]
    public void Several_wrappers_become_alternatives_the_first_recommended()
    {
        const string json = @"{""notes"":""n"",""changes"":[
            {""id"":""a"",""title"":""A"",""changes"":[{""id"":""c1"",""path"":""src/A.cs""}]},
            {""id"":""b"",""title"":""B"",""changes"":[{""id"":""c1"",""path"":""src/B.cs""}]}]}";

        var outline = Parse(ChangeListShapeRepair.Repair(json, out int repaired));

        Assert.Equal(2, repaired);
        Assert.Empty(outline.TargetChanges!);
        Assert.Equal(new[] { ("a", true), ("b", false) }, outline.Alternatives!.Select(o => (o.Id, o.IsRecommended)));
        Assert.Equal("src/B.cs", outline.Alternatives![1].TargetChanges.Single().FilePath);
    }

    [Fact]
    public void Wrappers_with_numeric_ids_and_a_direct_change_are_repaired_without_throwing()
    {
        // Review 2026-11-25: a numeric id made the repair throw, which aborted Phase 1 for any provider.
        const string json = @"{""notes"":""n"",""changes"":[
            {""id"":""c0"",""path"":""src/Direct.cs""},
            {""id"":7,""title"":null,""changes"":[{""id"":""c1"",""path"":""src/A.cs""}]},
            {""id"":8,""changes"":[{""id"":""c1"",""path"":""src/B.cs""}]}]}";

        var outline = Parse(ChangeListShapeRepair.Repair(json, out int repaired));

        Assert.Equal(2, repaired);
        Assert.Equal("src/Direct.cs", outline.TargetChanges!.Single().FilePath);
        Assert.Equal(new[] { "7", "8" }, outline.Alternatives!.Select(o => o.Id));
        Assert.Equal("7", outline.Alternatives![0].Title);
    }

    [Fact]
    public void An_empty_wrapper_is_removed_and_a_normal_answer_is_unchanged()
    {
        // The first Haiku answer: a wrapper with nothing in it, which became a change without a file.
        const string empty = @"{""notes"":""n"",""changes"":[{""id"":""c1"",""options"":null,""changes"":null}]}";
        const string normal = @"{""notes"":""n"",""changes"":[{""id"":""c1"",""path"":""src/A.cs""}]}";

        var outline = Parse(ChangeListShapeRepair.Repair(empty, out int removed));
        Assert.Equal(1, removed);
        Assert.Empty(outline.TargetChanges!);
        Assert.Equal("n", outline.ArchitecturalNotes);
        Assert.Equal(normal, ChangeListShapeRepair.Repair(normal, out _));
        Assert.Equal("not json", ChangeListShapeRepair.Repair("not json", out _));
    }
}
