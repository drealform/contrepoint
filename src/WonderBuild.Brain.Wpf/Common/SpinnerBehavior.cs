using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Brain.Wpf.Common
{
    public static class SpinnerBehavior
    {
        private static readonly DependencyPropertyKey StoryboardPropertyKey =
            DependencyProperty.RegisterAttachedReadOnly(
                "Storyboard",
                typeof(Storyboard),
                typeof(SpinnerBehavior),
                new PropertyMetadata(null));

        public static readonly DependencyProperty StoryboardProperty =
            StoryboardPropertyKey.DependencyProperty;

        public static readonly DependencyProperty IsSpinningProperty =
            DependencyProperty.RegisterAttached(
                "IsSpinning",
                typeof(bool),
                typeof(SpinnerBehavior),
                new PropertyMetadata(false, OnIsSpinningChanged));

        /// <summary>
        /// True on a spinner that is only there to turn (an arc beside "Synthesizing..."): with visual effects off it is
        /// hidden while it would spin, since a still arc looks stuck. Leave it off on a shape that shows at rest too.
        /// INVARIANT: hidden through Opacity, which these spinners never set, so their Visibility bindings stay theirs.
        /// </summary>
        public static readonly DependencyProperty HideWhenStillProperty =
            DependencyProperty.RegisterAttached(
                "HideWhenStill",
                typeof(bool),
                typeof(SpinnerBehavior),
                new PropertyMetadata(false, (d, e) =>
                {
                    if (d is not FrameworkElement element) return;
                    // Turned off: the Opacity it may have set while still (effects off) goes, or the spinner stays hidden.
                    if (e.OldValue is true && e.NewValue is false) element.ClearValue(UIElement.OpacityProperty);
                    // Set after IsSpinning (XAML attribute order): apply it to a spinner that is already on.
                    if (GetIsSpinning(element)) StartSpinning(element);
                }));

        public static bool GetHideWhenStill(DependencyObject obj) => (bool)obj.GetValue(HideWhenStillProperty);

        public static void SetHideWhenStill(DependencyObject obj, bool value) => obj.SetValue(HideWhenStillProperty, value);

        public static bool GetIsSpinning(DependencyObject obj)
        {
            return (bool)obj.GetValue(IsSpinningProperty);
        }

        public static void SetIsSpinning(DependencyObject obj, bool value)
        {
            obj.SetValue(IsSpinningProperty, value);
        }

        private static Storyboard? GetStoryboard(DependencyObject obj)
        {
            return (Storyboard?)obj.GetValue(StoryboardProperty);
        }

        private static void SetStoryboard(DependencyObject obj, Storyboard? value)
        {
            obj.SetValue(StoryboardPropertyKey, value);
        }

        private static void OnIsSpinningChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not FrameworkElement element)
            {
                return;
            }

            if (e.NewValue is true)
            {
                // The endless animation runs only while the spinner is in the tree: it stops on Unloaded and starts
                // again on Loaded. Static handlers, so the element holds them and nothing holds the element.
                element.Unloaded -= OnSpinnerUnloaded;
                element.Unloaded += OnSpinnerUnloaded;
                element.Loaded -= OnSpinnerLoaded;
                element.Loaded += OnSpinnerLoaded;
                StartSpinning(element);
            }
            else
            {
                element.Unloaded -= OnSpinnerUnloaded;
                element.Loaded -= OnSpinnerLoaded;
                StopSpinning(element);
            }
        }

        private static void OnSpinnerUnloaded(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement element) StopSpinning(element);
        }

        private static void OnSpinnerLoaded(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement element && GetIsSpinning(element)) StartSpinning(element);
        }

        private static void StartSpinning(FrameworkElement element)
        {
            StopSpinning(element);
            if (UserSettingsManager.Instance.Current.DisableVisualEffects)
            {
                if (GetHideWhenStill(element)) element.Opacity = 0;
                return;
            }

            if (element.RenderTransform is not RotateTransform)
            {
                element.RenderTransform = new RotateTransform(0.0);
            }

            var storyboard = new Storyboard();
            var animation = new DoubleAnimation
            {
                From = 0,
                To = 360,
                Duration = TimeSpan.FromSeconds(1),
                RepeatBehavior = RepeatBehavior.Forever
            };

            Storyboard.SetTarget(animation, element);
            Storyboard.SetTargetProperty(animation, new PropertyPath("(UIElement.RenderTransform).(RotateTransform.Angle)"));
            storyboard.Children.Add(animation);

            SetStoryboard(element, storyboard);
            storyboard.Begin(element, true);
        }

        private static void StopSpinning(FrameworkElement element)
        {
            if (GetHideWhenStill(element)) element.ClearValue(UIElement.OpacityProperty);
            var storyboard = GetStoryboard(element);
            if (storyboard == null)
            {
                return;
            }

            storyboard.Stop(element);
            SetStoryboard(element, null);
        }
    }
}
