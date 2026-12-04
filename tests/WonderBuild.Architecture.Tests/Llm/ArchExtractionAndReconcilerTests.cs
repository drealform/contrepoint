using WonderBuild.Architecture;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Architecture.Llm;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Level1;
using WonderBuild.Core.Prompts;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Architecture.Tests.Llm;

public sealed class ArchExtractionAndReconcilerTests
{
    private static readonly ModelProviderConfig TestProfile = new()
    {
        ProfileName = "TestArchProfile",
        ProviderId = "openai",
        ModelName = "gpt-4o",
        ApiKey = "test-key"
    };

    [Fact]
    public async Task Extractor_EstimatesTokens_ValidatesGroundTruthAnchors_AndStripsHallucinations()
    {
        const string fileText =
            "public class PolarLicenseService\n" +
            "{\n" +
            "    public bool ValidateAsync(string token)\n" +
            "    {\n" +
            "        return !string.IsNullOrEmpty(token);\n" +
            "    }\n" +
            "}\n";

        var validateSym = new OutlineSymbol("ValidateAsync(string token)", "method", 3, 6, Signature: "public bool ValidateAsync(string token)");
        var serviceSym = new OutlineSymbol("PolarLicenseService", "class", 1, 7, new[] { validateSym });
        var map = new WorkspaceSymbolMapPayload(
            new[] { new FileSymbolOutline("src/Core/PolarLicenseService.cs", new[] { serviceSym }) },
            WorkspaceRoot: "C:/Fake");

        var subsystem = new ArchSubsystemNode(
            "sub:core", "Core", "Licensing & domain", new[] { "src/Core/**" }, "src/Core");

        ModelProviderConfig? seenProfile = null;
        string? seenEffort = null;
        string? seenSystemPrompt = null;
        const string scriptedJson = """
        ```json
        {
          "steps": [
            {
              "id": "step:validate",
              "title": "Validate License Token",
              "behaviorSummary": "Checks token presence and validity.",
              "kind": "Decision",
              "anchors": [
                { "relativeFilePath": "src/Core/PolarLicenseService.cs", "symbolPath": "PolarLicenseService.ValidateAsync" },
                { "relativeFilePath": "src/Core/PolarLicenseService.cs", "symbolPath": "PolarLicenseService.HallucinatedMethod" },
                { "relativeFilePath": "src/Core/GhostFile.cs", "symbolPath": "Ghost.Run" }
              ]
            }
          ],
          "edges": [],
          "portals": [
            { "targetSubsystemId": "sub:persistence", "targetStepId": null, "label": "Persistence ▸ SaveLicense", "isIncoming": false }
          ]
        }
        ```
        """;

        var service = new ArchLevel1ExtractionService((profile, effort, messages, _, _) =>
        {
            seenProfile = profile;
            seenEffort = effort;
            seenSystemPrompt = messages[0].Content;
            return Task.FromResult<(string, TokenUsageInfo?)>((scriptedJson, new TokenUsageInfo(300, 120)));
        }, TestPrompts.Catalog);

        var membership = ArchSubsystemMembership.Build(new[] { subsystem }, map);
        int estimate = service.EstimateExtractionTokens(subsystem, map, membership);
        Assert.True(estimate > 50);

        var result = await service.ExtractAsync(
            subsystem,
            map,
            membership,
            TestProfile,
            reasoningEffort: "Medium",
            syncedCommitSha: "abcdef1",
            syncedBranch: "main",
            fileTextProvider: _ => fileText);

        Assert.Equal("TestArchProfile", seenProfile?.ProfileName);
        Assert.Equal("Medium", seenEffort);
        Assert.Equal(TestPrompts.Catalog.Get(PromptIds.AskArchitectureExtract), seenSystemPrompt);

        // Hallucinated symbol + hallucinated file were stripped and reported
        Assert.Equal(2, result.RejectedAnchors.Count);
        Assert.Contains(result.RejectedAnchors, r => r.SymbolPath == "PolarLicenseService.HallucinatedMethod");
        Assert.Contains(result.RejectedAnchors, r => r.FilePath == "src/Core/GhostFile.cs");

        // Verified anchor has ground-truth SignatureHash and per-symbol BodyHash
        var step = Assert.Single(result.Graph.Steps);
        Assert.Equal(ArchStepKind.Decision, step.Kind);
        var anchor = Assert.Single(step.SafeAnchors);
        Assert.Equal("src/Core/PolarLicenseService.cs", anchor.RelativeFilePath);
        Assert.Equal("PolarLicenseService.ValidateAsync", anchor.SymbolPath);
        Assert.Equal("method", anchor.SymbolKind);
        Assert.False(string.IsNullOrWhiteSpace(anchor.SignatureHash));
        Assert.False(string.IsNullOrWhiteSpace(anchor.BodyHash));
        Assert.Equal("abcdef1", anchor.SyncedCommitSha);
        Assert.Equal("main", result.Graph.SyncedBranch);
    }

    [Fact]
    public void PatchReconciler_PreservesStepIdsSavedCoordsUserPinnedMetadata_AndPrunesOrphanPins()
    {
        var existingStep = new ArchStepNode(
            Id: "step:orig-validate",
            SubsystemId: "sub:core",
            Title: "My Pinned Title",
            BehaviorSummary: "Pinned behavior note",
            Kind: ArchStepKind.Boundary,
            Anchors: new[] { new ArchAnchor("src/Core/Auth.cs", "Auth.Validate", "method", "old-hash") },
            InvariantNote: "Never skip expiry check",
            IsUserPinned: true,
            SavedX: 210.5,
            SavedY: 340.0);

        var removedStep = new ArchStepNode(
            Id: "step:obsolete",
            SubsystemId: "sub:core",
            Title: "Old Step",
            BehaviorSummary: "Will be dropped",
            Kind: ArchStepKind.Step,
            Anchors: new[] { new ArchAnchor("src/Core/Old.cs", "Old.Run", "method", "h0") });

        var existingL1 = new ArchLevel1Graph(
            SubsystemId: "sub:core",
            Steps: new[] { existingStep, removedStep },
            Edges: Array.Empty<ArchStepEdge>(),
            AllowedDivergenceKeys: new[] { "step:orig-validate->step:cache" });

        var record = new WorkspaceArchitectureRecord(
            "ws-1", "C:/Fake",
            new[] { new ArchSubsystemNode("sub:core", "Core", "Core", new[] { "src/Core/**" }, "src/Core", Level1Graph: existingL1) },
            Array.Empty<ArchSubsystemEdge>(),
            SelectedNodeIds: new[] { "step:orig-validate", "step:obsolete" });

        // Incoming patch uses a brand-new LLM ID ("step:llm-v2") for the same anchor + adds a new step
        var incomingL1 = new ArchLevel1Graph(
            SubsystemId: "sub:core",
            Steps: new[]
            {
                new ArchStepNode(
                    Id: "step:llm-v2",
                    SubsystemId: "sub:core",
                    Title: "LLM Overwrite Title",
                    BehaviorSummary: "LLM Overwrite Summary",
                    Kind: ArchStepKind.Step,
                    Anchors: new[] { new ArchAnchor("src/Core/Auth.cs", "Auth.Validate", "method", "new-hash") }),
                new ArchStepNode(
                    Id: "step:next",
                    SubsystemId: "sub:core",
                    Title: "Refresh Token",
                    BehaviorSummary: "Refreshes expired tokens",
                    Kind: ArchStepKind.Step,
                    Anchors: new[] { new ArchAnchor("src/Core/Auth.cs", "Auth.Refresh", "method", "h2") })
            },
            Edges: new[]
            {
                new ArchStepEdge("e:new", "step:llm-v2", "step:next", "expired")
            });

        var updatedRecord = ArchPatchReconciler.ApplyToRecord(record, incomingL1);
        var merged = updatedRecord.Subsystems.Single().Level1Graph!;

        // Existing step matched by anchor -> kept original ID, coordinates, and IsUserPinned fields while updating anchor hash
        var keptValidate = merged.Steps.Single(s => s.Id == "step:orig-validate");
        Assert.Equal("My Pinned Title", keptValidate.Title);
        Assert.Equal("Pinned behavior note", keptValidate.BehaviorSummary);
        Assert.Equal(ArchStepKind.Boundary, keptValidate.Kind);
        Assert.Equal("Never skip expiry check", keptValidate.InvariantNote);
        Assert.Equal(210.5, keptValidate.SavedX);
        Assert.Equal(340.0, keptValidate.SavedY);
        Assert.Equal("new-hash", keptValidate.SafeAnchors[0].SignatureHash);

        // Edge remapped from LLM's "step:llm-v2" to stable "step:orig-validate"
        Assert.Contains(merged.Edges, e => e.SourceStepId == "step:orig-validate" && e.TargetStepId == "step:next");

        // AllowedDivergenceKeys preserved
        Assert.Contains("step:orig-validate->step:cache", merged.AllowedDivergenceKeys!);

        // Obsolete step pruned from both Steps and SelectedNodeIds
        Assert.DoesNotContain(merged.Steps, s => s.Id == "step:obsolete");
        Assert.Equal(new[] { "step:orig-validate" }, updatedRecord.SelectedNodeIds);
    }
}
