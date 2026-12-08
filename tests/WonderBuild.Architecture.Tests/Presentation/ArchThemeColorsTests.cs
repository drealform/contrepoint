using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>The Architecture canvas's node colours as drawn on dark and light themes.</summary>
public sealed class ArchThemeColorsTests
{
    // The light theme's (Tabula Rasa) card surface, from StagingGraphBrushSet.CreateTabulaRasa.
    private const string LightSurface = "#F8FAFC";

    [Theory]
    [InlineData("#E5C07B", false, "#E5C07B")]
    [InlineData("#E5C07B", true, "#8E774C")]
    [InlineData("#12E5C07B", true, "#128E774C")]
    public void ForTheme_TransformsChannelsForLightTheme_AndPreservesAlpha(string hex, bool lightTheme, string expected) =>
        Assert.Equal(expected, ArchThemeColors.ForTheme(hex, lightTheme));

    [Fact]
    public void ForTheme_RefusesMalformedColour() =>
        Assert.Throws<FormatException>(() => ArchThemeColors.ForTheme("#ABC", lightTheme: true));

    [Theory]
    [InlineData(ArchStepKindColors.Decision)]
    [InlineData(ArchStepKindColors.Boundary)]
    [InlineData(ArchStepKindColors.ErrorHandler)]
    [InlineData(ArchStatusColors.InProgress)]
    [InlineData(ArchStatusColors.Stale)]
    public void Every_node_colour_reads_on_the_light_theme(string hex)
    {
        // WCAG 1.4.11: borders and symbols need 3:1 against what they are drawn on.
        Assert.True(Contrast(ArchThemeColors.ForTheme(hex, lightTheme: true), LightSurface) >= 3.0, hex);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void The_filled_Unsaved_badges_text_reads_on_its_fill(bool lightTheme, bool monochrome)
    {
        var (fill, text) = ArchThemeColors.InProgressChipColors(lightTheme, monochrome);
        // WCAG 1.4.3: small text needs 4.5:1 against its background.
        Assert.True(Contrast(text, fill) >= 4.5, $"{text} on {fill}");
    }

    [Fact]
    public void On_a_light_theme_the_Unsaved_badge_is_a_pale_tint_not_a_dark_block()
    {
        var (fill, _) = ArchThemeColors.InProgressChipColors(lightTheme: true, monochrome: false);
        Assert.True(Contrast(fill, LightSurface) < 1.5, fill);
    }

    [Fact]
    public void A_project_card_never_shares_its_colour_with_a_room_a_step_kind_or_a_status()
    {
        static (int R, int G, int B) Rgb(string hex) => (Convert.ToInt32(hex.Substring(1, 2), 16), Convert.ToInt32(hex.Substring(3, 2), 16), Convert.ToInt32(hex.Substring(5, 2), 16));
        var hop = Rgb(ArchPortalVertex.HopColorHex);
        var others = ArchFlowDeclutter.Palette
            .Concat(new[] { ArchStatusColors.InProgress, ArchStepKindColors.Decision, ArchStepKindColors.Boundary, ArchStepKindColors.ErrorHandler });
        foreach (var other in others)
        {
            var o = Rgb(other);
            double distance = Math.Sqrt(Math.Pow(hop.R - o.R, 2) + Math.Pow(hop.G - o.G, 2) + Math.Pow(hop.B - o.B, 2));
            Assert.True(distance > 60, $"{ArchPortalVertex.HopColorHex} is too close to {other} ({distance:0})");
        }
    }

    private static double Contrast(string a, string b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(string hex)
    {
        double Channel(int i)
        {
            double c = Convert.ToByte(hex.Substring(1 + (i * 2), 2), 16) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return (0.2126 * Channel(0)) + (0.7152 * Channel(1)) + (0.0722 * Channel(2));
    }
}
