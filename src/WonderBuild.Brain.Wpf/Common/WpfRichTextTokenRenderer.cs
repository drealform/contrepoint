using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Brain.Wpf.Common;

public static class WpfRichTextTokenRenderer
{
    // Fallback static brushes if application resources are not yet loaded
    private static readonly SolidColorBrush DefaultPlainBrush = FreezeBrush(0xD4, 0xD4, 0xD4);
    private static readonly SolidColorBrush DefaultKeywordBrush = FreezeBrush(0x56, 0x9C, 0xD6);
    private static readonly SolidColorBrush DefaultTypeBrush = FreezeBrush(0x4E, 0xC9, 0xB0);
    private static readonly SolidColorBrush DefaultStringBrush = FreezeBrush(0xCE, 0x91, 0x78);
    private static readonly SolidColorBrush DefaultCommentBrush = FreezeBrush(0x6A, 0x99, 0x55);
    private static readonly SolidColorBrush DefaultNumberBrush = FreezeBrush(0xB5, 0xCE, 0xA8);
    private static readonly SolidColorBrush DefaultXmlAttrBrush = FreezeBrush(0x9C, 0xDC, 0xFE);
    private static readonly SolidColorBrush DefaultPreprocBrush = FreezeBrush(0x9B, 0x9B, 0xC8);
    private static readonly SolidColorBrush DefaultControlKwBrush = FreezeBrush(0xC5, 0x86, 0xC0);
    private static readonly IValueConverter CodeLineHeight = new CodeLineHeightConverter();

    public static void RenderTokens(IReadOnlyList<HighlightedToken> tokens, RichTextBox rtb)
    {
        ArgumentNullException.ThrowIfNull(rtb);

        rtb.Document ??= new FlowDocument();
        rtb.Document.Blocks.Clear();

        if (tokens == null || tokens.Count == 0)
        {
            return;
        }

        var paragraph = new Paragraph
        {
            FontFamily = rtb.FontFamily ?? new FontFamily("Consolas, Cascadia Code, Courier New")
        };
        BindingOperations.SetBinding(paragraph, Block.LineHeightProperty, new Binding(nameof(TextElement.FontSize))
        {
            RelativeSource = RelativeSource.Self,
            Converter = CodeLineHeight
        });

        // Resolve theme palette once per render pass to avoid per-token lookups
        var palette = ResolveCurrentPalette(rtb);

        Brush? currentBrush = null;
        var currentText = new System.Text.StringBuilder();

        for (int i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (string.IsNullOrEmpty(token.Text)) continue;

            var brush = ResolveBrushForScope(token.ScopeName, palette);

            if (currentBrush == null)
            {
                currentBrush = brush;
                currentText.Append(token.Text);
            }
            else if (ReferenceEquals(currentBrush, brush) || currentBrush.Equals(brush))
            {
                currentText.Append(token.Text);
            }
            else
            {
                paragraph.Inlines.Add(new Run(currentText.ToString()) { Foreground = currentBrush });
                currentText.Clear();
                currentBrush = brush;
                currentText.Append(token.Text);
            }
        }

        if (currentText.Length > 0 && currentBrush != null)
        {
            paragraph.Inlines.Add(new Run(currentText.ToString()) { Foreground = currentBrush });
        }

        rtb.Document.Blocks.Add(paragraph);
        rtb.Document.PagePadding = new Thickness(6);
        rtb.Document.Background = Brushes.Transparent;
    }

    private sealed class CodeLineHeightConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            (double)value * 1.45;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }

    private sealed record ThemePalette(
        Brush PlainText,
        Brush Keyword,
        Brush ClassName,
        Brush String,
        Brush Comment,
        Brush Function,
        Brush Number,
        Brush XmlAttribute,
        Brush Preprocessor,
        Brush ControlKeyword);

    private static ThemePalette ResolveCurrentPalette(FrameworkElement element)
    {
        return new ThemePalette(
            PlainText: FindBrush(element, "TextPrimaryBrush", DefaultPlainBrush),
            Keyword: FindBrush(element, "CodeIdentifierBrush", DefaultKeywordBrush),
            ClassName: FindBrush(element, "AccentSuccessBrush", DefaultTypeBrush),
            String: FindBrush(element, "CodeStringBrush", DefaultStringBrush),
            Comment: FindBrush(element, "CodeCommentBrush", DefaultCommentBrush),
            Function: FindBrush(element, "CodeFunctionBrush", DefaultTypeBrush),
            Number: FindBrush(element, "CelestialGoldSolar", DefaultNumberBrush),
            XmlAttribute: FindBrush(element, "CodeIdentifierBrush", DefaultXmlAttrBrush),
            Preprocessor: FindBrush(element, "CelestialBrassBright", DefaultPreprocBrush),
            ControlKeyword: FindBrush(element, "AccentPrimaryBrush", DefaultControlKwBrush));
    }

    private static Brush ResolveBrushForScope(string scopeName, ThemePalette p)
    {
        if (string.IsNullOrEmpty(scopeName))
        {
            return p.PlainText;
        }

        return scopeName.ToLowerInvariant() switch
        {
            "keyword" => p.Keyword,
            "controlkeyword" => p.ControlKeyword,
            "classname" or "type" => p.ClassName,
            "string" or "stringverbatim" => p.String,
            "comment" or "xmldoccomment" => p.Comment,
            "xmldoctag" => p.Comment,
            "number" => p.Number,
            "xmlattribute" or "htmlattributename" => p.XmlAttribute,
            "xmlattributevalue" or "htmlattributevalue" => p.String,
            "xmlelement" or "htmlelementname" => p.ClassName,
            "preprocessorkeyword" => p.Preprocessor,
            _ => p.PlainText
        };
    }

    private static Brush FindBrush(FrameworkElement element, string resourceKey, SolidColorBrush fallback)
    {
        var res = element.TryFindResource(resourceKey) ?? Application.Current?.TryFindResource(resourceKey);
        return res is Brush brush ? brush : fallback;
    }

    private static SolidColorBrush FreezeBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
