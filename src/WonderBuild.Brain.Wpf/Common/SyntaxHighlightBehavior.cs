using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Brain.Wpf.Common;

public static class SyntaxHighlightBehavior
{
    // ================= 1. BINDING VIA ICodeResponseSegment =================
    public static readonly DependencyProperty CodeSegmentProperty =
        DependencyProperty.RegisterAttached(
            "CodeSegment",
            typeof(ICodeResponseSegment),
            typeof(SyntaxHighlightBehavior),
            new PropertyMetadata(null, OnCodeSegmentChanged));

    public static ICodeResponseSegment? GetCodeSegment(DependencyObject obj) =>
        (ICodeResponseSegment?)obj.GetValue(CodeSegmentProperty);

    public static void SetCodeSegment(DependencyObject obj, ICodeResponseSegment? value) =>
        obj.SetValue(CodeSegmentProperty, value);

    // ================= 2. DIRECT BINDING VIA CodeText & FilePath =================
    public static readonly DependencyProperty CodeTextProperty =
        DependencyProperty.RegisterAttached(
            "CodeText",
            typeof(string),
            typeof(SyntaxHighlightBehavior),
            new PropertyMetadata(null, OnDirectInputChanged));

    public static string? GetCodeText(DependencyObject obj) => (string?)obj.GetValue(CodeTextProperty);
    public static void SetCodeText(DependencyObject obj, string? value) => obj.SetValue(CodeTextProperty, value);

    public static readonly DependencyProperty FilePathProperty =
        DependencyProperty.RegisterAttached(
            "FilePath",
            typeof(string),
            typeof(SyntaxHighlightBehavior),
            new PropertyMetadata(null, OnDirectInputChanged));

    public static string? GetFilePath(DependencyObject obj) => (string?)obj.GetValue(FilePathProperty);
    public static void SetFilePath(DependencyObject obj, string? value) => obj.SetValue(FilePathProperty, value);

    private static void OnDirectInputChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not RichTextBox rtb) return;

        var code = GetCodeText(rtb);
        if (string.IsNullOrEmpty(code))
        {
            rtb.Document?.Blocks.Clear();
            return;
        }

        var filePath = GetFilePath(rtb);
        var lang = !string.IsNullOrWhiteSpace(filePath)
            ? Path.GetExtension(filePath).TrimStart('.')
            : "cs";

        var highlighter = App.Services?.GetService<ICodeHighlightingService>();
        if (highlighter != null)
        {
            var tokens = highlighter.Tokenize(code, lang);
            WpfRichTextTokenRenderer.RenderTokens(tokens, rtb);
        }
        else
        {
            // Fallback plain rendering
            WpfRichTextTokenRenderer.RenderTokens(new[] { new HighlightedToken(code, "PlainText") }, rtb);
        }
    }

    private static void OnCodeSegmentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not RichTextBox rtb) return;

        if (e.NewValue is ICodeResponseSegment segment)
        {
            WpfRichTextTokenRenderer.RenderTokens(segment.Tokens, rtb);
            
            rtb.Loaded -= OnRichTextBoxLoaded;
            rtb.Loaded += OnRichTextBoxLoaded;
            rtb.Unloaded -= OnRichTextBoxUnloaded;
            rtb.Unloaded += OnRichTextBoxUnloaded;
        }
        else
        {
            rtb.Loaded -= OnRichTextBoxLoaded;
            rtb.Unloaded -= OnRichTextBoxUnloaded;
            rtb.Document?.Blocks.Clear();
        }
    }

    private static void OnRichTextBoxLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is RichTextBox rtb)
        {
            if (GetCodeSegment(rtb) is { } segment)
            {
                WpfRichTextTokenRenderer.RenderTokens(segment.Tokens, rtb);
            }
            else if (!string.IsNullOrEmpty(GetCodeText(rtb)))
            {
                OnDirectInputChanged(rtb, default);
            }
        }
    }

    private static void OnRichTextBoxUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is RichTextBox rtb)
        {
            rtb.Loaded -= OnRichTextBoxLoaded;
            rtb.Unloaded -= OnRichTextBoxUnloaded;
        }
    }
}