using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Manuscript;

namespace WonderBuild.Brain.Wpf.Views;

public partial class LinearManuscriptView : UserControl
{
    private const double MinZoom = 0.70;
    private const double MaxZoom = 1.80;
    private const double ZoomStep = 0.10;

    private CancellationTokenSource? _zoomSaveCts;

    public LinearManuscriptView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        LinearScrollViewer.SizeChanged += (_, _) => UpdateCodexWidth();
    }

    /// <summary>
    /// The column fills the view less its 32 px side margins (CodexContentRoot's Margin), up to
    /// LinearCodexWidth.MaxWidth screen pixels, as in the Godot app. MaxWidth is in the column's own units, before its
    /// zoom (a LayoutTransform), hence the division.
    /// </summary>
    private void UpdateCodexWidth()
    {
        double zoom = CodexScaleTransform.ScaleX <= 0 ? 1 : CodexScaleTransform.ScaleX;
        double view = LinearScrollViewer.ViewportWidth > 0 ? LinearScrollViewer.ViewportWidth : LinearScrollViewer.ActualWidth;
        if (view <= 0) return;
        CodexContentRoot.MaxWidth = LinearCodexWidth.Content((float)view) / zoom;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplyZoom(UserSettingsManager.Instance.Current.CodexZoomScale);

        UserSettingsManager.Instance.SettingsChanged -= OnSettingsChanged;
        UserSettingsManager.Instance.SettingsChanged += OnSettingsChanged;

        if (Window.GetWindow(this) is { } window)
        {
            window.PreviewKeyDown -= OnWindowPreviewKeyDown;
            window.PreviewKeyDown += OnWindowPreviewKeyDown;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is { } window)
        {
            window.PreviewKeyDown -= OnWindowPreviewKeyDown;
        }

        UserSettingsManager.Instance.SettingsChanged -= OnSettingsChanged;

        if (_zoomSaveCts != null)
        {
            _zoomSaveCts.Cancel();
            _zoomSaveCts.Dispose();
            _zoomSaveCts = null;
            _ = UserSettingsManager.Instance.SaveAsync(UserSettingsManager.Instance.Current);
        }
    }

    private void OnSettingsChanged(UserSettings settings)
    {
        Dispatcher.Invoke(() =>
        {
            if (Math.Abs(CodexScaleTransform.ScaleX - settings.CodexZoomScale) > 0.001)
            {
                ApplyZoom(settings.CodexZoomScale);
            }
        });
    }

    private void OnCodexPreviewKeyDown(object sender, KeyEventArgs e) => HandleZoomKey(e);

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!IsVisible || Common.DialogZoom.AnyOpen) return; // a dialog over the codex zooms itself
        HandleZoomKey(e);
    }

    private void HandleZoomKey(KeyEventArgs e)
    {
        if (e.Handled) return;
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;

        if (e.Key is Key.OemMinus or Key.Subtract)
        {
            ApplyZoom(CodexScaleTransform.ScaleX - ZoomStep);
            e.Handled = true;
        }
        else if (e.Key is Key.OemPlus or Key.Add)
        {
            ApplyZoom(CodexScaleTransform.ScaleX + ZoomStep);
            e.Handled = true;
        }
        else if (e.Key is Key.D0 or Key.NumPad0)
        {
            ApplyZoom(1.0);
            e.Handled = true;
        }
    }

    // ================= CODEX NAVIGATION HANDLERS =================

    private void ScrollToConsultation_Click(object sender, RoutedEventArgs e) =>
        ScrollToElement(SecConsultation);

    private void ScrollToShownPlan_Click(object sender, RoutedEventArgs e) =>
        ScrollToElement(SecShownPlan);

    private void ScrollToPlanRoot_Click(object sender, RoutedEventArgs e) =>
        ScrollToElement(SecPlanRoot);

    private void ScrollToDefense_Click(object sender, RoutedEventArgs e) =>
        ScrollToElement(SecDefense);

    private void ScrollToAlternatives_Click(object sender, RoutedEventArgs e) =>
        ScrollToElement(SecAlternatives);

    private void ScrollToMutations_Click(object sender, RoutedEventArgs e) =>
        ScrollToElement(SecMutations);

    // ================= CODEX ZOOM IN / OUT HANDLERS =================

    private void OnZoomInClicked(object sender, RoutedEventArgs e) =>
        ApplyZoom(CodexScaleTransform.ScaleX + ZoomStep);

    private void OnZoomOutClicked(object sender, RoutedEventArgs e) =>
        ApplyZoom(CodexScaleTransform.ScaleX - ZoomStep);

    private void OnResetZoomClicked(object sender, MouseButtonEventArgs e) =>
        ApplyZoom(1.0);

    private void OnCodexPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            e.Handled = true;
            double delta = e.Delta > 0 ? ZoomStep : -ZoomStep;
            ApplyZoom(CodexScaleTransform.ScaleX + delta);
        }
    }

    private void OnCodexPreviewMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Double-clicking the scroll viewport background resets zoom to 100%
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || Equals(e.OriginalSource, LinearScrollViewer))
        {
            ApplyZoom(1.0);
            e.Handled = true;
        }
    }

    private void OnMutationPillClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: MutationVertex mutation })
        {
            // Scroll to the card corresponding to this mutation
            ScrollToMutationCard(mutation);
            e.Handled = true;
        }
    }

    private void ApplyZoom(double newScale)
    {
        // INVARIANT: rounded like DialogZoom, so ±0.10 steps do not build up float error in the saved setting.
        double clamped = Math.Round(Math.Clamp(newScale, MinZoom, MaxZoom), 2);
        CodexScaleTransform.ScaleX = clamped;
        CodexScaleTransform.ScaleY = clamped;
        CodexZoomPercentLabel.Text = $"{Math.Round(clamped * 100)}%";
        UpdateCodexWidth();

        var current = UserSettingsManager.Instance.Current;
        if (Math.Abs(current.CodexZoomScale - clamped) > 0.001)
        {
            current.CodexZoomScale = clamped;
            _zoomSaveCts?.Cancel();
            _zoomSaveCts?.Dispose();
            _zoomSaveCts = new CancellationTokenSource();
            var token = _zoomSaveCts.Token;
            _ = Task.Delay(300, token).ContinueWith(async t =>
            {
                if (!t.IsCanceled)
                {
                    try { await UserSettingsManager.Instance.SaveAsync(current, token); }
                    catch (OperationCanceledException) { } // a newer zoom step saves instead
                    catch (Exception ex) { Serilog.Log.Warning(ex, "[LinearManuscriptView] Saving the codex zoom failed; it applies until the app closes."); }
                }
            }, TaskScheduler.Default);
        }
    }

    private void ScrollToMutationCard(MutationVertex mutation)
    {
        var card = FindVisualChildByDataContext<ContentControl>(LinearScrollViewer, mutation);
        if (card != null)
        {
            ScrollToElement(card);
        }
    }

    private void ScrollToElement(FrameworkElement? element)
    {
        if (element == null || element.Visibility != Visibility.Visible) return;

        try
        {
            var transform = element.TransformToAncestor(LinearScrollViewer);
            var position = transform.Transform(new Point(0, 0));
            LinearScrollViewer.ScrollToVerticalOffset(LinearScrollViewer.VerticalOffset + position.Y - 16);
        }
        catch (InvalidOperationException)
        {
            element.BringIntoView();
        }
    }

    private static T? FindVisualChildByDataContext<T>(DependencyObject parent, object targetDataContext) where T : FrameworkElement
    {
        int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T typed && Equals(typed.DataContext, targetDataContext))
            {
                return typed;
            }

            var nested = FindVisualChildByDataContext<T>(child, targetDataContext);
            if (nested != null)
            {
                return nested;
            }
        }
        return null;
    }
}