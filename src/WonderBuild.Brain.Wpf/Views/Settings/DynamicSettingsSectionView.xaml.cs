using System.Windows;
using System.Windows.Controls;

namespace WonderBuild.Brain.Wpf.Views.Settings;

/// <summary>
/// Dynamic settings section view that auto-renders properties discovered via reflection.
/// </summary>
public partial class DynamicSettingsSectionView : UserControl
{
    /// <summary>Extra content shown after the property cards, inside the same scroll area.</summary>
    public static readonly DependencyProperty FooterProperty = DependencyProperty.Register(
        nameof(Footer), typeof(object), typeof(DynamicSettingsSectionView), new PropertyMetadata(null));

    /// <summary>Whether the section's title is shown above its cards (off where the tab name already says it).</summary>
    public static readonly DependencyProperty ShowSectionTitleProperty = DependencyProperty.Register(
        nameof(ShowSectionTitle), typeof(bool), typeof(DynamicSettingsSectionView), new PropertyMetadata(true));

    public bool ShowSectionTitle
    {
        get => (bool)GetValue(ShowSectionTitleProperty);
        set => SetValue(ShowSectionTitleProperty, value);
    }

    public DynamicSettingsSectionView()
    {
        InitializeComponent();
    }

    public object? Footer
    {
        get => GetValue(FooterProperty);
        set => SetValue(FooterProperty, value);
    }
}
