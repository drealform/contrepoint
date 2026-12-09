using System.Text.RegularExpressions;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels;
using WonderBuild.Presentation.ViewModels.Settings;

namespace WonderBuild.Presentation.Tests.Services;

/// <summary>
/// The thinking levels are one list (<see cref="ThinkingLevels.All"/>): the prompt bar, the benchmark window, the
/// profile settings and the WPF effort slider all follow it.
/// </summary>
public sealed class ThinkingLevelsTests
{
    [Fact]
    public void Minimal_sits_between_None_and_Low()
    {
        Assert.Equal(new[] { "None", "Minimal", "Low", "Medium", "High" }, ThinkingLevels.All);
        Assert.Equal(ThinkingLevels.All, AgentProfileService.ReasoningLevels);
    }

    [Theory]
    [InlineData("none", "None")]
    [InlineData(" MINIMAL ", "Minimal")]
    [InlineData("high", "High")]
    [InlineData("turbo", null)]
    [InlineData(null, null)]
    public void A_level_is_recognised_in_any_case(string? given, string? expected)
    {
        Assert.Equal(expected, ThinkingLevels.Canonical(given));
    }

    [Fact]
    public void The_profile_settings_offer_every_level_after_the_use_selected_option()
    {
        Assert.Equal(
            new[] { AgentProfilesSettingsSectionViewModel.UseSelectedOption }.Concat(ThinkingLevels.All),
            AgentProfilesSettingsSectionViewModel.ThinkingLevelChoices);
    }

    [Fact]
    public void The_benchmark_window_offers_every_level()
    {
        Assert.Equal(ThinkingLevels.All, ModelBenchmarkViewModel.ReasoningLevelChoices);
    }

    // The WPF slider style's range is a number: it must cover the whole list (the picker narrows it to the profile's levels).
    [Fact]
    public void The_wpf_effort_slider_covers_every_level()
    {
        string xaml = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "WonderBuild.Brain.Wpf", "Themes", "PromptBarStyles.xaml"));
        string style = Regex.Match(xaml, "x:Key=\"ReasoningEffortSliderStyle\".*?</Style>", RegexOptions.Singleline).Value;
        string maximum = Regex.Match(style, "Property=\"Maximum\" Value=\"(\\d+)\"").Groups[1].Value;

        Assert.Equal((ThinkingLevels.All.Count - 1).ToString(), maximum);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Contrepoint.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("The repository root (Contrepoint.slnx) was not found.");
    }
}
