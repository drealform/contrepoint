using WonderBuild.Architecture;
using WonderBuild.Architecture.Llm;
using WonderBuild.Architecture.Level1;
using WonderBuild.Core.Llm;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Architecture.Tests.Llm;

/// <summary>A Map/Remap or Update answer is merged once, into the record as it is when it commits (H34).</summary>
public sealed partial class ArchLevel1StructuredOutputTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_pinned_step_and_an_allowed_edge_deleted_while_the_model_ran_stay_deleted(bool patch)
    {
        var (bare, map, membership) = SmallSubsystem();
        var graph = new ArchLevel1Graph("sub:core",
            new[]
            {
                new ArchStepNode("step:run", "sub:core", "Run", "Runs.",
                    Anchors: new[] { new ArchAnchor("src/Core/Service.cs", "Service.Run", "method", string.Empty) }),
                new ArchStepNode("step:pinned", "sub:core", "Pinned by hand", "Named by hand.", IsUserPinned: true),
                new ArchStepNode("step:kept", "sub:core", "Kept by hand", "Named by hand.", IsUserPinned: true)
            },
            new[]
            {
                new ArchStepEdge(ArchStepEdge.IdFor("step:run", "step:pinned", false), "step:run", "step:pinned", IsUserAllowed: true),
                new ArchStepEdge(ArchStepEdge.IdFor("step:run", "step:kept", false), "step:run", "step:kept", IsUserAllowed: true)
            });
        var subsystem = bare with { Level1Graph = graph };
        var current = new WorkspaceArchitectureRecord("ws-1", "C:/Fake", new[] { subsystem }, Array.Empty<ArchSubsystemEdge>());

        var service = new ArchLevel1ExtractionService((_, _, _, _, _) =>
        {
            // While the model runs the user deletes the pinned step (its allowed edge goes with it) and removes the
            // other allowed edge, as Remove edge does.
            var l1 = current.Subsystems[0].Level1Graph!;
            current = current with
            {
                Subsystems = new[]
                {
                    current.Subsystems[0] with
                    {
                        Level1Graph = l1 with
                        {
                            Steps = l1.Steps.Where(s => s.Id != "step:pinned").ToList(),
                            Edges = Array.Empty<ArchStepEdge>(),
                            RemovedEdgeKeys = new[] { "step:run->step:kept" }
                        }
                    }
                }
            };
            return Task.FromResult<(string, TokenUsageInfo?)>((ValidFlow, null));
        }, TestPrompts.Catalog);

        // As the paid calls do: the subsystem as it was when the call started, merged into the record as it is now.
        var result = patch
            ? await service.PatchAsync(subsystem, new[] { "src/Core/Service.cs" }, map, membership, JsonProfile, null, fileTextProvider: _ => "x")
            : await service.ExtractAsync(subsystem, map, membership, JsonProfile, null, fileTextProvider: _ => "x");
        var committed = ArchPatchReconciler.ApplyToRecord(current, result.Graph).Subsystems[0].Level1Graph!;

        Assert.Equal(new[] { "step:run", "step:kept" }, committed.Steps.Select(s => s.Id));
        Assert.Empty(committed.Edges);
        // What the user kept is still kept: the pinned step that stayed keeps its title.
        Assert.Equal("Kept by hand", committed.Steps.Single(s => s.Id == "step:kept").Title);
    }
}
