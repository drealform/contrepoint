using System.Windows.Controls;

namespace WonderBuild.Brain.Wpf.Views;

public partial class FocusSpotlightCodeDiffView : UserControl
{
    private bool _syncingScroll;

    public FocusSpotlightCodeDiffView()
    {
        InitializeComponent();
    }

    /// <summary>Before/After scroll together, so a row stays beside its counterpart.</summary>
    private void OnDiffScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_syncingScroll || (e.VerticalChange == 0 && e.HorizontalChange == 0)) return;
        var other = ReferenceEquals(sender, BeforeDiffBox) ? AfterDiffBox : BeforeDiffBox;
        _syncingScroll = true;
        try
        {
            other.ScrollToVerticalOffset(e.VerticalOffset);
            other.ScrollToHorizontalOffset(e.HorizontalOffset);
        }
        finally
        {
            _syncingScroll = false;
        }
    }
}
