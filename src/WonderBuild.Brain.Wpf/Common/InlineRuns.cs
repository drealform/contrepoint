using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using WonderBuild.Brain.Wpf.Views;
using WonderBuild.Presentation.Segments;

namespace WonderBuild.Brain.Wpf.Common;

/// <summary>Fills a TextBlock from a line's runs, code among them in the code font, as Markdown answers draw them.</summary>
public static class InlineRuns
{
    public static readonly DependencyProperty RunsProperty = DependencyProperty.RegisterAttached(
        "Runs", typeof(IReadOnlyList<MarkdownRun>), typeof(InlineRuns), new PropertyMetadata(null, OnRunsChanged));

    public static IReadOnlyList<MarkdownRun>? GetRuns(DependencyObject element) => (IReadOnlyList<MarkdownRun>?)element.GetValue(RunsProperty);

    public static void SetRuns(DependencyObject element, IReadOnlyList<MarkdownRun>? value) => element.SetValue(RunsProperty, value);

    private static void OnRunsChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not TextBlock text) return;
        text.Inlines.Clear();
        foreach (var run in e.NewValue as IReadOnlyList<MarkdownRun> ?? []) text.Inlines.Add(MarkdownTextView.BuildInline(run));
    }
}
