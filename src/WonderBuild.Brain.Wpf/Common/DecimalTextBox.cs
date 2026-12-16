using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;

namespace WonderBuild.Brain.Wpf.Common;

/// <summary>
/// When the text of a decimal setting (Text bound with <see cref="DecimalInputConverter"/> and
/// UpdateSourceTrigger=Explicit) becomes its value. Updated on every keystroke, the box was rewritten with the value
/// ("0." became "0"); held back while unfinished, an edit to "1.0" or a paste of "0.50" kept the old value, which Save
/// then stored. Now the value follows the text as soon as it is a number the box would show the same way ("0.75"),
/// and is taken in any case on Enter (before the default Save button acts), when the box loses focus, and when the
/// mouse is pressed anywhere else in its window (a button that does not take focus).
/// </summary>
public static class DecimalTextBox
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(DecimalTextBox), new PropertyMetadata(false, OnIsEnabledChanged));

    // The window whose presses commit the box, while it is loaded.
    private static readonly DependencyProperty WatchedWindowProperty = DependencyProperty.RegisterAttached(
        "WatchedWindow", typeof(Window), typeof(DecimalTextBox), new PropertyMetadata(null));

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box) return;

        box.TextChanged -= OnTextChanged;
        box.PreviewKeyDown -= OnPreviewKeyDown;
        box.LostKeyboardFocus -= OnLostKeyboardFocus;
        box.Loaded -= OnLoaded;
        box.Unloaded -= OnUnloaded;
        Unwatch(box);
        if (e.NewValue is not true) return;

        box.TextChanged += OnTextChanged;
        box.PreviewKeyDown += OnPreviewKeyDown;
        box.LostKeyboardFocus += OnLostKeyboardFocus;
        box.Loaded += OnLoaded;
        box.Unloaded += OnUnloaded;
        if (box.IsLoaded) Watch(box);
    }

    private static void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        var box = (TextBox)sender;
        if (box.GetBindingExpression(TextBox.TextProperty) is not { } expression) return;
        if (!box.IsKeyboardFocusWithin)
        {
            // Set without the box focused: by code or UI Automation (SetValue does not focus it), never committed by
            // Enter, focus loss or a click. Taken once the binding is done, unless it is the value the binding shows.
            box.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => CommitUnlessShownValue(box));
            return;
        }

        // Only text the box would show unchanged: taking "0." now would rewrite it as "0" under the caret.
        var binding = expression.ParentBinding;
        var culture = binding.ConverterCulture ?? box.Language.GetSpecificCulture();
        if (DecimalInputConverter.TryParse(box.Text, culture, out double number) &&
            DecimalInputConverter.Format(number, binding.ConverterParameter as string, culture) == box.Text.Trim())
        {
            expression.UpdateSource();
        }
    }

    private static void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Return) Commit((TextBox)sender); // not handled: the default button still acts
    }

    private static void OnLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => Commit((TextBox)sender);

    private static void OnLoaded(object sender, RoutedEventArgs e) => Watch((TextBox)sender);

    private static void OnUnloaded(object sender, RoutedEventArgs e) => Unwatch((TextBox)sender);

    // One handler serves every box of a window: it is added with the first box and removed with the last.
    private static readonly DependencyProperty WatchCountProperty = DependencyProperty.RegisterAttached(
        "WatchCount", typeof(int), typeof(DecimalTextBox), new PropertyMetadata(0));

    private static void Watch(TextBox box)
    {
        if (box.GetValue(WatchedWindowProperty) is Window || Window.GetWindow(box) is not { } window) return;
        box.SetValue(WatchedWindowProperty, window);
        int count = (int)window.GetValue(WatchCountProperty) + 1;
        window.SetValue(WatchCountProperty, count);
        if (count == 1) window.PreviewMouseDown += OnWindowPreviewMouseDown;
    }

    private static void Unwatch(TextBox box)
    {
        if (box.GetValue(WatchedWindowProperty) is not Window window) return;
        box.ClearValue(WatchedWindowProperty);
        int count = Math.Max(0, (int)window.GetValue(WatchCountProperty) - 1);
        window.SetValue(WatchCountProperty, count);
        if (count == 0) window.PreviewMouseDown -= OnWindowPreviewMouseDown;
    }

    // A press outside the focused box commits it first, so a click on Save saves what the box shows.
    private static void OnWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (Keyboard.FocusedElement is not TextBox box || !GetIsEnabled(box)) return;
        if (e.OriginalSource is DependencyObject source && IsWithin(source, box)) return;
        Commit(box);
    }

    private static bool IsWithin(DependencyObject element, DependencyObject ancestor)
    {
        for (DependencyObject? current = element; current != null; current = GetParent(current))
        {
            if (ReferenceEquals(current, ancestor)) return true;
        }
        return false;
    }

    private static DependencyObject? GetParent(DependencyObject element) =>
        element is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
            ? System.Windows.Media.VisualTreeHelper.GetParent(element)
            : LogicalTreeHelper.GetParent(element);

    private static void Commit(TextBox box) => box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();

    // The binding writes the value's text into the box too ("0.33" for 0.333): taking that back would round the value.
    private static void CommitUnlessShownValue(TextBox box)
    {
        if (box.GetBindingExpression(TextBox.TextProperty) is not { ResolvedSource: { } source } expression) return;
        string? name = expression.ResolvedSourcePropertyName;
        if (name == null || source.GetType().GetProperty(name) is not { } property) return;

        var binding = expression.ParentBinding;
        var culture = binding.ConverterCulture ?? box.Language.GetSpecificCulture();
        object? value = property.GetValue(source);
        string shown = binding.Converter?.Convert(value, typeof(string), binding.ConverterParameter, culture) as string
                       ?? Convert.ToString(value, culture) ?? string.Empty;
        if (shown != box.Text) expression.UpdateSource();
    }
}
