using System.Text.Json;
using WonderBuild.Core.Llm.Schemas;

namespace WonderBuild.Core.Tests.Schemas;

[Collection("JsonExtractionTests")]
public sealed class TaskPlanSchemaDeserializationTests
{
    private readonly JsonSerializerOptions _options = new()
    {
        PropertyNameCaseInsensitive = true
    };

    [Fact]
    public void Deserialize_SovereignFlowResponse_FullPayload_DeserializesAccurately()
    {
        const string json = """
        {
          "level": "Complex",
          "risks": [
            {
              "category": "concurrency",
              "description": ["Possible deadlock", "Shared state unprotected"],
              "severity": "Critical"
            },
            {
              "category": "exception_handling",
              "description": "Missing try/catch in background loop",
              "severity": "Major"
            }
          ],
          "notes": "Refactoring data pipeline to use channels.",
          "files": [
            {
              "path": "src/Pipeline.cs",
              "desc": "Pipeline orchestrator",
              "mutations": [
                {
                  "id": "mut-1",
                  "desc": "Use unbounded channels instead of queue",
                  "anchor": "var queue = new Queue();",
                  "code": "var channel = Channel.CreateUnbounded<Item>();",
                  "action": "Replace",
                  "level": "Complex",
                  "symbol": "StartProcessing",
                  "replaces_entire_symbol": false,
                  "order": 1
                }
              ]
            }
          ]
        }
        """;

        var response = JsonSerializer.Deserialize<SovereignFlowResponse>(json, _options);

        Assert.NotNull(response);
        Assert.Equal(ChallengeLevel.Complex, response.ChallengeLevel);
        Assert.Equal(2, response.Challenges.Count);
        Assert.Equal(ChallengeCategory.Concurrency, response.Challenges[0].Category);
        Assert.Contains("Possible deadlock", response.Challenges[0].Description);
        Assert.Equal(ChallengeSeverity.Critical, response.Challenges[0].Severity);
        Assert.Equal(ChallengeCategory.ExceptionHandling, response.Challenges[1].Category);
        Assert.Equal("Refactoring data pipeline to use channels.", response.ArchitecturalNotes);

        Assert.Single(response.FilesToCurate);
        var file = response.FilesToCurate[0];
        Assert.Equal("src/Pipeline.cs", file.FilePath);
        Assert.Single(file.Mutations);

        var mutation = file.Mutations[0];
        Assert.Equal("mut-1", mutation.Id);
        Assert.Equal("Use unbounded channels instead of queue", mutation.Description);
        Assert.Equal("var queue = new Queue();", mutation.SearchAnchor);
        Assert.Equal("var channel = Channel.CreateUnbounded<Item>();", mutation.ReplacementCode);
        Assert.Equal(MutationAction.ReplaceBlock, mutation.Action);
        Assert.Equal(ChallengeLevel.Complex, mutation.ChallengeLevel);
        Assert.Equal("StartProcessing", mutation.TargetSymbol);
        Assert.Equal(1, mutation.ExecutionOrder);
    }

    [Fact]
    public void Deserialize_TaskOutlineSchema_WithOptionsAndChanges_DeserializesAccurately()
    {
        const string json = """
        {
          "level": "Moderate",
          "notes": "Plan for task orchestration",
          "risks": [],
          "options": [
            {
              "id": "opt-1",
              "title": "Use Channels",
              "description": "Unbounded channels for asynchronous messaging",
              "recommended": true,
              "changes": [
                {
                  "id": "ch-1",
                  "path": "src/Core.cs",
                  "desc": "Introduce Channel",
                  "symbol": "Init",
                  "action": "Replace",
                  "anchor": "Init();",
                  "replaces_entire_symbol": false,
                  "order": 1
                }
              ]
            }
          ],
          "changes": [],
          "missing_files": ["src/Missing.cs"],
          "context_status": "Complete"
        }
        """;

        var outline = JsonSerializer.Deserialize<TaskOutlineSchema>(json, _options);

        Assert.NotNull(outline);
        Assert.Equal(ChallengeLevel.Moderate, outline.ChallengeLevel);
        Assert.Equal("Plan for task orchestration", outline.ArchitecturalNotes);
        Assert.NotNull(outline.Alternatives);
        Assert.Single(outline.Alternatives);

        var option = outline.Alternatives[0];
        Assert.Equal("opt-1", option.Id);
        Assert.True(option.IsRecommended);
        Assert.Single(option.TargetChanges);
        var change = option.TargetChanges[0];
        Assert.Equal("ch-1", change.Id);
        Assert.Equal("src/Core.cs", change.FilePath);
        Assert.Equal("Introduce Channel", change.Description);
        Assert.Equal("Init", change.TargetSymbol);
        Assert.Equal(MutationAction.ReplaceBlock, change.Action);
        Assert.Equal("Init();", change.SearchAnchor);
        Assert.Equal(1, change.ExecutionOrder);

        Assert.NotNull(outline.MissingFiles);
        Assert.Contains("src/Missing.cs", outline.MissingFiles);
        // The JSON still carries the retired "context_status" field: older responses keep parsing, the field is ignored.
    }

    [Fact]
    public void Deserialize_BatchMutationCodeResultSchema_DeserializesAccurately()
    {
        const string json = """
        {
          "mutations": [
            {
              "target_id": "target-1",
              "code": "return Task.CompletedTask;",
              "anchor": "return null;"
            }
          ]
        }
        """;

        var result = JsonSerializer.Deserialize<BatchMutationCodeResultSchema>(json, _options);

        Assert.NotNull(result);
        Assert.Single(result.Mutations);
        var mutation = result.Mutations[0];
        Assert.Equal("target-1", mutation.TargetId);
        Assert.Equal("return Task.CompletedTask;", mutation.ReplacementCode);
        Assert.Equal("return null;", mutation.SearchAnchor);
    }
    [Theory]
    [InlineData(typeof(TaskOutlineSchema))]
    [InlineData(typeof(CodeMutation))]
    public void Schema_ToolsAndNoTools_CarryNoLegacyFileScopeFlags(Type schemaType)
    {
        // Tools & No-Tools both send the schema ModelSchemaFactory builds
        var rawJson = WonderBuild.Core.Llm.Schemas.ModelSchemaFactory.Create(schemaType, WonderBuild.Tests.Shared.TestPrompts.Catalog).GetRawText();

        Assert.DoesNotContain("file_level", rawJson);
        Assert.DoesNotContain("replaces_entire_symbol", rawJson);
        Assert.Contains("\"symbol\"", rawJson);
    }

    [Theory]
    [InlineData("Replace", true, MutationAction.ReplaceBlock)]
    [InlineData("New", false, MutationAction.InsertBefore)]
    public void Deserialize_TargetChangeItem_LegacyFlagsAreIgnoredAndFileScopeIsTheFileName(
        string rawAction, bool legacyFlag, MutationAction expected)
    {
        var json = $$"""
        {
          "id": "ch-test",
          "path": "src/Root.cs",
          "desc": "Add usings",
          "symbol": "Root.cs",
          "action": "{{rawAction}}",
          "anchor": "using System;",
          "replaces_entire_symbol": {{legacyFlag.ToString().ToLower()}},
          "file_level": {{legacyFlag.ToString().ToLower()}}
        }
        """;

        var item = JsonSerializer.Deserialize<TargetChangeItem>(json, _options);

        Assert.NotNull(item);
        Assert.Equal(expected, item.Action);
        Assert.True(MutationActions.IsFileScope(item.TargetSymbol, item.FilePath));
    }

    [Theory]
    [InlineData("OverwriteEverything")]
    [InlineData("2")]
    public void Deserialize_TargetChangeItem_WithUnknownOrNumericAction_ThrowsJsonException(string rawAction)
    {
        var json = $$"""
        {
          "id": "ch-bad",
          "path": "src/Root.cs",
          "desc": "Bad action",
          "symbol": "Root",
          "action": "{{rawAction}}",
          "anchor": "using System;"
        }
        """;

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<TargetChangeItem>(json, _options));
    }

    [Fact]
    public void MutationCodeResult_DeserializesMissingFiles_WhenProvidedInPayload()
    {
        string json = """
        {
            "target_id": "T1",
            "code": "int x = 42;",
            "anchor": null,
            "succeeded": true,
            "missing_files": ["src/Core/Foo.cs", "src/Core/Bar.cs"]
        }
        """;

        var result = JsonSerializer.Deserialize(
            json,
            WonderBuild.Core.Orchestration.Schemas.OrchestrationJsonContext.Default.MutationCodeResult);

        Assert.NotNull(result);
        Assert.Equal("T1", result.TargetId);
        Assert.Equal("int x = 42;", result.ReplacementCode);
        Assert.NotNull(result.MissingFiles);
        Assert.Equal(2, result.MissingFiles.Count);
        Assert.Equal("src/Core/Foo.cs", result.MissingFiles[0]);
        Assert.Equal("src/Core/Bar.cs", result.MissingFiles[1]);
    }
}