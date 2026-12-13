using System.Text.Json;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Runs;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Architecture.Tests;

public sealed class ArchSubsystemGroupingTests
{
    private static ArchSubsystemNode Sub(string root, ArchSubsystemTier tier = ArchSubsystemTier.Primary) =>
        new(ArchSymbolUtilities.CreateSlugId("sub", root), root[(root.LastIndexOf('/') + 1)..], "s", new[] { $"{root}/**" }, root, tier, FileCount: 2);

    private static WorkspaceArchitectureRecord Record(params ArchSubsystemNode[] subs) =>
        WorkspaceArchitectureRecord.Empty("ws") with { Subsystems = subs };

    private static ArchSubsystemNode[] TwentyProjects() =>
        new[]
        {
            "Acme.Core.Domain", "Acme.Core.Billing", "Acme.Core.Ledger", "Acme.Core.Pricing", "Acme.Core.Rules", "Acme.Core.Events", "Acme.Core.Tax",
            "Acme.Ui.Web", "Acme.Ui.Admin", "Acme.Ui.Mobile", "Acme.Ui.Shared.Controls", "Acme.Ui.Desktop", "Acme.Ui.Kiosk",
            "Acme.Infra.Db", "Acme.Infra.Queue", "Acme.Infra.Cache", "Acme.Infra.Storage", "Acme.Infra.Email",
            "Acme.Tools", "Acme"
        }.Select(n => Sub($"src/{n}")).ToArray();

    [Fact]
    public void Auto_group_groups_a_twenty_project_solution_by_name_ignoring_the_shared_product_prefix()
    {
        var subs = TwentyProjects().Append(Sub("tests/Acme.Core.Tests", ArchSubsystemTier.TestSuite))
            .Append(Sub("src/Acme.Contracts", ArchSubsystemTier.SharedFoundation)).ToArray();
        var record = Record(subs);
        Assert.Equal(20, ArchSubsystemGrouping.UngroupedPrimaryCount(record));

        var grouped = ArchSubsystemGrouping.AutoGroup(record);
        var groups = grouped.SubsystemGroups!;

        Assert.Equal(new[] { "grp:core", "grp:infra", "grp:ui" }, groups.Select(g => g.Id).ToArray());
        Assert.Equal(new[] { "Core", "Infra", "Ui" }, groups.Select(g => g.Title).ToArray());
        Assert.Equal(7, groups.Single(g => g.Title == "Core").MemberIds.Count);
        Assert.Equal(6, groups.Single(g => g.Title == "Ui").MemberIds.Count);
        Assert.Equal(5, groups.Single(g => g.Title == "Infra").MemberIds.Count);
        Assert.All(groups, g => Assert.Equal(ArchSubsystemGroup.AutoSource, g.Source));
        Assert.Equal(2, ArchSubsystemGrouping.UngroupedPrimaryCount(grouped)); // Acme.Tools and Acme stay ungrouped
        Assert.DoesNotContain(groups.SelectMany(g => g.MemberIds), id => id.Contains("tests") || id.Contains("contracts"));

        // Deterministic: input order does not matter, and a second run changes nothing.
        var shuffled = Record(subs.Reverse().ToArray());
        var again = ArchSubsystemGrouping.AutoGroup(shuffled).SubsystemGroups!;
        Assert.Equal(groups.Select(g => (g.Id, g.Title, string.Join(",", g.MemberIds))), again.Select(g => (g.Id, g.Title, string.Join(",", g.MemberIds))));
        Assert.Same(grouped, ArchSubsystemGrouping.AutoGroup(grouped));
    }

    [Fact]
    public void Auto_group_never_touches_user_edited_groups_and_makes_no_singletons()
    {
        var subs = TwentyProjects();
        var mine = new ArchSubsystemGroup("grp:mine", "Money", "my note",
            new[] { subs[1].Id, subs[2].Id, subs[13].Id }, IsUserEdited: true, SavedX: 10, SavedY: 20);
        var record = Record(subs) with { SubsystemGroups = new[] { mine } };

        var groups = ArchSubsystemGrouping.AutoGroup(record).SubsystemGroups!;

        Assert.Same(mine, groups[0]);
        var memberships = groups.SelectMany(g => g.MemberIds).ToList();
        Assert.Equal(memberships.Count, memberships.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(5, groups.Single(g => g.Id == "grp:core").MemberIds.Count);
        Assert.Equal(4, groups.Single(g => g.Id == "grp:infra").MemberIds.Count);
        Assert.All(groups, g => Assert.True(g.MemberIds.Count >= 2));

        // Two projects only: no shared segment after the product name, so nothing is grouped.
        var pair = Record(Sub("src/Acme.Api"), Sub("src/Acme.Web"));
        Assert.Empty(ArchSubsystemGrouping.AutoGroup(pair).SubsystemGroups!);
    }

    [Fact]
    public void A_few_root_projects_of_another_name_do_not_put_the_whole_product_into_one_group()
    {
        // The product family (most projects) plus a few repository-root tools that do not start with its name.
        var family = new[]
        {
            "src/Acme.Core", "src/Acme.Core.Llm", "src/Acme.Core.Orchestration",
            "src/Acme.Presentation", "src/Acme.Presentation.Common", "src/Acme.Presentation.Staging",
            "src/Acme.Brain.Godot", "src/Acme.Brain.Wpf",
            "src/Acme.Contracts", "src/Acme.Persistence.LiteDb", "Acme.Locator"
        }.Select(r => Sub(r));
        var outsiders = new[] { "chat-gateway", "mail-relay", "relay-common", "ToolGen", "tools-lint", "tools-format" }.Select(r => Sub(r));
        var subs = family.Concat(outsiders).ToArray();

        var groups = ArchSubsystemGrouping.AutoGroup(Record(subs)).SubsystemGroups!;

        Assert.Equal(new[] { "Brain", "Core", "Other", "Presentation", "tools" }, groups.Select(g => g.Title).OrderBy(t => t, StringComparer.Ordinal).ToArray());
        Assert.Equal(3, groups.Single(g => g.Title == "Core").MemberIds.Count);
        Assert.Equal(4, groups.Single(g => g.Title == ArchSubsystemGrouping.OtherGroupTitle).MemberIds.Count);
        Assert.Equal(2, groups.Single(g => g.Title == "tools").MemberIds.Count);
        // Family projects without a partner stay on their own cards.
        var grouped = groups.SelectMany(g => g.MemberIds).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(subs.Single(s => s.Title == "Acme.Contracts").Id, grouped);
        Assert.DoesNotContain(subs.Single(s => s.Title == "Acme.Locator").Id, grouped);

        // A map saved with the old grouping (the whole product in one auto group) is regrouped once; this one is not.
        var giant = new ArchSubsystemGroup("grp:acme", "Acme", "s", family.Select(s => s.Id).ToArray(), false, null, null, ArchSubsystemGroup.AutoSource);
        Assert.True(ArchSubsystemGrouping.HasOversizedAutoGroup(Record(subs) with { SubsystemGroups = new[] { giant } }));
        Assert.False(ArchSubsystemGrouping.HasOversizedAutoGroup(ArchSubsystemGrouping.AutoGroup(Record(subs))));
        Assert.False(ArchSubsystemGrouping.HasOversizedAutoGroup(Record(subs) with { SubsystemGroups = new[] { giant with { IsUserEdited = true } } }));
    }

    [Fact]
    public void Auto_group_falls_back_to_a_shared_parent_folder_that_not_every_project_shares()
    {
        var record = Record(Sub("services/billing"), Sub("services/orders"), Sub("apps/web"), Sub("apps/admin"), Sub("tools"));

        var groups = ArchSubsystemGrouping.AutoGroup(record).SubsystemGroups!;

        Assert.Equal(new[] { "grp:apps", "grp:services" }, groups.Select(g => g.Id).ToArray());
        Assert.Equal("services", groups[1].Title);

        // A folder every project is in (src/) is no group.
        Assert.Empty(ArchSubsystemGrouping.AutoGroup(Record(Sub("src/billing"), Sub("src/orders"))).SubsystemGroups!);
    }

    [Fact]
    public void The_builder_keeps_groups_across_refreshes_prunes_gone_members_and_leaves_new_projects_ungrouped()
    {
        static FileSymbolOutline File(string path, string type) =>
            new(path, new[] { new OutlineSymbol(type, "class", 1, 20, new[] { new OutlineSymbol("Run()", "method", 3, 9) }) });

        var builder = new DeterministicLevel0Builder();
        var first = builder.Build("ws", new WorkspaceSymbolMapPayload(new[]
        {
            File("src/Acme.Core.A/A.cs", "A"), File("src/Acme.Core.B/B.cs", "B"),
            File("src/Acme.Ui.Web/W.cs", "W"), File("src/Acme.Ui.Admin/M.cs", "M"), File("src/Acme.Tools/T.cs", "T")
        }, WorkspaceRoot: "C:/Fake"));
        var grouped = ArchSubsystemGrouping.AutoGroup(first);
        Assert.Equal(new[] { "grp:core", "grp:ui" }, grouped.SubsystemGroups!.Select(g => g.Id).ToArray());

        // Same map: groups survive untouched.
        var same = builder.Build("ws", new WorkspaceSymbolMapPayload(new[]
        {
            File("src/Acme.Core.A/A.cs", "A"), File("src/Acme.Core.B/B.cs", "B"),
            File("src/Acme.Ui.Web/W.cs", "W"), File("src/Acme.Ui.Admin/M.cs", "M"), File("src/Acme.Tools/T.cs", "T")
        }, WorkspaceRoot: "C:/Fake"), existing: grouped);
        Assert.Equal(grouped.SubsystemGroups!.Select(g => g.Id), same.SubsystemGroups!.Select(g => g.Id));

        // Core.B is gone (Core group falls under two members), Core.C is new (ungrouped).
        var refreshed = builder.Build("ws", new WorkspaceSymbolMapPayload(new[]
        {
            File("src/Acme.Core.A/A.cs", "A"), File("src/Acme.Core.C/C.cs", "C"),
            File("src/Acme.Ui.Web/W.cs", "W"), File("src/Acme.Ui.Admin/M.cs", "M"), File("src/Acme.Tools/T.cs", "T")
        }, WorkspaceRoot: "C:/Fake"), existing: same);

        var ui = Assert.Single(refreshed.SubsystemGroups!);
        Assert.Equal("grp:ui", ui.Id);
        Assert.Equal(2, ui.MemberIds.Count);
        Assert.Equal(3, ArchSubsystemGrouping.UngroupedPrimaryCount(refreshed));

        // A member moved to Foundations leaves its group.
        var promoted = refreshed with
        {
            Subsystems = refreshed.Subsystems.Select(s => s.Id == ui.MemberIds[0] ? s with { Tier = ArchSubsystemTier.SharedFoundation, IsUserPinned = true } : s).ToList()
        };
        var afterTier = builder.Build("ws", new WorkspaceSymbolMapPayload(new[]
        {
            File("src/Acme.Core.A/A.cs", "A"), File("src/Acme.Core.C/C.cs", "C"),
            File("src/Acme.Ui.Web/W.cs", "W"), File("src/Acme.Ui.Admin/M.cs", "M"), File("src/Acme.Tools/T.cs", "T")
        }, WorkspaceRoot: "C:/Fake"), existing: promoted);
        Assert.Empty(afterTier.SubsystemGroups!);
    }

    [Fact]
    public void A_record_saved_before_groups_existed_still_loads()
    {
        var old = Record(Sub("src/A"));
        string json = JsonSerializer.Serialize(old);
        using var doc = JsonDocument.Parse(json);
        var trimmed = doc.RootElement.EnumerateObject().Where(p => p.Name != nameof(WorkspaceArchitectureRecord.SubsystemGroups))
            .ToDictionary(p => p.Name, p => p.Value.Clone());
        var loaded = JsonSerializer.Deserialize<WorkspaceArchitectureRecord>(JsonSerializer.Serialize(trimmed))!;
        Assert.Null(loaded.SubsystemGroups);
        Assert.Empty(ArchSubsystemGrouping.EffectiveGroups(loaded));

        var withGroup = old with { SubsystemGroups = new[] { new ArchSubsystemGroup("grp:x", "X", null, new[] { "a", "b" }, SavedX: 1.5) } };
        var roundTrip = JsonSerializer.Deserialize<WorkspaceArchitectureRecord>(JsonSerializer.Serialize(withGroup))!;
        Assert.Equal(1.5, Assert.Single(roundTrip.SubsystemGroups!).SavedX);
    }

    [Fact]
    public void Aggregation_sums_edges_hides_internal_ones_and_folds_divergences_red_when_any_is_forbidden()
    {
        var groupOfMember = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["sub:a1"] = "grp:a", ["sub:a2"] = "grp:a", ["sub:b1"] = "grp:b", ["sub:b2"] = "grp:b"
        };
        var edges = new[]
        {
            new ArchSubsystemEdge("e1", "sub:a1", "sub:b1", 3, new[] { "X" }),
            new ArchSubsystemEdge("e2", "sub:a2", "sub:b2", 4, new[] { "Y", "X" }),
            new ArchSubsystemEdge("e3", "sub:a1", "sub:a2", 9),               // inside group a: hidden
            new ArchSubsystemEdge("e4", "sub:a1", "sub:solo", 2),             // to an ungrouped subsystem
            new ArchSubsystemEdge("e5", "sub:solo", "sub:other", 1)           // between ungrouped: kept as is
        };

        var folded = ArchSubsystemGrouping.AggregateEdges(edges, groupOfMember);

        Assert.Equal(3, folded.Count);
        var ab = folded.Single(e => e.SourceId == "grp:a" && e.TargetId == "grp:b");
        Assert.Equal(7, ab.ReferenceCount);
        Assert.Equal(new[] { "X", "Y" }, ab.ReferencedContracts);
        Assert.Contains(folded, e => e.SourceId == "grp:a" && e.TargetId == "sub:solo" && e.ReferenceCount == 2);
        Assert.Same(edges[4], folded.Single(e => e.SourceId == "sub:solo"));

        var divergences = new[]
        {
            new ArchDivergenceEdge("sub:a1", "sub:b1", "L0", "a1 uses b1"),
            new ArchDivergenceEdge("sub:a2", "sub:b2", "L0", "a2 uses b2", IsForbidden: true),
            new ArchDivergenceEdge("sub:a1", "sub:a2", "L0", "inside"),
            new ArchDivergenceEdge("sub:b1", "sub:solo", "L0", "b1 uses solo")
        };
        var foldedDiv = ArchSubsystemGrouping.AggregateDivergences(divergences, groupOfMember);

        Assert.Equal(2, foldedDiv.Count);
        var red = foldedDiv.Single(d => d.SourceNodeId == "grp:a");
        Assert.True(red.IsForbidden);
        Assert.Equal("grp:b", red.TargetNodeId);
        Assert.Contains("+1 more", red.Reason);
        Assert.False(foldedDiv.Single(d => d.SourceNodeId == "grp:b").IsForbidden);
    }

    [Fact]
    public void Group_badges_aggregate_member_staleness_overlays_scope_and_pins()
    {
        var group = new ArchSubsystemGroup("grp:g", "G", null, new[] { "sub:a", "sub:b" });
        ArchSubsystemStalenessResult St(string id, ArchNodeStaleness s, int broken, int drifted) =>
            new(id, s, broken, drifted, 0, Array.Empty<string>(), new Dictionary<string, ArchStepStalenessResult>(), Array.Empty<ArchDivergenceEdge>());
        var report = new ArchEvaluationReport(true,
            new Dictionary<string, ArchSubsystemStalenessResult>
            {
                ["sub:a"] = St("sub:a", ArchNodeStaleness.Drifted, 0, 2),
                ["sub:b"] = St("sub:b", ArchNodeStaleness.Broken, 1, 0)
            },
            Array.Empty<ArchDivergenceEdge>());
        var overlays = new Dictionary<string, ArchLiveContextOverlay>
        {
            ["sub:a"] = new("sub:a", 2, 1, new[] { 3 }, 0, IsBlastRadius: false, IsActiveFile: true),
            ["sub:b"] = new("sub:b", 1, 1, new[] { 1, 3 }, 0, IsBlastRadius: true, IsActiveFile: false)
        };
        var filter = new ArchCanvasFilterResult(ArchCanvasFilterMode.All,
            new HashSet<string> { "sub:a", "sub:b" },
            new Dictionary<string, ArchScopeCoverageResult>
            {
                ["sub:a"] = new("sub:a", ArchScopeCoverageKind.Full, 1, 1, "☌", null, 1.0, true),
                ["sub:b"] = new("sub:b", ArchScopeCoverageKind.OutOfScope, 0, 1, null, null, 0.55, false)
            },
            Array.Empty<ArchScopePortalStub>());

        var badges = ArchSubsystemGrouping.AggregateBadges(group, report, overlays, filter, new[] { "sub:a" });

        Assert.Equal(ArchNodeStaleness.Broken, badges.Staleness);
        Assert.Equal("1 stale · 2 drifted", badges.StalenessText);
        Assert.Equal("Staged: 3 changes · 2 files", badges.StagedBadgeText);
        Assert.Equal("Planned: #1, #3", badges.PlannedBadgeText);
        Assert.True(badges.IsBlastRadius);
        Assert.True(badges.IsActiveFile);
        Assert.Equal(1, badges.InScopeMemberCount);
        Assert.False(badges.AllMembersPinned);
        Assert.Equal(1.0, badges.CardOpacity);
    }

    [Fact]
    public void Group_badge_text_follows_the_worst_state_when_a_member_drifts_only_through_unmapped_files()
    {
        // sub:a has new unmapped files (Drifted with no drifted step); sub:b has one edited step.
        var group = new ArchSubsystemGroup("grp:g", "G", null, new[] { "sub:a", "sub:b" });
        var report = new ArchEvaluationReport(true,
            new Dictionary<string, ArchSubsystemStalenessResult>
            {
                ["sub:a"] = new("sub:a", ArchNodeStaleness.Drifted, 0, 0, 0, new[] { "src/a/New1.cs", "src/a/New2.cs" },
                    new Dictionary<string, ArchStepStalenessResult>(), Array.Empty<ArchDivergenceEdge>()),
                ["sub:b"] = new("sub:b", ArchNodeStaleness.Edited, 0, 0, 1, Array.Empty<string>(),
                    new Dictionary<string, ArchStepStalenessResult>(), Array.Empty<ArchDivergenceEdge>())
            },
            Array.Empty<ArchDivergenceEdge>());

        var badges = ArchSubsystemGrouping.AggregateBadges(group, report, new Dictionary<string, ArchLiveContextOverlay>(), null, null);

        Assert.Equal(ArchNodeStaleness.Drifted, badges.Staleness);
        Assert.Equal("2 unmapped · 1 edited", badges.StalenessText);

        // Only unmapped files: never "Clean" next to a Drifted colour.
        var onlyUnmapped = report with
        {
            SubsystemResults = new Dictionary<string, ArchSubsystemStalenessResult> { ["sub:a"] = report.SubsystemResults["sub:a"] }
        };
        var only = ArchSubsystemGrouping.AggregateBadges(group, onlyUnmapped, new Dictionary<string, ArchLiveContextOverlay>(), null, null);
        Assert.Equal(ArchNodeStaleness.Drifted, only.Staleness);
        Assert.Equal("2 unmapped", only.StalenessText);
    }

    [Fact]
    public void Pin_ungroup_and_rename_edit_only_the_overlay()
    {
        var subs = new[] { Sub("src/A"), Sub("src/B"), Sub("src/C") };
        var group = new ArchSubsystemGroup("grp:ab", "AB", null, new[] { subs[0].Id, subs[1].Id });
        var record = Record(subs) with { SubsystemGroups = new[] { group }, SelectedNodeIds = new[] { subs[0].Id } };

        var pinned = ArchSubsystemGrouping.TogglePinGroup(record, "grp:ab");
        Assert.Equal(new[] { subs[0].Id, subs[1].Id }, pinned.SelectedNodeIds);
        Assert.Empty(ArchSubsystemGrouping.TogglePinGroup(pinned, "grp:ab").SelectedNodeIds!);

        var renamed = ArchSubsystemGrouping.Rename(record, "grp:ab", "Alpha Beta", "note");
        var g = Assert.Single(renamed.SubsystemGroups!);
        Assert.True(g.IsUserEdited);
        Assert.Equal(("Alpha Beta", "note"), (g.Title, g.Summary));

        var ungrouped = ArchSubsystemGrouping.Ungroup(renamed, "grp:ab");
        Assert.Empty(ungrouped.SubsystemGroups!);
        Assert.Same(record.Subsystems, ungrouped.Subsystems);
        Assert.Same(ungrouped, ArchSubsystemGrouping.Ungroup(ungrouped, "grp:ab"));
    }

    [Fact]
    public void Moving_an_outside_card_keeps_the_saved_places_of_the_others_shown_or_not()
    {
        var group = new ArchSubsystemGroup("grp:core", "Core", null, new[] { "sub:a" })
        {
            OutsidePositions = new[]
            {
                new ArchOutsideCardPosition("portal:moved", 1, 1),
                new ArchOutsideCardPosition("portal:hidden-by-filter", 50, 60),
            }
        };
        var record = WorkspaceArchitectureRecord.Empty("ws") with { SubsystemGroups = new[] { group } };

        var saved = ArchSubsystemGrouping.SaveOutsidePositions(record, "grp:core",
            new Dictionary<string, (double X, double Y)> { ["portal:moved"] = (300, 400) });

        Assert.Equal(new[]
        {
            new ArchOutsideCardPosition("portal:hidden-by-filter", 50, 60),
            new ArchOutsideCardPosition("portal:moved", 300, 400),
        }, saved.SubsystemGroups!.Single().OutsidePositions);
    }
}
