using WonderBuild.Core.History;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.Tests;

/// <summary>A plan task's status text reads on the light theme's pale panels as well as on the dark ones.</summary>
public sealed class PlanStatusColorsTests
{
    // The light theme's (Tabula Rasa) plan task card and plan badge fills, and its card surface.
    private static readonly string[] LightPanels = { "#EEF2FF", "#F3E8FF", "#F8FAFC", "#FFFFFF" };

    public static IEnumerable<object[]> Statuses() =>
        Enum.GetValues<PlanTaskStatus>().SelectMany(s => new[]
        {
            new object[] { s, false, false },
            new object[] { s, true, false },
            new object[] { s, false, true }
        });

    [Theory]
    [MemberData(nameof(Statuses))]
    public void Every_status_text_reads_on_the_light_themes_panels(PlanTaskStatus status, bool holdsPlan, bool isStale)
    {
        string text = PlanColors.StatusTextOnLight(status, holdsPlan, isStale);
        foreach (string panel in LightPanels)
        {
            // WCAG 1.4.3: small text needs 4.5:1 against its background.
            Assert.True(Contrast(text, panel) >= 4.5, $"{status}: {text} on {panel}");
        }
    }

    [Fact]
    public void The_dark_theme_keeps_its_colours()
    {
        Assert.Equal("#4EC9B0", PlanColors.StatusText(PlanTaskStatus.Applied, holdsPlan: false));
        Assert.Equal("#E5C07B", PlanColors.StatusText(PlanTaskStatus.Staged, holdsPlan: false));
    }

    private static double Contrast(string a, string b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(string hex)
    {
        static double Channel(string h, int i)
        {
            double c = Convert.ToInt32(h.Substring(i, 2), 16) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        string h = hex.TrimStart('#');
        return (0.2126 * Channel(h, 0)) + (0.7152 * Channel(h, 2)) + (0.0722 * Channel(h, 4));
    }
}
