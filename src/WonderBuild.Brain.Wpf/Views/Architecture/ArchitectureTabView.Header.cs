using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using WonderBuild.Presentation.Architecture;

namespace WonderBuild.Brain.Wpf.Views;

/// <summary>
/// The header's one row: the breadcrumb, the view switches and the actions keep their size, and only the caption gives
/// way. It shows whole when it fits, then its counts ("6 projects", the whole caption on hover). When even the counts do
/// not fit, the caption and the view switches move to a second row.
/// </summary>
public partial class ArchitectureTabView
{
    private bool _headerLayoutQueued;
    private bool _headerTwoRows;

    /// <summary>The caption's left and right margins on the first row (12 + 10, as in the XAML).</summary>
    private const double CaptionMarginsInOneRow = 22;

    private void OnHeaderPartSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) ScheduleHeaderLayout();
    }

    /// <summary>Lays the header out once the current layout pass is done (several parts can change size in one pass).</summary>
    private void ScheduleHeaderLayout()
    {
        if (_headerLayoutQueued) return;
        _headerLayoutQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _headerLayoutQueued = false;
            UpdateHeaderLayout();
        }));
    }

    private void UpdateHeaderLayout()
    {
        if (DataContext is not ArchTabViewModel vm || HeaderGrid.ActualWidth <= 0) return;

        string whole = vm.ViewCaptionText ?? string.Empty;
        string counts = vm.ViewCaptionShortText ?? string.Empty;
        // The parts keep their natural widths (their columns are Auto), whichever row the switches are on.
        double room = HeaderGrid.ActualWidth
                      - HeaderWhere.DesiredSize.Width - HeaderSwitches.DesiredSize.Width - HeaderActions.DesiredSize.Width
                      - CaptionMarginsInOneRow;

        bool twoRows;
        string text;
        if (TextWidth(whole) <= room)
        {
            twoRows = false;
            text = whole;
        }
        else if (TextWidth(counts) <= room)
        {
            twoRows = false;
            text = counts;
        }
        else
        {
            twoRows = true;
            text = whole;
        }

        if (!string.Equals(HeaderCaption.Text, text, StringComparison.Ordinal)) HeaderCaption.Text = text;
        if (twoRows == _headerTwoRows)
        {
            if (twoRows) HeaderCaption.Margin = new Thickness(0, 5, HeaderSwitches.DesiredSize.Width + 10, 0);
            return;
        }
        _headerTwoRows = twoRows;

        // Second row: the switches on the right, the caption left of them (trimmed if it must be). Both span every column,
        // so they do not widen the first row's Auto columns.
        Grid.SetRow(HeaderSwitches, twoRows ? 1 : 0);
        Grid.SetColumn(HeaderSwitches, twoRows ? 0 : 2);
        Grid.SetColumnSpan(HeaderSwitches, twoRows ? 4 : 1);
        HeaderSwitches.Margin = twoRows ? new Thickness(0, 5, 0, 0) : new Thickness(0);
        Grid.SetRow(HeaderCaption, twoRows ? 1 : 0);
        Grid.SetColumn(HeaderCaption, twoRows ? 0 : 1);
        Grid.SetColumnSpan(HeaderCaption, twoRows ? 4 : 1);
        HeaderCaption.Margin = twoRows ? new Thickness(0, 5, HeaderSwitches.DesiredSize.Width + 10, 0) : new Thickness(12, 0, 10, 0);
    }

    private double TextWidth(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var typeface = new Typeface(HeaderCaption.FontFamily, HeaderCaption.FontStyle, HeaderCaption.FontWeight, HeaderCaption.FontStretch);
        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface,
            HeaderCaption.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        return Math.Ceiling(formatted.WidthIncludingTrailingWhitespace);
    }
}
