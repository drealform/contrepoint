using System;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using Xunit;

namespace WonderBuild.Architecture.Tests;

/// <summary>Symbol paths lose their parameters and generic arguments, never the segments after a generic type.</summary>
public class ArchSymbolPathTests
{
    [Theory]
    [InlineData("Repository<T>", "Repository")]
    [InlineData("Repo<T>.Find", "Repo.Find")]
    [InlineData("Repo<T>.Find(int id)", "Repo.Find")]
    [InlineData("Cache<TKey, TValue>.Get<TOut>(TKey key)", "Cache.Get")]
    [InlineData("Map<string, List<int>>", "Map")]
    [InlineData("Engine : IDto", "Engine")]
    [InlineData("record Foo", "Foo")]
    [InlineData("Run(IDto dto)", "Run")]
    [InlineData("operator <", "operator")]          // unbalanced: cut at '<' as before
    public void StripSignatureParameters_keeps_the_path(string symbol, string expected) =>
        Assert.Equal(expected, ArchSymbolUtilities.StripSignatureParameters(symbol));

    [Fact]
    public void A_change_to_one_method_of_a_generic_class_maps_to_that_method_s_step_only()
    {
        const string file = "src/Core/Repo.cs";
        var flow = new ArchLevel1Graph("sub:core", new[]
        {
            new ArchStepNode("step:find", "sub:core", "Find", "b", Anchors: new[] { new ArchAnchor(file, "Repo<T>.Find", "method", "h") }),
            new ArchStepNode("step:save", "sub:core", "Save", "b", Anchors: new[] { new ArchAnchor(file, "Repo<T>.Save", "method", "h") })
        }, Array.Empty<ArchStepEdge>());
        var arch = new WorkspaceArchitectureRecord("ws", null, new[]
        {
            new ArchSubsystemNode("sub:core", "Core", "s", new[] { "src/Core/**" }, "src/Core", Level1Graph: flow)
        }, Array.Empty<ArchSubsystemEdge>());

        var chip = Assert.Single(new ReverseAnchorIndex(arch).ResolveChipsForFile(file, "Repo<T>.Save(T item)"));

        Assert.Equal("step:save", chip.StepId);   // before, both stripped to "Repo" and both steps matched
        Assert.False(chip.IsFileLevel);
    }
}
