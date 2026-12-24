using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public class WpfTabTemplateTests
{
    /// <summary>
    /// WPF finds the shown tab's content by this name. INVARIANT: without it a screen reader sees the tabs and nothing in
    /// them (the whole Settings window was silent).
    /// </summary>
    [Fact]
    public void Every_tab_template_names_the_part_that_shows_the_selected_tab()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var presenters = XamlFiles().SelectMany(f => XDocument.Load(f).Descendants()
                .Where(e => e.Name.LocalName == "ContentPresenter" && (string?)e.Attribute("ContentSource") == "SelectedContent")
                .Select(e => (File: Path.GetFileName(f), Name: (string?)e.Attribute(x + "Name"))))
            .ToList();

        Assert.NotEmpty(presenters);
        Assert.All(presenters, p => Assert.True(p.Name == "PART_SelectedContentHost", $"{p.File}: the presenter of SelectedContent is named '{p.Name}'."));
    }

    /// <summary>The TabControl gives the named part the shown TabItem's content alignment: centred, the staging area shrank to nothing.</summary>
    [Fact]
    public void A_tab_item_style_lets_the_content_fill_the_view()
    {
        var alignments = XamlFiles().SelectMany(f => XDocument.Load(f).Descendants()
                .Where(e => e.Name.LocalName == "Style" && ((string?)e.Attribute("TargetType"))?.Contains("TabItem") == true)
                .Elements().Where(e => e.Name.LocalName == "Setter" && ((string?)e.Attribute("Property"))?.EndsWith("ContentAlignment") == true)
                .Select(e => (File: Path.GetFileName(f), Value: (string?)e.Attribute("Value"))))
            .ToList();

        Assert.All(alignments, a => Assert.True(a.Value == "Stretch", $"{a.File}: a TabItem style sets a content alignment of '{a.Value}'."));
    }

    private static IEnumerable<string> XamlFiles() => Directory.EnumerateFiles(WpfFolder(), "*.xaml", SearchOption.AllDirectories)
        .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    private static string WpfFolder([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", "src", "WonderBuild.Brain.Wpf"));
}
