using System;
using System.Windows;
using System.Windows.Controls;

namespace WonderBuild.Brain.Wpf.Common;

public sealed class ChangeCardHeaderPanel : Panel
{
    private const double Gap = 4;
    private const double TitleFitTolerance = 0.01;
    private Size _naturalTitle;
    private Size _naturalMetadata;

    protected override Size MeasureOverride(Size availableSize)
    {
        var unconstrained = new Size(double.PositiveInfinity, availableSize.Height);
        UIElement title = InternalChildren[0];
        UIElement metadata = InternalChildren[1];
        UIElement status = InternalChildren[2];
        title.Measure(unconstrained);
        metadata.Measure(unconstrained);
        status.Measure(unconstrained);
        _naturalTitle = title.DesiredSize;
        _naturalMetadata = metadata.DesiredSize;

        double width = Math.Min(availableSize.Width, _naturalTitle.Width + _naturalMetadata.Width + status.DesiredSize.Width + 2 * Gap);
        bool below = PlaceMetadataBelow(width, status.DesiredSize.Width);
        double titleWidth = GetTitleWidth(width, status.DesiredSize.Width, below);
        // A TextBlock trims to the width it was last measured with, even when arranged wider. Measuring the
        // title with its own natural width trims it whenever layout rounding rounded that width down, and the
        // card is often wider than the header needs, so constrain the title (and wrap the chips) only when they
        // really must shrink; otherwise keep the unconstrained measure from above.
        if (titleWidth < _naturalTitle.Width - TitleFitTolerance) title.Measure(new Size(titleWidth, availableSize.Height));
        if (below) metadata.Measure(new Size(width, availableSize.Height));
        double height = Math.Max(title.DesiredSize.Height, status.DesiredSize.Height);
        return new Size(width, below ? height + Gap + metadata.DesiredSize.Height : Math.Max(height, metadata.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        UIElement title = InternalChildren[0];
        UIElement metadata = InternalChildren[1];
        UIElement status = InternalChildren[2];
        double statusWidth = status.DesiredSize.Width;
        bool below = PlaceMetadataBelow(finalSize.Width, statusWidth);
        double titleWidth = GetTitleWidth(finalSize.Width, statusWidth, below);
        double height = Math.Max(title.DesiredSize.Height, status.DesiredSize.Height);
        if (!below) height = Math.Max(height, metadata.DesiredSize.Height);

        title.Arrange(new Rect(0, 0, titleWidth, height));
        status.Arrange(new Rect(finalSize.Width - statusWidth, 0, statusWidth, height));
        metadata.Arrange(below
            ? new Rect(0, height + Gap, finalSize.Width, metadata.DesiredSize.Height)
            : new Rect(titleWidth + Gap, 0, _naturalMetadata.Width, height));
        return finalSize;
    }

    private bool PlaceMetadataBelow(double width, double statusWidth) =>
        _naturalTitle.Width + _naturalMetadata.Width + statusWidth + 2 * Gap > width;

    private double GetTitleWidth(double width, double statusWidth, bool below) =>
        Math.Max(0, width - statusWidth - Gap - (below ? 0 : _naturalMetadata.Width + Gap));
}
