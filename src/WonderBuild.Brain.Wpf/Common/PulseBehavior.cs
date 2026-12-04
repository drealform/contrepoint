using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Brain.Wpf.Common
{
    public static class PulseBehavior
    {
        private static readonly DependencyPropertyKey StoryboardPropertyKey =
            DependencyProperty.RegisterAttachedReadOnly(
                "Storyboard",
                typeof(Storyboard),
                typeof(PulseBehavior),
                new PropertyMetadata(null));

        public static readonly DependencyProperty StoryboardProperty =
            StoryboardPropertyKey.DependencyProperty;

        public static readonly DependencyProperty IsPulsingProperty =
            DependencyProperty.RegisterAttached(
                "IsPulsing",
                typeof(bool),
                typeof(PulseBehavior),
                new PropertyMetadata(false, OnIsPulsingChanged));

        public static readonly DependencyProperty IntensityProperty =
            DependencyProperty.RegisterAttached(
                "Intensity",
                typeof(double),
                typeof(PulseBehavior),
                new PropertyMetadata(0.25, OnIntensityChanged));

        public static bool GetIsPulsing(DependencyObject obj)
        {
            return (bool)obj.GetValue(IsPulsingProperty);
        }

        public static void SetIsPulsing(DependencyObject obj, bool value)
        {
            obj.SetValue(IsPulsingProperty, value);
        }

        public static double GetIntensity(DependencyObject obj)
        {
            return (double)obj.GetValue(IntensityProperty);
        }

        public static void SetIntensity(DependencyObject obj, double value)
        {
            obj.SetValue(IntensityProperty, value);
        }

        private static Storyboard? GetStoryboard(DependencyObject obj)
        {
            return (Storyboard?)obj.GetValue(StoryboardProperty);
        }

        private static void SetStoryboard(DependencyObject obj, Storyboard? value)
        {
            obj.SetValue(StoryboardPropertyKey, value);
        }

        private static void OnIsPulsingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not FrameworkElement element)
            {
                return;
            }

            if (e.NewValue is true)
            {
                StartPulsing(element);
            }
            else
            {
                StopPulsing(element);
            }
        }

        private static void OnIntensityChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not FrameworkElement element)
            {
                return;
            }

            if (GetIsPulsing(element))
            {
                StartPulsing(element);
            }
        }

        private static void StartPulsing(FrameworkElement element)
        {
            StopPulsing(element);
            if (UserSettingsManager.Instance.Current.DisableVisualEffects)
            {
                return;
            }

            if (element.RenderTransform is not ScaleTransform)
            {
                element.RenderTransform = new ScaleTransform(1.0, 1.0, 0.0, 0.0);
            }

            element.RenderTransformOrigin = new Point(0.5, 0.5);

            double intensity = GetIntensity(element);
            double scaleFrom = Math.Max(0.0, 1.0 - intensity);
            double scaleTo = 1.0 + intensity;
            double opacityFrom = Math.Max(0.0, 0.45 - intensity);
            double opacityTo = Math.Min(1.0, 0.45 + intensity);

            var storyboard = new Storyboard();
            var scaleXAnimation = new DoubleAnimation
            {
                From = scaleFrom,
                To = scaleTo,
                Duration = TimeSpan.FromSeconds(1.1),
                RepeatBehavior = RepeatBehavior.Forever,
                AutoReverse = true
            };
            Storyboard.SetTarget(scaleXAnimation, element);
            Storyboard.SetTargetProperty(scaleXAnimation, new PropertyPath("(UIElement.RenderTransform).(ScaleTransform.ScaleX)"));
            storyboard.Children.Add(scaleXAnimation);

            var scaleYAnimation = new DoubleAnimation
            {
                From = scaleFrom,
                To = scaleTo,
                Duration = TimeSpan.FromSeconds(1.1),
                RepeatBehavior = RepeatBehavior.Forever,
                AutoReverse = true
            };
            Storyboard.SetTarget(scaleYAnimation, element);
            Storyboard.SetTargetProperty(scaleYAnimation, new PropertyPath("(UIElement.RenderTransform).(ScaleTransform.ScaleY)"));
            storyboard.Children.Add(scaleYAnimation);

            var opacityAnimation = new DoubleAnimation
            {
                From = opacityFrom,
                To = opacityTo,
                Duration = TimeSpan.FromSeconds(1.1),
                RepeatBehavior = RepeatBehavior.Forever,
                AutoReverse = true
            };
            Storyboard.SetTarget(opacityAnimation, element);
            Storyboard.SetTargetProperty(opacityAnimation, new PropertyPath("Opacity"));
            storyboard.Children.Add(opacityAnimation);

            SetStoryboard(element, storyboard);
            storyboard.Begin(element, true);
        }

        private static void StopPulsing(FrameworkElement element)
        {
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
