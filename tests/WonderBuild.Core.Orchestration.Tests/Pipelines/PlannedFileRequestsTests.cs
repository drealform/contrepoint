using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Pipelines.Stages;
using WonderBuild.Core.Orchestration.Schemas;

namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

// The generator asked for files its own run creates (ToolGen/SmartFileFilter.cs) or declares
// (FilterRejectionReason, provided inside FileFilterResult.cs); those requests stopped the whole run.
public sealed class PlannedFileRequestsTests
{
    private static readonly IReadOnlyList<TargetChangeItem> Targets = new[]
    {
        new TargetChangeItem("c1", "ToolGen/FileFilterResult.cs", "Create types.", "FileFilterResult.cs", MutationAction.CreateFile, "",
            Provides: new[] { "ToolTxtGen.FileFilterResult", "ToolTxtGen.FilterRejectionReason" }),
        new TargetChangeItem("c2", "ToolGen/SmartFileFilter.cs", "CRAFTSMAN STUB: SmartFileFilter.Evaluate.", "SmartFileFilter.cs", MutationAction.CreateFile, "",
            Provides: new[] { "ToolTxtGen.SmartFileFilter", "ToolTxtGen.SmartFileFilter.ShouldInclude" }),
        new TargetChangeItem("c4", "ToolGen/Program.cs", "Use the filter.", "Program.Main", MutationAction.ReplaceSymbol, "static void Main"),
    };

    [Theory]
    [InlineData("ToolGen/SmartFileFilter.cs")]
    [InlineData("ToolGen\\SmartFileFilter.cs")]
    [InlineData("./ToolGen/SmartFileFilter.cs")]
    [InlineData("C:/repo/ToolGen/SmartFileFilter.cs")]
    [InlineData("SmartFileFilter.cs")]
    public void IsCreatedBy_MatchesAFileACreateChangeMakes(string request) =>
        Assert.True(PlannedFileRequests.IsCreatedBy(request, Targets));

    [Theory]
    [InlineData("ToolGen/Program.cs")]
    [InlineData("Other/SmartFileFilter.cs.bak")]
    [InlineData("FileFilter.cs")]
    public void IsCreatedBy_IgnoresEditedOrUnrelatedFiles(string request) =>
        Assert.False(PlannedFileRequests.IsCreatedBy(request, Targets));

    [Theory]
    [InlineData("ToolGen/FilterRejectionReason.cs", true)]
    [InlineData("SmartFileFilter.cs", true)]
    [InlineData("ToolGen/Unknown.cs", false)]
    [InlineData("Program.cs", false)]
    public void IsDeclaredBy_MatchesAFileNamedAfterAProvidedType(string request, bool expected) =>
        Assert.Equal(expected, PlannedFileRequests.IsDeclaredBy(request, Targets));
}
