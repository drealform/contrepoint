using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using WonderBuild.Brain.Wpf.Common;
using WonderBuild.Presentation.Architecture;

namespace WonderBuild.Brain.Wpf.Views;

/// <summary>The Architecture tab's inspector panel (bound to <c>ArchTabViewModel.Inspector</c>).</summary>
public partial class ArchInspectorPanel : UserControl
{
    // Collapsible sections the user opened, by title. The inspector model is rebuilt on every
    // selection / redraw / tick, so the item containers are recreated; this outlives them.
    private readonly HashSet<string> _openSections = new(StringComparer.OrdinalIgnoreCase);
    private bool _restoring;

    /// <summary>
    /// How much larger the inspector's text is than the rest of the window (on top of the font size setting): it is read,
    /// not glanced at like a card. The Godot inspector steps up the same (ArchInspectorPanelNode.TextStep).
    /// </summary>
    private const double TextStep = 1;

    public ArchInspectorPanel()
    {
        InitializeComponent();
        AppFontSizes.ApplyStepped(Resources, TextStep);
        // The font size setting changes the app's sizes: this panel's own copy follows, while it is shown.
        Loaded += (_, _) =>
        {
            AppFontSizes.ApplyStepped(Resources, TextStep);
            // Loaded can fire again without an Unloaded between (a re-parent, a theme change): subscribe once.
            AppFontSizes.Applied -= OnFontSizesApplied;
            AppFontSizes.Applied += OnFontSizesApplied;
        };
        Unloaded += (_, _) => AppFontSizes.Applied -= OnFontSizesApplied;
    }

    private void OnFontSizesApplied() => AppFontSizes.ApplyStepped(Resources, TextStep);

    private void SectionToggle_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton toggle || toggle.DataContext is not ArchInspectorSection section)
            return;
        _restoring = true;
        try { toggle.IsChecked = _openSections.Contains(section.Title); }
        finally { _restoring = false; }
    }

    private void SectionToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_restoring || sender is not ToggleButton toggle || toggle.DataContext is not ArchInspectorSection section)
            return;
        if (toggle.IsChecked == true) _openSections.Add(section.Title);
        else _openSections.Remove(section.Title);
    }
}
