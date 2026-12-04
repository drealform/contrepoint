using WonderBuild.Architecture;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Runs;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Architecture.Tests;

/// <summary>Level 0 avoid rules: every other dependency is allowed, ruled pairs are hints, and refreshes never draw them.</summary>
public sealed class ArchForbiddenEdgesTests
{
    private static readonly FileSymbolOutline CoreFile = new("src/Core/Engine.cs", new[]
    {
        new OutlineSymbol("Engine", "class", 1, 30, new[] { new OutlineSymbol("Run(MainWindow window)", "method", 5, 20) })
    });

    private static readonly FileSymbolOutline UiFile = new("src/Ui/MainWindow.cs", new[]
    {
        new OutlineSymbol("MainWindow", "class", 1, 30, new[] { new OutlineSymbol("Show()", "method", 5, 20) })
    });

    private static readonly FileSymbolOutline FoundationFile = new("src/Contracts/Status.cs", new[]
    {
        new OutlineSymbol("StatusCodes", "class", 1, 10, new[] { new OutlineSymbol("Ok", "field", 2, 2) })
    });

    private static WorkspaceArchitectureRecord Record(IReadOnlyList<ArchSubsystemEdge>? edges = null) =>
        new("ws-forbid", null,
            new[]
            {
                new ArchSubsystemNode("sub:core", "Core", "Domain", new[] { "src/Core/**" }, "src/Core"),
                new ArchSubsystemNode("sub:ui", "Ui", "Shell", new[] { "src/Ui/**" }, "src/Ui"),
                new ArchSubsystemNode("sub:contracts", "Contracts", "Shared", new[] { "src/Contracts/**" }, "src/Contracts", ArchSubsystemTier.SharedFoundation)
            },
            edges ?? Array.Empty<ArchSubsystemEdge>());

    private static Dictionary<string, FileSymbolOutline> Outlines(params FileSymbolOutline[] files) =>
        files.ToDictionary(f => f.FilePath, f => f, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void Forbid_RemovesPairFromDrawnEdges_AndRejectsUnknownOrSelf()
    {
        var record = Record(edges: new[] { new ArchSubsystemEdge("edge:sub:core->sub:ui", "sub:core", "sub:ui", 3) });

        var forbidden = ArchForbiddenEdges.Forbid(record, "sub:core", "sub:ui");

        Assert.True(ArchForbiddenEdges.IsForbidden(forbidden, "sub:core", "sub:ui"));
        Assert.Empty(forbidden.SubsystemEdges);
        Assert.Same(forbidden, ArchForbiddenEdges.Forbid(forbidden, "sub:core", "sub:ui")); // already forbidden
        Assert.Same(record, ArchForbiddenEdges.Forbid(record, "sub:core", "sub:missing"));   // unknown end
        Assert.Same(record, ArchForbiddenEdges.Forbid(record, "sub:core", "sub:core"));     // self

        var cleared = ArchForbiddenEdges.Unforbid(forbidden, "sub:core->sub:ui");
        Assert.False(ArchForbiddenEdges.IsForbidden(cleared, "sub:core", "sub:ui"));
        Assert.Equal("Core should not depend on Ui", Assert.Single(ArchForbiddenEdges.Describe(forbidden)).Text);
    }

    [Fact]
    public void Level0Divergence_IsOnlyReportedForRuledPairs_AndCoversFoundations()
    {
        var outlines = Outlines(CoreFile, UiFile, FoundationFile);

        // Core uses Ui with no edge in the record: allowed by default, so nothing to report.
        Assert.Empty(ArchStalenessEvaluator.EvaluateLevel0Divergences(Record(), outlines));

        var red = Assert.Single(ArchStalenessEvaluator.EvaluateLevel0Divergences(
            ArchForbiddenEdges.Forbid(Record(), "sub:core", "sub:ui"), outlines));
        Assert.True(red.IsForbidden);
        Assert.False(red.CanAllow);
        Assert.False(red.CanForbid);
        Assert.StartsWith("Dependency to avoid: Core should not depend on Ui", red.Reason);

        // A Shared Foundation target is normally exempt, but a forbidden pair toward it is still reported.
        var uiUsesFoundation = new FileSymbolOutline("src/Ui/MainWindow.cs", new[]
        {
            new OutlineSymbol("MainWindow", "class", 1, 30, new[] { new OutlineSymbol("Show(StatusCodes codes)", "method", 5, 20) })
        });
        var foundationOutlines = Outlines(uiUsesFoundation, FoundationFile);
        Assert.Empty(ArchStalenessEvaluator.EvaluateLevel0Divergences(Record(), foundationOutlines));
        var toFoundation = Assert.Single(ArchStalenessEvaluator.EvaluateLevel0Divergences(
            ArchForbiddenEdges.Forbid(Record(), "sub:ui", "sub:contracts"), foundationOutlines));
        Assert.True(toFoundation.IsForbidden);
    }

    [Fact]
    public void Level0Builder_NeverDrawsForbiddenPair_KeepsTheRule_AndDrawsItAgainOnceTheRuleIsGone()
    {
        var builder = new DeterministicLevel0Builder();
        var map = new WorkspaceSymbolMapPayload(new[] { CoreFile, UiFile });
        var initial = builder.Build("ws-forbid", map);
        var core = initial.Subsystems.Single(s => s.Title == "Core");
        var ui = initial.Subsystems.Single(s => s.Title == "Ui");
        Assert.Contains(initial.SubsystemEdges, e => e.SourceId == core.Id && e.TargetId == ui.Id); // from the code

        var forbidden = ArchForbiddenEdges.Forbid(initial, core.Id, ui.Id);
        var refreshed = builder.Build("ws-forbid", map, forbidden);
        Assert.DoesNotContain(refreshed.SubsystemEdges, e => e.SourceId == core.Id && e.TargetId == ui.Id);
        Assert.True(ArchForbiddenEdges.IsForbidden(refreshed, core.Id, ui.Id));

        var unruled = builder.Build("ws-forbid", map, ArchForbiddenEdges.Unforbid(refreshed, ArchForbiddenEdges.Key(core.Id, ui.Id)));
        Assert.Contains(unruled.SubsystemEdges, e => e.SourceId == core.Id && e.TargetId == ui.Id);
    }

    [Fact]
    public void Level0Builder_DrawsWhatTheCodeReferencesNow_AddingNewAndDroppingGoneDependencies()
    {
        var builder = new DeterministicLevel0Builder();
        var coreAlone = new FileSymbolOutline("src/Core/Engine.cs", new[] { new OutlineSymbol("Engine", "class", 1, 30) });
        var uiUsesCore = new FileSymbolOutline("src/Ui/MainWindow.cs", new[]
        {
            new OutlineSymbol("MainWindow", "class", 1, 30, new[] { new OutlineSymbol("Show(Engine engine)", "method", 5, 20) })
        });

        var initial = builder.Build("ws-live", new WorkspaceSymbolMapPayload(new[] { coreAlone, UiFile }));
        Assert.Empty(initial.SubsystemEdges);

        // A refresh after code changed: the new dependency is drawn at once, no snapshot holds it back.
        var added = builder.Build("ws-live", new WorkspaceSymbolMapPayload(new[] { coreAlone, uiUsesCore }), initial);
        var edge = Assert.Single(added.SubsystemEdges);
        Assert.Equal(("Ui", "Core"), (Title(added, edge.SourceId), Title(added, edge.TargetId)));
        Assert.Contains("Engine", edge.ReferencedContracts!);

        // The code drops it again: so does the map.
        var dropped = builder.Build("ws-live", new WorkspaceSymbolMapPayload(new[] { coreAlone, UiFile }), added);
        Assert.Empty(dropped.SubsystemEdges);

        static string Title(WorkspaceArchitectureRecord r, string id) => r.Subsystems.Single(s => s.Id == id).Title;
    }

    [Fact]
    public void NewDependencies_ReportsWhatARefreshAdded_KeepsItUntilGone_AndIgnoresFirstLoadsNewProjectsAndLiftedRules()
    {
        var builder = new DeterministicLevel0Builder();
        var coreAlone = new FileSymbolOutline("src/Core/Engine.cs", new[] { new OutlineSymbol("Engine", "class", 1, 30) });
        var uiUsesCore = new FileSymbolOutline("src/Ui/MainWindow.cs", new[]
        {
            new OutlineSymbol("MainWindow", "class", 1, 30, new[] { new OutlineSymbol("Show(Engine engine)", "method", 5, 20) })
        });
        var before = builder.Build("ws-new", new WorkspaceSymbolMapPayload(new[] { coreAlone, UiFile }));
        var after = builder.Build("ws-new", new WorkspaceSymbolMapPayload(new[] { coreAlone, uiUsesCore }), before);

        Assert.Empty(ArchNewDependencies.Track(Array.Empty<ArchNewDependency>(), before: null, after)); // first load

        var found = Assert.Single(ArchNewDependencies.Track(Array.Empty<ArchNewDependency>(), before, after));
        Assert.Equal("New dependency: Ui → Core (uses Engine)", ArchNewDependencies.Describe(after, found));

        // Kept by the next refresh (nothing new then), dropped once the code no longer has it or a rule names it.
        Assert.Equal(new[] { found.Key }, ArchNewDependencies.Track(new[] { found }, after, after).Select(d => d.Key));
        var gone = builder.Build("ws-new", new WorkspaceSymbolMapPayload(new[] { coreAlone, UiFile }), after);
        Assert.Empty(ArchNewDependencies.Track(new[] { found }, after, gone));
        var ruled = ArchForbiddenEdges.Forbid(after, found.SourceId, found.TargetId);
        Assert.Empty(ArchNewDependencies.Track(new[] { found }, after, ruled));

        // A pair that had a rule before is not new when the rule goes and the edge is drawn again.
        Assert.Empty(ArchNewDependencies.Track(Array.Empty<ArchNewDependency>(), ruled, after));

        // A project that appears in this refresh brings its dependencies; they are not drift.
        var docsUsesCore = new FileSymbolOutline("src/Docs/Writer.cs", new[]
        {
            new OutlineSymbol("Writer", "class", 1, 30, new[] { new OutlineSymbol("Write(Engine engine)", "method", 5, 20) })
        });
        var withNewProject = builder.Build("ws-new", new WorkspaceSymbolMapPayload(new[] { coreAlone, uiUsesCore, docsUsesCore }), after);
        Assert.Empty(ArchNewDependencies.Track(Array.Empty<ArchNewDependency>(), after, withNewProject));
    }

    [Fact]
    public void RunScope_CarriesForbiddenRulesToCodeGeneration_EvenWithNothingPinned()
    {
        var record = ArchForbiddenEdges.Forbid(Record(), "sub:core", "sub:ui");

        var rulesOnly = ArchRunScopeBuilder.Resolve(
            new ArchScopeSelection(record, Array.Empty<string>(), ArchNodeScopeMode.StrictNode), symbolMap: null);

        Assert.NotNull(rulesOnly);
        Assert.Null(rulesOnly!.ArchitecturalScopeText);            // discovery and planning see nothing new
        Assert.Empty(rulesOnly.SeededFilePaths);
        Assert.Equal(ArchNodeScopeMode.Seeded, rulesOnly.EffectiveMode); // never a Strict run without pins
        Assert.Contains("Avoid a new dependency: Core should not depend on Ui", rulesOnly.CodeGenScopeText);

        Assert.Null(ArchRunScopeBuilder.Resolve(
            new ArchScopeSelection(Record(), Array.Empty<string>(), ArchNodeScopeMode.Seeded), symbolMap: null));
    }
}
