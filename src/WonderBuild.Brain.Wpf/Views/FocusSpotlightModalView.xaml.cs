using System.Windows.Controls;
using WonderBuild.Brain.Wpf.Common;

namespace WonderBuild.Brain.Wpf.Views;

public partial class FocusSpotlightModalView : UserControl
{
    private readonly DialogZoom _zoom;

    public FocusSpotlightModalView()
    {
        InitializeComponent();
        _zoom = new DialogZoom("FocusSpotlight", Backdrop, CardContent,
            s => s.FocusSpotlightZoomScale, (s, scale) => s.FocusSpotlightZoomScale = scale, Footer);
    }
}
