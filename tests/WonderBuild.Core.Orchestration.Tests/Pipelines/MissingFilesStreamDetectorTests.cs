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

    [Theory]
    [InlineData("{\n  \"missing_files\": null,\n  \"changes\": [\"src/Real/Change.cs\"]")]
    [InlineData("{\n  \"missing_files\": null,\n  \"changes\": [")]
    [InlineData("{\n  \"missing_files\":null}")]
    [InlineData("{\n  \"missing_files\": \"none\",\n  \"changes\": [\"src/Real/Change.cs\"]")]
    public void Inspect_WhenMissingFilesIsNotAnArray_ReturnsEmptyAndIgnoresLaterArrays(string chunk)
    {
        var status = MissingFilesStreamDetector.Inspect(chunk, out var missing);

        Assert.Equal(MissingFilesInspectionStatus.Empty, status);
        Assert.Empty(missing);
    }

    [Theory]
    [InlineData("{\n  \"missing_files\": ")]
    [InlineData("{\n  \"missing_files\": nu")]
    [InlineData("{\n  \"missing_files\": [\"app/users/[id]/page.tsx\", \"src/Part")]
    [InlineData("{\n  \"missing_files\": [\"src/Core/Auth.cs\",")]
    [InlineData("{\n  \"missing_files\": [\"src/a\\")]
    public void Inspect_WhileTheValueIsStillStreaming_ReturnsPending(string chunk)
    {
        var status = MissingFilesStreamDetector.Inspect(chunk, out var missing);

        Assert.Equal(MissingFilesInspectionStatus.Pending, status);
        Assert.Empty(missing);
    }

    [Fact]
    public void Inspect_PathContainingBrackets_IsReadWhole()
    {
        string chunk = "{\n  \"missing_files\": [\"app/users/[id]/page.tsx\", \"app/[...slug]/route.ts\"],\n  \"level\": \"Low\"";

        var status = MissingFilesStreamDetector.Inspect(chunk, out var missing);

        Assert.Equal(MissingFilesInspectionStatus.TriggerEject, status);
        Assert.Equal(new[] { "app/users/[id]/page.tsx", "app/[...slug]/route.ts" }, missing);
    }

    [Fact]
    public void Inspect_EscapedCharactersInPaths_AreUnescaped()
    {
        string chunk = "{\"missing_files\": [\"src\\\\Core\\\\Auth.cs\", \"docs/\\\"quoted\\\".md\", \"src/\\u00e9t\\u00e9.cs\"]}";

        var status = MissingFilesStreamDetector.Inspect(chunk, out var missing);

        Assert.Equal(MissingFilesInspectionStatus.TriggerEject, status);
        Assert.Equal(new[] { "src\\Core\\Auth.cs", "docs/\"quoted\".md", "src/été.cs" }, missing);
    }
}
