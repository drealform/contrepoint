using System.Text.Json.Nodes;
using WonderBuild.Hands.Host.Core;

namespace WonderBuild.Hands.Host.Tests.Core;

/// <summary>golden.test.ts: the golden files (see <see cref="GoldenCases"/>) hold for the C# LocateAndPlan.</summary>
public sealed class GoldenTests
{
    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach (var (file, c) in GoldenCases.Load()) data.Add(file, c["name"]!.GetValue<string>());
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void LocateAndPlanGivesTheExpectedOutcome(string file, string name)
    {
        var c = GoldenCases.Load().Single(x => x.File == file && x.Case["name"]!.GetValue<string>() == name).Case;
        var expected = c["expected"];
        Assert.True(expected != null, $"{name} has no expected outcome");
        var actual = GoldenCases.Outcome(c, LocateAndPlan.Run(GoldenCases.Input(c)));
        Assert.True(JsonNode.DeepEquals(expected, actual), $"expected {GoldenCases.Show(expected)}\nactual {GoldenCases.Show(actual)}");
    }
}
