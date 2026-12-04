using WonderBuild.Presentation.Staging.ViewModels.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Manuscript;
using Xunit;

namespace WonderBuild.Presentation.Staging.Tests;

/// <summary>A change without a file path once crashed the manuscript at the end of a run, which then never finished.</summary>
public sealed class ManuscriptFileKeyTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_change_without_a_path_is_grouped_under_a_placeholder(string? path)
    {
        var key = LinearManuscriptCoordinator.FileKey(new MutationVertex { FilePath = path! });

        Assert.Equal(LinearManuscriptCoordinator.NoFilePath, key);
        Assert.Equal(key, new ManuscriptFileGroup(key, new[] { new MutationVertex { FilePath = path! } }).FilePath);
    }

    [Fact]
    public void A_change_with_a_path_is_grouped_by_it()
    {
        Assert.Equal("src/A.cs", LinearManuscriptCoordinator.FileKey(new MutationVertex { FilePath = "src/A.cs" }));
    }
}
