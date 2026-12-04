using WonderBuild.Architecture;
using WonderBuild.Architecture.Llm;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level1;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Architecture.Tests.Llm;

/// <summary>Review fixes of the rooms work: plumbing rules, portal steps, flow ids, Remap this room, error-branch ids.</summary>
public sealed class ArchRoomReviewFixesTests
{
    private static ArchAnchor At(string file, string symbol) => new(file, symbol, "method", string.Empty);

    // ------------------------------------------------------------------ Plumbing (review #2, #3)

    private static (string, FileSymbolOutline) File(string path, string type, params OutlineSymbol[] members) =>
        (path, new FileSymbolOutline(path, new[] { new OutlineSymbol(type, "class", 1, 900, members) }));

    [Fact]
    public void A_large_module_many_use_is_code_constructors_and_ts_bindings_count_and_a_dto_is_not_behind_a_step()
    {
        var files = new List<(string, FileSymbolOutline)>
        {
            File("src/Run.cs", "Runner", new OutlineSymbol("Run(Parser p, Dto d, Widget w)", "method", 2, 10)),
            // Used by 3 files, uses none, 400 lines: real code, not plumbing.
            File("src/Parser.cs", "Parser", new OutlineSymbol("Parse()", "method", 2, 401)),
            File("src/A.cs", "A", new OutlineSymbol("Go(Parser p)", "method", 2, 5)),
            File("src/B.cs", "B", new OutlineSymbol("Go(Parser p)", "method", 2, 5)),
            // A record: plumbing.
            ("src/Dto.cs", new FileSymbolOutline("src/Dto.cs", new[] { new OutlineSymbol("Dto", "record", 1, 3) })),
            // A constructor only, and a TS module of arrow functions (constants).
            File("src/Widget.cs", "Widget", new OutlineSymbol("Widget(int size)", "constructor", 2, 61)),
            ("src/ui/handlers.ts", new FileSymbolOutline("src/ui/handlers.ts", new[]
            {
                new OutlineSymbol("onSave", "constant", 1, 50), new OutlineSymbol("limit", "constant", 51, 51)
            }))
        };
        var graph = new ArchLevel1Graph("sub:core",
            new[] { new ArchStepNode("step:run", "sub:core", "Run", "r", Anchors: new[] { At("src/Run.cs", "Runner.Run") }) },
            Array.Empty<ArchStepEdge>());

        var signals = ArchRoomSignals.Compute(graph, files, bigMapMinSteps: 1);

        Assert.DoesNotContain("src/Parser.cs", signals.Plumbing);
        Assert.Contains("src/Dto.cs", signals.Plumbing);
        var run = signals.For("step:run")!;
        // The DTO it reaches is not "behind it"; the parser and the constructor-only class are.
        Assert.Equal(new[] { "src/Parser.cs", "src/Widget.cs" }, run.Files);
        Assert.Equal(400 + 60, run.Lines);
        Assert.Equal(50, ArchRoomSignals.MethodLines(files.Single(f => f.Item1 == "src/ui/handlers.ts").Item2.Symbols));
        Assert.True(ArchSymbolUtilities.IsMethodKind("constructor"));
    }

    // ------------------------------------------------------------------ Portal steps (review #4)

    [Fact]
    public void An_update_and_map_the_rest_give_a_portal_the_id_its_step_got_or_none()
    {
        var existing = new ArchLevel1Graph("sub:core",
            new[] { new ArchStepNode("step:run", "sub:core", "Run", "r", Anchors: new[] { At("src/Run.cs", "Runner.Run") }) },
            Array.Empty<ArchStepEdge>());
        // The model renamed the step (same anchor) and points its portals at the new id and at a step it dropped.
        var update = new ArchLevel1Graph("sub:core",
            new[] { new ArchStepNode("step:run_it", "sub:core", "Run", "r", Anchors: new[] { At("src/Run.cs", "Runner.Run") }) },
            Array.Empty<ArchStepEdge>(),
            Portals: new[]
            {
                new ArchExternalPortal("p1", "sub:ui", null, "UI", FromStepId: "step:run_it"),
                new ArchExternalPortal("p2", "sub:db", null, "DB", FromStepId: "step:gone")
            });

        var merged = ArchPatchReconciler.MergeLevel1(existing, update);
        Assert.Equal(new string?[] { "step:run", null }, merged.Portals!.Select(p => p.FromStepId));

        // Map the rest: a new step whose id is taken counts up, and its portal follows it.
        var rest = new ArchLevel1Graph("sub:core",
            new[] { new ArchStepNode("step:run", "sub:core", "Export", "e", Anchors: new[] { At("src/Export.cs", "Exporter.Export") }, FlowId: "flow:x") },
            Array.Empty<ArchStepEdge>(),
            Portals: new[] { new ArchExternalPortal("p", "sub:files", null, "Files", FromStepId: "step:run") },
            Flows: new[] { new ArchLevel1Flow("flow:x", "Export") });
        var appended = ArchPatchReconciler.AppendLevel1(existing, rest);
        Assert.Equal("step:run-2", appended.Portals!.Single().FromStepId);
    }

    // ------------------------------------------------------------------ Flow ids (review #5)

    [Fact]
    public void The_lobby_made_for_added_flows_has_the_models_id_and_an_update_matching_by_title_keeps_its_flag_and_focus()
    {
        var oneFlow = new ArchLevel1Graph("sub:core",
            new[] { new ArchStepNode("step:run", "sub:core", "Run", "r", Anchors: new[] { At("src/Run.cs", "Runner.Run") }) },
            Array.Empty<ArchStepEdge>());
        var rest = new ArchLevel1Graph("sub:core",
            new[]
            {
                new ArchStepNode("step:export", "sub:core", "Export", "e", Anchors: new[] { At("src/Export.cs", "Exporter.Export") }, FlowId: "flow:x"),
                new ArchStepNode("step:write", "sub:core", "Write", "w", Anchors: new[] { At("src/Export.cs", "Exporter.Write") }, FlowId: "flow:x"),
                new ArchStepNode("step:close", "sub:core", "Close", "c", Anchors: new[] { At("src/Export.cs", "Exporter.Close") }, FlowId: "flow:x")
            },
            Array.Empty<ArchStepEdge>(),
            Flows: new[] { new ArchLevel1Flow("flow:x", "Export") });

        var appended = ArchPatchReconciler.AppendLevel1(oneFlow, rest);
        string mainId = ArchSymbolUtilities.CreateSlugId("flow:sub:core", "Main flow");
        Assert.Equal(mainId, appended.SafeFlows.Single(f => f.IsMain).Id);

        // A flow stored under an older id ("…:main") with a focus text, and an Update naming it "Main flow" again.
        var stored = appended with
        {
            Flows = appended.SafeFlows.Select(f => f.IsMain ? f with { Id = "flow:sub:core:main", MapFocus = "keep retries" } : f).ToList(),
            Steps = appended.Steps.Select(s => s.FlowId == mainId ? s with { FlowId = "flow:sub:core:main" } : s).ToList()
        };
        var update = new ArchLevel1Graph("sub:core",
            new[]
            {
                new ArchStepNode("step:run", "sub:core", "Run", "r", Anchors: new[] { At("src/Run.cs", "Runner.Run") }, FlowId: mainId),
                new ArchStepNode("step:export", "sub:core", "Export", "e", Anchors: new[] { At("src/Export.cs", "Exporter.Export") }, FlowId: "flow:sub:core:export")
            },
            Array.Empty<ArchStepEdge>(),
            Flows: new[] { new ArchLevel1Flow(mainId, "Main flow"), new ArchLevel1Flow("flow:sub:core:export", "Export") });

        var merged = ArchPatchReconciler.MergeLevel1(stored, update);

        var main = merged.SafeFlows.Single(f => f.Title == "Main flow");
        Assert.Equal(("flow:sub:core:main", true, "keep retries"), (main.Id, main.IsMain, main.MapFocus));
        Assert.Equal(2, merged.SafeFlows.Count);
        Assert.Equal("flow:sub:core:main", merged.Steps.Single(s => s.Id == "step:run").FlowId);
    }

    // ------------------------------------------------------------------ Remap this room (review #6)

    [Fact]
    public void Remapping_a_room_keeps_a_door_step_and_a_pinned_step_and_replaces_the_rooms_portals()
    {
        var graph = new ArchLevel1Graph("sub:core",
            new[]
            {
                new ArchStepNode("step:m", "sub:core", "M", "m", FlowId: "f:main"),
                new ArchStepNode("step:a", "sub:core", "A", "a", Anchors: new[] { At("src/R.cs", "R.A") }, FlowId: "f:room"),
                new ArchStepNode("step:door", "sub:core", "Door", "d", Anchors: new[] { At("src/R.cs", "R.Door") }, FlowId: "f:room"),
                new ArchStepNode("step:m-2", "sub:core", "Pinned", "kept summary", Kind: ArchStepKind.Decision,
                    Anchors: new[] { At("src/R.cs", "R.Pin") }, IsUserPinned: true, FlowId: "f:room"),
                new ArchStepNode("step:child", "sub:core", "Child", "c", FlowId: "f:child")
            },
            new[]
            {
                new ArchStepEdge("e1", "step:m", "step:a"),
                new ArchStepEdge("e2", "step:a", "step:door", IsErrorBranch: true, IsUserEdited: true)
            },
            Portals: new[] { new ArchExternalPortal("portal:sub:core:1", "sub:ui", null, "UI", FromStepId: "step:a") },
            Flows: new[]
            {
                new ArchLevel1Flow("f:main", "Main", IsMain: true),
                new ArchLevel1Flow("f:room", "Room", ParentStepId: "step:m"),
                new ArchLevel1Flow("f:child", "Child", ParentStepId: "step:door")
            });
        // The answer keeps A, drops the door and the pinned step, adds one whose id ("step:m") is taken outside the room,
        // returns the user-edited pair as a normal edge, and the room's UI portal from A again.
        var answer = new ArchLevel1Graph("sub:core",
            new[]
            {
                new ArchStepNode("step:a", "sub:core", "A2", "a", Anchors: new[] { At("src/R.cs", "R.A") }),
                new ArchStepNode("step:m", "sub:core", "New", "n", Anchors: new[] { At("src/R.cs", "R.New") })
            },
            new[] { new ArchStepEdge("x", "step:a", "step:door") },
            Portals: new[] { new ArchExternalPortal("p", "sub:ui", null, "UI", FromStepId: "step:a") });

        var next = ArchPatchReconciler.ReplaceRoom(graph, answer, "f:room");

        var ids = next.Steps.Select(s => s.Id).ToList();
        Assert.Contains("step:door", ids);                 // the child room still hangs from it
        Assert.Contains("step:m-2", ids);                  // the pinned step stays under its own id
        Assert.Contains("step:m-3", ids);                  // the new step counts past it instead of taking it
        var pinned = next.Steps.Single(s => s.Id == "step:m-2");
        Assert.Equal(("kept summary", ArchStepKind.Decision), (pinned.BehaviorSummary, pinned.Kind));
        Assert.Equal("step:door", ArchRoomTree.From(next)!.Find("f:child")!.ParentStepId);
        // The user's error edge stays alone on its pair; the room's portal is there once.
        Assert.Single(next.Edges, e => e.PairKey == "step:a->step:door");
        Assert.Single(next.Portals!, p => p.TargetSubsystemId == "sub:ui");
    }

    // ------------------------------------------------------------------ Error-branch ids (review #8)

    [Fact]
    public void A_pairs_two_branches_have_two_ids_and_deleting_one_keeps_the_other_on_update()
    {
        Assert.NotEqual(ArchStepEdge.IdFor("a", "b", false), ArchStepEdge.IdFor("a", "b", true));

        // A map saved before: both branches share one id.
        var stored = new[] { new ArchStepEdge("edge:a->b", "a", "b"), new ArchStepEdge("edge:a->b", "a", "b", IsErrorBranch: true) };
        var unique = ArchStepEdge.WithUniqueIds(stored);
        Assert.Equal(new[] { "edge:a->b", "edge:a->b:error" }, unique.Select(e => e.Id));
        Assert.Same(unique, ArchStepEdge.WithUniqueIds(unique));

        // The error branch was deleted on its own: an Update brings back neither it nor drops the normal one.
        var existing = new ArchLevel1Graph("sub:core",
            new[] { new ArchStepNode("a", "sub:core", "A", "a"), new ArchStepNode("b", "sub:core", "B", "b") },
            new[] { unique[0] },
            RemovedEdgeKeys: new[] { ArchStepEdge.BranchKeyFor("a->b", true) });
        var update = existing with { Edges = stored.Select(e => e with { Id = ArchStepEdge.IdFor("a", "b", e.IsErrorBranch) }).ToList(), RemovedEdgeKeys = null };

        var merged = ArchPatchReconciler.MergeLevel1(existing, update);

        var edge = Assert.Single(merged.Edges);
        Assert.False(edge.IsErrorBranch);
    }

    // ------------------------------------------------------------------ Second review

    [Fact]
    public void An_update_with_both_branches_of_a_pair_keeps_both_when_the_user_edited_the_normal_one()
    {
        var steps = new[] { new ArchStepNode("a", "sub:core", "A", "a"), new ArchStepNode("b", "sub:core", "B", "b") };
        var edited = new ArchStepEdge(ArchStepEdge.IdFor("a", "b", false), "a", "b", ConditionLabel: "mine", IsUserEdited: true);
        var existing = new ArchLevel1Graph("sub:core", steps, new[] { edited });
        var update = existing with
        {
            Edges = new[]
            {
                new ArchStepEdge(ArchStepEdge.IdFor("a", "b", false), "a", "b", ConditionLabel: "model"),
                new ArchStepEdge(ArchStepEdge.IdFor("a", "b", true), "a", "b", IsErrorBranch: true)
            }
        };

        var merged = ArchPatchReconciler.MergeLevel1(existing, update);

        Assert.Equal(2, merged.Edges.Count);
        Assert.Equal("mine", merged.Edges.Single(e => !e.IsErrorBranch).ConditionLabel);
        Assert.Single(merged.Edges, e => e.IsErrorBranch);

        // The model returning only the other branch is still the user's toggle: the edited edge wins.
        var toggled = ArchPatchReconciler.MergeLevel1(existing, existing with { Edges = new[] { update.Edges[1] } });
        Assert.Same(edited, Assert.Single(toggled.Edges));
    }

    [Fact]
    public void A_steps_files_are_nearest_first_and_its_room_clears_the_models_hint()
    {
        var files = new List<(string, FileSymbolOutline)>
        {
            File("src/Run.cs", "Runner", new OutlineSymbol("Run(Zeta z)", "method", 2, 10)),
            File("src/Zeta.cs", "Zeta", new OutlineSymbol("Go(Alpha a)", "method", 2, 100)),
            File("src/Alpha.cs", "Alpha", new OutlineSymbol("Work()", "method", 2, 100))
        };
        var graph = new ArchLevel1Graph("sub:core",
            new[] { new ArchStepNode("step:run", "sub:core", "Run", "r", Anchors: new[] { At("src/Run.cs", "Runner.Run") }, RoomHint: "dense") },
            Array.Empty<ArchStepEdge>());

        // Zeta is one hop away, Alpha two: the budget drops Alpha first.
        Assert.Equal(new[] { "src/Zeta.cs", "src/Alpha.cs" }, ArchRoomSignals.Compute(graph, files, bigMapMinSteps: 1).For("step:run")!.Files);

        var room = new ArchLevel1Graph("sub:core",
            new[] { new ArchStepNode("step:zeta", "sub:core", "Go", "g", Anchors: new[] { At("src/Zeta.cs", "Zeta.Go") }) },
            Array.Empty<ArchStepEdge>());
        var (expanded, roomId) = ArchPatchReconciler.AppendRoom(graph, room, "step:run", "Inside Run");
        Assert.NotNull(roomId);
        Assert.Null(expanded.Steps.Single(s => s.Id == "step:run").RoomHint);
    }

    [Fact]
    public void A_hand_over_from_a_step_in_no_flow_makes_the_lobby_the_rooms_parent()
    {
        var graph = new ArchLevel1Graph("sub:core",
            new[]
            {
                new ArchStepNode("m", "sub:core", "M", "m", FlowId: "flow:main"),
                new ArchStepNode("u", "sub:core", "U", "u"),
                new ArchStepNode("x", "sub:core", "X", "x", FlowId: "flow:b")
            },
            new[] { new ArchStepEdge("edge:u->x", "u", "x") },
            Flows: new[] { new ArchLevel1Flow("flow:main", "Main", IsMain: true), new ArchLevel1Flow("flow:b", "B") });

        var room = ArchRoomTree.From(graph)!.Find("flow:b")!;

        Assert.Equal("flow:main", room.ParentFlowId);
        Assert.Equal("u", room.ParentStepId);
    }

    // ------------------------------------------------------------------ Third review

    private static ArchStepNode S(string id, string? flow = null, string? anchor = null, bool pinned = false) =>
        new(id, "sub:core", id, id, Anchors: anchor == null ? null : new[] { At("src/R.cs", anchor) }, IsUserPinned: pinned, FlowId: flow);

    [Fact]
    public void A_toggled_or_older_error_edge_and_a_new_normal_branch_get_two_ids()
    {
        // Toggled to an error path by hand, it kept its pair's normal id; the Update returns both branches.
        var existing = new ArchLevel1Graph("sub:core", new[] { S("a"), S("b") },
            new[] { new ArchStepEdge("edge:a->b", "a", "b", IsErrorBranch: true, IsUserEdited: true) });
        var update = existing with
        {
            Edges = new[] { new ArchStepEdge(ArchStepEdge.IdFor("a", "b", false), "a", "b"), new ArchStepEdge(ArchStepEdge.IdFor("a", "b", true), "a", "b", IsErrorBranch: true) }
        };
        var merged = ArchPatchReconciler.MergeLevel1(existing, update);
        Assert.Equal(2, merged.Edges.Count);
        Assert.Equal(2, merged.Edges.Select(e => e.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.True(merged.Edges.Single(e => e.IsErrorBranch).IsUserEdited);

        // An error edge saved before error branches had their own id, and Map the rest adds the normal branch.
        var older = new ArchLevel1Graph("sub:core", new[] { S("a"), S("b") },
            new[] { new ArchStepEdge("edge:a->b", "a", "b", IsErrorBranch: true) });
        var added = ArchPatchReconciler.AppendLevel1(older, new ArchLevel1Graph("sub:core", new[] { S("c", anchor: "R.C") },
            new[] { new ArchStepEdge("x", "a", "b") }));
        Assert.Equal(2, added.Edges.Count(e => e.PairKey == "a->b"));
        Assert.Equal(added.Edges.Count, added.Edges.Select(e => e.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Remapping_a_room_keeps_the_models_other_branch_of_an_edited_pair_and_the_users_toggle()
    {
        var graph = new ArchLevel1Graph("sub:core",
            new[] { S("m", "f:main"), S("a", "f:room", "R.A"), S("d", "f:room", "R.D") },
            new[] { new ArchStepEdge(ArchStepEdge.IdFor("a", "d", false), "a", "d", ConditionLabel: "mine", IsUserEdited: true) },
            Flows: new[] { new ArchLevel1Flow("f:main", "Main", IsMain: true), new ArchLevel1Flow("f:room", "Room", ParentStepId: "m") });
        var both = new ArchLevel1Graph("sub:core", new[] { S("a", anchor: "R.A"), S("d", anchor: "R.D") },
            new[] { new ArchStepEdge("x", "a", "d"), new ArchStepEdge("y", "a", "d", IsErrorBranch: true) });

        var next = ArchPatchReconciler.ReplaceRoom(graph, both, "f:room");
        Assert.Equal("mine", next.Edges.Single(e => e.PairKey == "a->d" && !e.IsErrorBranch).ConditionLabel);
        Assert.Single(next.Edges, e => e.PairKey == "a->d" && e.IsErrorBranch);

        // Only the error branch back: the user's normal edge stands for it (they toggled it).
        var toggled = ArchPatchReconciler.ReplaceRoom(graph, both with { Edges = new[] { both.Edges[1] } }, "f:room");
        Assert.Equal("mine", Assert.Single(toggled.Edges, e => e.PairKey == "a->d").ConditionLabel);
    }

    [Fact]
    public void Map_the_rest_keeps_a_new_steps_portal_beside_one_to_the_same_project_from_another_step()
    {
        var existing = new ArchLevel1Graph("sub:core", new[] { S("m", anchor: "R.M") }, Array.Empty<ArchStepEdge>(),
            Portals: new[] { new ArchExternalPortal("portal:sub:core:1", "sub:ui", null, "UI", FromStepId: "m") });
        var incoming = new ArchLevel1Graph("sub:core", new[] { S("c", anchor: "R.C") }, Array.Empty<ArchStepEdge>(),
            Portals: new[] { new ArchExternalPortal("p", "sub:ui", null, "UI", FromStepId: "c") });

        var next = ArchPatchReconciler.AppendLevel1(existing, incoming);

        Assert.Equal(2, next.Portals!.Count(p => p.TargetSubsystemId == "sub:ui"));
        Assert.Contains(next.Portals!, p => p.FromStepId == "c");
    }

    [Fact]
    public void Remapping_a_room_never_gives_an_unmatched_step_the_id_of_an_old_step_matched_later()
    {
        var graph = new ArchLevel1Graph("sub:core",
            new[] { S("out", "f:main"), S("old", "f:room", "R.Old"), S("out-2", "f:room", "R.Y") },
            Array.Empty<ArchStepEdge>(),
            Flows: new[] { new ArchLevel1Flow("f:main", "Main", IsMain: true), new ArchLevel1Flow("f:room", "Room", ParentStepId: "out") });
        // The first step's id is taken outside the room and it matches nothing; the second matches "out-2" by its anchor.
        var answer = new ArchLevel1Graph("sub:core", new[] { S("out", anchor: "R.Z"), S("q", anchor: "R.Y") }, Array.Empty<ArchStepEdge>());

        var next = ArchPatchReconciler.ReplaceRoom(graph, answer, "f:room");

        var ids = next.Steps.Select(s => s.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains("out-2", ids);
    }
}
