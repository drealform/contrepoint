using System.Collections.Generic;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using Xunit;

namespace WonderBuild.Core.Tests.Pipelines;

public sealed class MissingFilesStreamDetectorTests
{
    [Theory]
    [InlineData("{\n  \"level\": \"Low\",\n  \"notes\": \"Test notes\"", MissingFilesInspectionStatus.Pending)]
    [InlineData("{\n  \"missing_files\": [\n    \"src/Core/Auth.cs\"", MissingFilesInspectionStatus.Pending)]
    [InlineData("{\n  \"missing_files\": [],\n  \"level\": \"Low\"", MissingFilesInspectionStatus.Empty)]
    [InlineData("{\n  \"missing_files\": [ \n  \t ],\n  \"level\": \"Low\"", MissingFilesInspectionStatus.Empty)]
    public void Inspect_WhenPendingOrEmpty_ReturnsExpectedStatusWithoutFiles(string chunk, MissingFilesInspectionStatus expectedStatus)
    {
        var status = MissingFilesStreamDetector.Inspect(chunk, out var missing);

        Assert.Equal(expectedStatus, status);
        Assert.Empty(missing);
    }

    [Fact]
    public void Inspect_WhenMissingFilesContainsElements_ReturnsTriggerEjectWithPaths()
    {
        string chunk = "{\n  \"missing_files\": [\"src/Core/Auth.cs\", \"src/Wpf/Main.xaml\"],\n  \"level\": \"Low\"";
        var status = MissingFilesStreamDetector.Inspect(chunk, out var missing);

        Assert.Equal(MissingFilesInspectionStatus.TriggerEject, status);
        Assert.Equal(2, missing.Count);
        Assert.Equal("src/Core/Auth.cs", missing[0]);
        Assert.Equal("src/Wpf/Main.xaml", missing[1]);
    }
}
