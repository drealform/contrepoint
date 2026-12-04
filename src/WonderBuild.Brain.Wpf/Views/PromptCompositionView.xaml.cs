using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Wpf.Views;

public partial class PromptCompositionView : UserControl
{
    // Mirrors the GlassTubeGrid XAML constants (Width 68, CornerRadius 34, wall stroke 2)
    private const double TubeWidth = 68.0;
    private const double TubeBottomCornerRadius = 34.0;
    private const double GlassWallStroke = 2.0;

    private PromptCompositionViewModel? _subscribedViewModel;

    public PromptCompositionView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += OnDataContextChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is PromptCompositionViewModel vm)
        {
            vm.EnsureSelectionAndSegments();
            BindViewModel(vm);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        UnbindViewModel();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        UnbindViewModel();
        if (e.NewValue is PromptCompositionViewModel vm)
        {
            BindViewModel(vm);
        }
    }

    private void BindViewModel(PromptCompositionViewModel vm)
    {
        if (_subscribedViewModel == vm) return;

        UnbindViewModel();
        _subscribedViewModel = vm;
        vm.PropertyChanged += OnViewModelPropertyChanged;
        UpdateGlassTubeClip(vm.VialTargetHeight);
    }

    private void UnbindViewModel()
    {
        if (_subscribedViewModel == null) return;

        _subscribedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _subscribedViewModel = null;
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is PromptCompositionViewModel vm && e.PropertyName == nameof(PromptCompositionViewModel.VialTargetHeight))
        {
            UpdateGlassTubeClip(vm.VialTargetHeight);
        }
    }

    /// <summary>
    /// WPF Border does not clip children to its CornerRadius, so fluid strata would poke
    /// past the rounded bulb as square nubs. This clip follows the inner glass wall curve.
    /// </summary>
    private void UpdateGlassTubeClip(double targetHeight)
    {
        double left = GlassWallStroke;
        double right = TubeWidth - GlassWallStroke;
        double arcY = targetHeight - TubeBottomCornerRadius;
        double arcRadius = TubeBottomCornerRadius - GlassWallStroke;

        var figure = new PathFigure { StartPoint = new Point(left, 0), IsClosed = true };
        figure.Segments.Add(new LineSegment(new Point(right, 0), true));
        figure.Segments.Add(new LineSegment(new Point(right, arcY), true));
        figure.Segments.Add(new ArcSegment(new Point(left, arcY), new Size(arcRadius, arcRadius), 0, false, SweepDirection.Clockwise, true));

        var geometry = new PathGeometry(new[] { figure });
        geometry.Freeze();
        GlassTubeGrid.Clip = geometry;
    }
}
