using WonderBuild.Architecture;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>How the inspector model folds its actions: Fix flow, Map with the model, and More.</summary>
public sealed class ArchInspectorModelTests
{
    private static ArchActionItem Free(string label, ArchActionSection? section = null, bool destructive = false) =>
        new(label, new RelayCommand(() => { }), IsDestructive: destructive) { Section = section };

    private static ArchActionItem Paid(string label, ArchActionSection? section = null, bool secondary = false) =>
        new(label, new RelayCommand(() => { }), IsPaid: true) { Section = section, IsSecondary = secondary };

    private static ArchInspectorModel Model(ArchActionItem? addRule, params ArchActionItem[] actions)
    {
        var model = new ArchInspectorModel { NodeId = "sub:x", Actions = actions, AddRuleAction = addRule };
        model.MapSectionTitle = "Map with M";
        return model;
    }

    [Fact]
    public void Fix_and_map_are_apart_and_the_rest_folds_under_more()
    {
        var model = Model(
            Free("Avoid…", ArchActionSection.Rules),
            Free("Open flow"),
            Paid("Update 3 steps", ArchActionSection.Fix),
            Free("Still correct", ArchActionSection.Fix),
            Paid("Map the rest"),
            Paid("Remap flow", secondary: true),
            Free("Edit note…", ArchActionSection.Edit),
            Free("Remove flow map", destructive: true));

        Assert.Equal(new[] { "Go", "Fix flow", "Map with M" }, model.ActionGroups.Select(g => g.Title));
        Assert.Equal(new[] { "Remap flow", "Edit note…", "Avoid…", "Remove flow map" }, model.MoreActions.Select(a => a.Label));
        Assert.DoesNotContain(model.ActionGroups.SelectMany(g => g.Actions), a => a.Label == "Remap flow");
    }

    [Fact]
    public void Fix_names_the_model_when_no_map_action_is_paid()
    {
        var model = Model(null, Paid("Update 3 steps", ArchActionSection.Fix), Free("Map focus…", ArchActionSection.Map));

        Assert.Equal(new[] { "Fix flow · Map with M", "Map" }, model.ActionGroups.Select(g => g.Title));
        Assert.False(model.HasMoreActions);
    }

    [Theory]
    [InlineData("Domain & runtime subsystem · 43 files · 95 types", "Domain & runtime subsystem · 95 types")]
    [InlineData("Automated test suite · 1 file · 3 types", "Automated test suite · 3 types")]
    [InlineData("Parses the 3 files it is given", "Parses the 3 files it is given")]
    public void A_project_summary_drops_its_file_count(string summary, string expected) =>
        Assert.Equal(expected, ArchInspectorBuilder.WithoutFileCount(summary));

    [Fact]
    public void NewFlowsOf_OrdersNewRoomsBeforeExistingFlows_AndStillSelectsNewStepInSingleFlowMap()
    {
        static ArchStepNode Step(string id, string? flow) => new($"step:{id}", "sub:core", id, id, FlowId: flow);
        var before = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "step:a", "step:b" };

        var multiFlow = new ArchLevel1Graph("sub:core",
            new[] { Step("a", "f:main"), Step("b", "f:main"), Step("lone", "f:main"), Step("x", "f:new"), Step("y", "f:new"), Step("z", "f:new") },
            Array.Empty<ArchStepEdge>(),
            Flows: new[] { new ArchLevel1Flow("f:main", "Main", IsMain: true), new ArchLevel1Flow("f:new", "New") });
        var (flows, first) = ArchLlmActions.NewFlowsOf(multiFlow, before);
        Assert.Equal(new[] { "f:new", "f:main" }, flows.Select(f => f.Id));
        Assert.Equal("step:x", first);

        var singleFlow = new ArchLevel1Graph("sub:core", new[] { Step("a", null), Step("b", null), Step("lone", null) }, Array.Empty<ArchStepEdge>());
        var (singleFlows, singleFirst) = ArchLlmActions.NewFlowsOf(singleFlow, before);
        Assert.Empty(singleFlows);
        Assert.Equal("step:lone", singleFirst);
    }
}
