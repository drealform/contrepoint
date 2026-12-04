using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using WonderBuild.Brain.Wpf.Common;

namespace WonderBuild.Brain.Wpf.Views;

/// <summary>
/// The planned-task editor overlay: a thin view over <c>PlanTaskEditorViewModel</c>. It takes the keyboard when it
/// opens, so Escape, Tab and Alt+Left/Right work at once and never reach the graph behind it.
/// </summary>
public partial class PlanTaskEditorView : UserControl
{
    private readonly DialogZoom _zoom;

    public PlanTaskEditorView()
    {
        InitializeComponent();
        _zoom = new DialogZoom("PlanTaskEditor", Backdrop, CardContent,
            s => s.PlanTaskEditorZoomScale, (s, scale) => s.PlanTaskEditorZoomScale = scale, ActionRow);
    }

    private void OnBackdropVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not true) return;

        // After layout: a control cannot take focus in the pass that makes it visible.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (!Backdrop.IsVisible) return;
            TitleBox.Focus();
            Keyboard.Focus(TitleBox);
        });
    }
}
