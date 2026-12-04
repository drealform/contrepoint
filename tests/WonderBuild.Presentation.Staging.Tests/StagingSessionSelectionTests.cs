using System;
using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Staging.Coordination;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public sealed class StagingSessionSelectionTests
{
    private static ChangeSet Plan(string id, string file) => new("Moderate", "notes", false, "", Array.Empty<PlanChallenge>(), Array.Empty<PlanAlternative>(),
        new[] { new MutationTarget(id, file, "a", "Run", MutationAction.ReplaceBlock, "void Run()") });

    [Fact]
    public void The_staging_area_shows_the_selected_session()
    {
        var services = PresentationHost.Create();
        var staging = services.GetRequiredService<StagingAreaCoordinatorViewModel>();
        var sessions = services.GetRequiredService<IStagingSessions>();
        var engine = services.GetRequiredService<IMutationWorkflowEngine>();

        staging.BuildInitialGraph(Plan("m1", "src/A.cs"));
        var first = sessions.Selected;
        var firstGraph = staging.StagingGraph;
        var changed = new List<string?>();
        staging.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        var second = sessions.Create();
        sessions.Select(second);
        staging.BuildInitialGraph(Plan("m2", "src/B.cs"));

        Assert.Contains(nameof(StagingAreaCoordinatorViewModel.StagingGraph), changed);
        Assert.NotSame(firstGraph, staging.StagingGraph);
        Assert.Equal("m2", Assert.Single(staging.OrderedMutationQueue).Id);
        Assert.Equal("m2", Assert.Single(engine.Items).Id.MutationId); // the app-wide engine is the selected session's
        Assert.Equal("m1", Assert.Single(first.ActiveQueue).Id); // the first task's session keeps its changes

        sessions.Select(first);

        Assert.Same(firstGraph, staging.StagingGraph);
        Assert.Equal("m1", Assert.Single(staging.OrderedMutationQueue).Id);
    }
}
