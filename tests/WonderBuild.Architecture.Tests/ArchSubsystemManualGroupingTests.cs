using System.Linq;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
using Xunit;

namespace WonderBuild.Architecture.Tests;

public sealed class ArchSubsystemManualGroupingTests
{
    private static ArchSubsystemNode Sub(string root, ArchSubsystemTier tier = ArchSubsystemTier.Primary) =>
        new(ArchSymbolUtilities.CreateSlugId("sub", root), root[(root.LastIndexOf('/') + 1)..], "s", new[] { $"{root}/**" }, root, tier, FileCount: 2);

    private static readonly ArchSubsystemNode Wpf = Sub("src/App.Brain.Wpf");
    private static readonly ArchSubsystemNode Godot = Sub("src/App.Brain.Godot");
    private static readonly ArchSubsystemNode Core = Sub("src/App.Core");
    private static readonly ArchSubsystemNode Scripts = Sub("scripts");
    private static readonly ArchSubsystemNode Tests = Sub("tests/App.Tests", ArchSubsystemTier.TestSuite);

    private static WorkspaceArchitectureRecord Record(params ArchSubsystemGroup[] groups) =>
        WorkspaceArchitectureRecord.Empty("ws") with
        {
            Subsystems = new[] { Wpf, Godot, Core, Scripts, Tests },
            SubsystemGroups = groups
        };

    private static ArchSubsystemGroup Auto(string id, params ArchSubsystemNode[] members) =>
        new(id, id, null, members.Select(m => m.Id).ToList());

    [Fact]
    public void Two_standalone_projects_form_a_user_edited_group_named_by_their_shared_name()
    {
        var edit = ArchSubsystemGrouping.GroupWith(Record(), Godot.Id, Wpf.Id);

        var group = Assert.Single(edit.Record.SubsystemGroups!);
        Assert.Equal("App.Brain", group.Title);
        Assert.True(group.IsUserEdited);
        Assert.Equal(new[] { Wpf.Id, Godot.Id }, group.MemberIds);
        Assert.Equal(group.Id, edit.GroupId);
    }

    [Fact]
    public void A_project_joins_a_group_picked_by_its_card_or_by_one_of_its_projects()
    {
        var record = Record(Auto("grp:brain", Wpf, Godot));

        var byCard = ArchSubsystemGrouping.GroupWith(record, Core.Id, "grp:brain");
        var byMember = ArchSubsystemGrouping.GroupWith(record, Core.Id, Godot.Id);

        foreach (var edit in new[] { byCard, byMember })
        {
            var group = Assert.Single(edit.Record.SubsystemGroups!);
            Assert.Equal(new[] { Wpf.Id, Godot.Id, Core.Id }, group.MemberIds);
            Assert.True(group.IsUserEdited);
        }
    }

    [Fact]
    public void Moving_the_second_last_project_out_dissolves_its_old_group()
    {
        var record = Record(Auto("grp:a", Wpf, Godot), Auto("grp:b", Core, Scripts));

        var edit = ArchSubsystemGrouping.GroupWith(record, Wpf.Id, "grp:b");

        var group = Assert.Single(edit.Record.SubsystemGroups!);
        Assert.Equal("grp:b", group.Id);
        Assert.Equal(new[] { Core.Id, Scripts.Id, Wpf.Id }, group.MemberIds);
    }

    [Fact]
    public void Manual_groups_survive_Auto_group()
    {
        var edit = ArchSubsystemGrouping.GroupWith(Record(), Core.Id, Scripts.Id);

        var regrouped = ArchSubsystemGrouping.AutoGroup(edit.Record);

        Assert.Contains(ArchSubsystemGrouping.EffectiveGroups(regrouped),
            g => g.IsUserEdited && g.MemberIds.SequenceEqual(new[] { Scripts.Id, Core.Id }));
    }

    [Fact]
    public void Non_groupable_or_same_targets_change_nothing()
    {
        var record = Record(Auto("grp:brain", Wpf, Godot));

        Assert.Same(record, ArchSubsystemGrouping.GroupWith(record, Tests.Id, Core.Id).Record);
        Assert.Same(record, ArchSubsystemGrouping.GroupWith(record, Core.Id, Tests.Id).Record);
        Assert.Same(record, ArchSubsystemGrouping.GroupWith(record, Core.Id, Core.Id).Record);
        var already = ArchSubsystemGrouping.GroupWith(record, Wpf.Id, Godot.Id);
        Assert.Same(record, already.Record);
        Assert.Contains("already", already.Message);
    }

    [Fact]
    public void Remove_from_group_keeps_a_group_of_two_and_dissolves_a_group_of_one()
    {
        var record = Record(Auto("grp:three", Wpf, Godot, Core));

        var once = ArchSubsystemGrouping.RemoveFromGroup(record, Core.Id);
        var group = Assert.Single(once.Record.SubsystemGroups!);
        Assert.Equal(new[] { Wpf.Id, Godot.Id }, group.MemberIds);
        Assert.True(group.IsUserEdited);

        var twice = ArchSubsystemGrouping.RemoveFromGroup(once.Record, Wpf.Id);
        Assert.Empty(twice.Record.SubsystemGroups!);
        Assert.Contains("ungrouped", twice.Message);
    }
}
