using System.Collections.ObjectModel;
using System.Collections.Specialized;
using WonderBuild.Presentation.Services;

namespace WonderBuild.Presentation.Tests;

public sealed class OrderedListSyncTests
{
    [Fact]
    public void Matching_lists_raise_nothing()
    {
        var target = new ObservableCollection<string> { "Qwen", "Gemini", "Luna" };
        int events = 0;
        target.CollectionChanged += (_, _) => events++;

        bool changed = OrderedListSync.Sync(target, ["Qwen", "Gemini", "Luna"]);

        Assert.False(changed);
        Assert.Equal(0, events);
    }

    [Theory]
    [InlineData(new[] { "Qwen", "Luna" }, new[] { "Qwen", "Gemini", "Luna" })]          // a profile added in the middle
    [InlineData(new[] { "Qwen", "Gemini", "Luna" }, new[] { "Qwen", "Luna" })]          // one removed
    [InlineData(new[] { "Qwen", "Gemini", "Luna" }, new[] { "Luna", "Qwen", "Gemini" })] // reordered
    [InlineData(new string[0], new[] { "Qwen", "Gemini" })]                               // first fill
    [InlineData(new[] { "Qwen", "Gemini" }, new string[0])]                               // all removed
    public void The_list_ends_equal_to_the_source_in_its_order(string[] before, string[] after)
    {
        var target = new ObservableCollection<string>(before);

        bool changed = OrderedListSync.Sync(target, after);

        Assert.True(changed);
        Assert.Equal(after, target);
    }

    [Fact]
    public void An_added_profile_is_inserted_without_a_reset()
    {
        var target = new ObservableCollection<string> { "Qwen", "Luna" };
        var actions = new List<NotifyCollectionChangedAction>();
        target.CollectionChanged += (_, e) => actions.Add(e.Action);

        OrderedListSync.Sync(target, ["Qwen", "Gemini", "Luna"]);

        Assert.Equal([NotifyCollectionChangedAction.Add], actions);
    }
}
