using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Brain.Wpf.Common;

/// <summary>
/// Shows one side of a <see cref="SideBySideDiff"/> in a RichTextBox: syntax colours as in <see cref="SyntaxHighlightBehavior"/>,
/// with the changed rows and words tinted (red for Before, green for After).
/// </summary>
public static class DiffHighlightBehavior
{
    public static readonly DependencyProperty DiffProperty =
        DependencyProperty.RegisterAttached("Diff", typeof(SideBySideDiff), typeof(DiffHighlightBehavior), new PropertyMetadata(null, OnChanged));

    public static SideBySideDiff? GetDiff(DependencyObject obj) => (SideBySideDiff?)obj.GetValue(DiffProperty);
    public static void SetDiff(DependencyObject obj, SideBySideDiff? value) => obj.SetValue(DiffProperty, value);

    /// <summary>True for the Before side (the anchor), false for After (the new code).</summary>
    public static readonly DependencyProperty IsBeforeProperty =
        DependencyProperty.RegisterAttached("IsBefore", typeof(bool), typeof(DiffHighlightBehavior), new PropertyMetadata(false, OnChanged));

    public static bool GetIsBefore(DependencyObject obj) => (bool)obj.GetValue(IsBeforeProperty);
    public static void SetIsBefore(DependencyObject obj, bool value) => obj.SetValue(IsBeforeProperty, value);

    public static readonly DependencyProperty FilePathProperty =
        DependencyProperty.RegisterAttached("FilePath", typeof(string), typeof(DiffHighlightBehavior), new PropertyMetadata(null, OnChanged));

    public static string? GetFilePath(DependencyObject obj) => (string?)obj.GetValue(FilePathProperty);
    public static void SetFilePath(DependencyObject obj, string? value) => obj.SetValue(FilePathProperty, value);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not RichTextBox rtb) return;
        if (GetDiff(rtb) is not { } diff)
        {
            rtb.Document?.Blocks.Clear();
            return;
        }

        bool isBefore = GetIsBefore(rtb);
        var lines = isBefore ? diff.Before : diff.After;
        string text = SideBySideDiff.TextOf(lines);
        string? filePath = GetFilePath(rtb);
        string language = !string.IsNullOrWhiteSpace(filePath) ? Path.GetExtension(filePath).TrimStart('.') : "cs";
        IReadOnlyList<HighlightedToken> tokens = App.Services?.GetService<ICodeHighlightingService>()?.Tokenize(text, language)
                                                 ?? new[] { new HighlightedToken(text, "PlainText") };
        // The renderer colours by character position: the tokens must cover the text exactly.
        if (tokens.Sum(t => t.Text?.Length ?? 0) != text.Length) tokens = new[] { new HighlightedToken(text, "PlainText") };
        int widestRow = diff.Before.Concat(diff.After).Select(l => l.Text.Length).DefaultIfEmpty(0).Max();
        WpfRichTextTokenRenderer.RenderDiffSide(tokens, lines, isBefore, widestRow, rtb);
    }
}
