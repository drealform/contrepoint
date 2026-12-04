using System.Windows;
using System.Windows.Controls;

namespace WonderBuild.Brain.Wpf.Views;

public partial class FocusSpotlightCodeDiffView : UserControl
{
    private const double MaxAnchorPreviewHeight = 120;

    public FocusSpotlightCodeDiffView()
    {
        InitializeComponent();
        AnchorPreview.MaxHeight = MaxAnchorPreviewHeight;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);

        if (sizeInfo.HeightChanged)
        {
            AnchorPreview.MaxHeight = Math.Min(MaxAnchorPreviewHeight, sizeInfo.NewSize.Height / 3);
        }
    }
}
