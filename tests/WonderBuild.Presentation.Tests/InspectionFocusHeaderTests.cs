using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using Xunit;

namespace WonderBuild.Presentation.Tests;

/// <summary>Inspection Focus's header: where the change sits (task and change of how many) and a one-line anchor.</summary>
public sealed class InspectionFocusHeaderTests
{
    [Fact]
    public void InAPlan_ThePositionNamesTheTaskAndTheChange_OfHowMany()
    {
        var (text, tip) = InspectionFocusViewModel.FormatPosition(2, 5, "Add caching", 3, 7);

        Assert.Equal("Task 2/5 · Change 3/7", text);
        Assert.Contains("Plan task 2 of 5: Add caching", tip);
    }

    [Fact]
    public void WithoutAPlan_ThePositionNamesTheChangeOnly()
    {
        Assert.Equal("Change 1/4", InspectionFocusViewModel.FormatPosition(0, 0, null, 1, 4).Text);
        Assert.Equal(string.Empty, InspectionFocusViewModel.FormatPosition(0, 0, null, 0, 0).Text);
    }

    [Fact]
    public void ALongAnchor_ShowsItsFirstLine_AndHowManyMoreFollow()
    {
        var focus = new InspectionFocusViewModel(Change("\n  public void Run()\r\n  {\r\n      Go();\r\n  }\n\n"), "", "");

        Assert.Equal("public void Run()  … +3 lines", focus.AnchorPreview);
        Assert.Contains("Go();", focus.Anchor);
    }

    [Fact]
    public void AOneLineAnchor_ShowsAsItIs()
    {
        Assert.Equal("int x = 1;", new InspectionFocusViewModel(Change("  int x = 1;  "), "", "").AnchorPreview);
        Assert.Equal(string.Empty, new InspectionFocusViewModel(Change(""), "", "").AnchorPreview);
    }

    private static MutationVertex Change(string anchor) => new()
    {
        Id = "m1",
        FilePath = "src/A.cs",
        TargetSymbol = "Run",
        SearchAnchor = anchor,
        ReplacementCode = "void Run() { }"
    };
}
