using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using WonderBuild.Presentation.Segments;

namespace WonderBuild.Brain.Wpf.Views;

/// <summary>
/// An answer's or a design's text with its Markdown drawn (<see cref="MarkdownReader"/>). Font size, weight and colour are the control's
/// own. While an answer streams only the blocks that changed are made again. Copy gives the Markdown, Read the words.
/// </summary>
public sealed class MarkdownTextView : UserControl
{
    private const double LevelIndent = 18;
    private static readonly FontFamily CodeFont = new("Consolas, Cascadia Code, Courier New");
    private static readonly FontFamily SignFont = new("Segoe UI Symbol");
    private static readonly Style PlainBoxStyle = new(typeof(TextBox));

    public static readonly DependencyProperty MarkdownProperty = DependencyProperty.Register(
        nameof(Markdown), typeof(string), typeof(MarkdownTextView), new PropertyMetadata(string.Empty, (d, _) => ((MarkdownTextView)d).Refresh()));

    public static readonly DependencyProperty IsPlainProperty = DependencyProperty.Register(
        nameof(IsPlain), typeof(bool), typeof(MarkdownTextView), new PropertyMetadata(false, (d, _) => ((MarkdownTextView)d).Refresh()));

    public static readonly DependencyProperty LineHeightProperty = DependencyProperty.Register(
        nameof(LineHeight), typeof(double), typeof(MarkdownTextView), new PropertyMetadata(18.0, (d, _) => ((MarkdownTextView)d).Rebuild()));

    public static readonly DependencyProperty WholeTextProperty = DependencyProperty.Register(
        nameof(WholeText), typeof(string), typeof(MarkdownTextView));

    private readonly StackPanel _panel = new();
    private readonly List<MarkdownBlock> _shown = [];

    public MarkdownTextView()
    {
        Content = _panel;
        Focusable = false;
    }

    public string? Markdown
    {
        get => (string?)GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    /// <summary>Shown as it is: an error message.</summary>
    public bool IsPlain
    {
        get => (bool)GetValue(IsPlainProperty);
        set => SetValue(IsPlainProperty, value);
    }

    public double LineHeight
    {
        get => (double)GetValue(LineHeightProperty);
        set => SetValue(LineHeightProperty, value);
    }

    /// <summary>What Copy and Read act on when it is more than this text: the whole answer it is a part of.</summary>
    public string? WholeText
    {
        get => (string?)GetValue(WholeTextProperty);
        set => SetValue(WholeTextProperty, value);
    }

    public string TextToCopy => WholeText ?? Markdown ?? string.Empty;

    public string TextToRead => IsPlain ? TextToCopy : MarkdownReader.ToSpokenText(TextToCopy);

    /// <summary>The view <paramref name="element"/> is a part of, or null.</summary>
    public static MarkdownTextView? Of(DependencyObject? element)
    {
        while (element is not null and not MarkdownTextView) element = LogicalTreeHelper.GetParent(element);
        return element as MarkdownTextView;
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        // Headings and code are sized from it.
        if (e.Property == FontSizeProperty && _shown.Count > 0) Rebuild();
    }

    private void Rebuild()
    {
        _panel.Children.Clear();
        _shown.Clear();
        Refresh();
    }

    private void Refresh()
    {
        IReadOnlyList<MarkdownBlock> blocks = IsPlain
            ? [new MarkdownBlock(MarkdownBlockKind.Text, [new MarkdownRun(Markdown ?? string.Empty)])]
            : MarkdownReader.ReadAll(Markdown).Where(block => block.Kind != MarkdownBlockKind.Fence).ToList();
        int same = 0;
        while (same < _shown.Count && same < blocks.Count && _shown[same].IsSameAs(blocks[same])) same++;
        _panel.Children.RemoveRange(same, _panel.Children.Count - same);
        _shown.RemoveRange(same, _shown.Count - same);
        foreach (var block in blocks.Skip(same))
        {
            var element = Build(block);
            double gap = _shown.Count == 0 ? 0 : block.HasGapBefore || block.Kind == MarkdownBlockKind.Heading ? LineHeight * 0.55 : 2;
            element.Margin = new Thickness(element.Margin.Left, gap + element.Margin.Top, 0, element.Margin.Bottom);
            _panel.Children.Add(element);
            _shown.Add(block);
        }
    }

    private FrameworkElement Build(MarkdownBlock block) => block.Kind switch
    {
        MarkdownBlockKind.Heading => BuildHeading(block),
        MarkdownBlockKind.Item => BuildItem(block),
        MarkdownBlockKind.Quote => BuildQuote(block),
        MarkdownBlockKind.Divider => BuildDivider(),
        MarkdownBlockKind.Table => BuildBox(block.Table!.ToText()),
        MarkdownBlockKind.Code => BuildBox(block.Text),
        _ => BuildText(block)
    };

    private TextBlock BuildText(MarkdownBlock block)
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = LineHeight };
        foreach (var run in block.Runs) text.Inlines.Add(BuildInline(run));
        return text;
    }

    internal static Run BuildInline(MarkdownRun run)
    {
        // A Run draws "\n" as a line break.
        var inline = new Run(run.Text);
        if (run.Style.HasFlag(MarkdownStyle.Bold)) inline.FontWeight = FontWeights.Bold;
        if (run.Style.HasFlag(MarkdownStyle.Italic)) inline.FontStyle = FontStyles.Italic;
        if (run.Style.HasFlag(MarkdownStyle.Code))
        {
            inline.FontFamily = CodeFont;
            inline.SetResourceReference(TextElement.ForegroundProperty, "CodeIdentifierBrush");
        }
        if (run.Style.HasFlag(MarkdownStyle.Address)) inline.SetResourceReference(TextElement.ForegroundProperty, "TextMutedBrush");
        return inline;
    }

    private TextBlock BuildHeading(MarkdownBlock block)
    {
        var text = BuildText(block);
        double larger = block.Level switch { 1 => 4, 2 => 2.5, 3 => 1, _ => 0 };
        text.FontWeight = FontWeights.Bold;
        text.FontSize = FontSize + larger;
        text.LineHeight = LineHeight + larger;
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextBrightBrush");
        return text;
    }

    private Grid BuildItem(MarkdownBlock block)
    {
        var grid = new Grid { Margin = new Thickness(block.Level * LevelIndent, 0, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = LevelIndent });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var marker = new TextBlock { Text = block.Marker, LineHeight = LineHeight, Margin = new Thickness(2, 0, 6, 0) };
        // Both task boxes from one font: Windows draws the ticked one as an emoji otherwise.
        if (block.Marker is [.., '☐' or '☑']) marker.FontFamily = SignFont;
        grid.Children.Add(marker);
        var text = BuildText(block);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        return grid;
    }

    private Border BuildQuote(MarkdownBlock block)
    {
        var text = BuildText(block);
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        var border = new Border
        {
            Child = text,
            BorderThickness = new Thickness(2, 0, 0, 0),
            Padding = new Thickness(10, 0, 0, 0),
            Margin = new Thickness(block.Level * LevelIndent, 0, 0, 0)
        };
        border.SetResourceReference(Border.BorderBrushProperty, "BorderMutedBrush");
        return border;
    }

    private static Border BuildDivider()
    {
        var line = new Border { Height = 1, Margin = new Thickness(0, 6, 0, 6) };
        line.SetResourceReference(Border.BackgroundProperty, "BorderMutedBrush");
        return line;
    }

    /// <summary>Text in the code font that can be selected and scrolls sideways: a table, or code still streaming.</summary>
    private TextBox BuildBox(string content)
    {
        var box = new TextBox
        {
            Style = PlainBoxStyle,
            Text = content,
            IsReadOnly = true,
            IsUndoEnabled = false,
            FontFamily = CodeFont,
            FontSize = Math.Max(8, FontSize - 0.5),
            FontWeight = FontWeights.Normal,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6),
            Margin = new Thickness(0, 4, 0, 4),
            TextWrapping = TextWrapping.NoWrap,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        box.SetResourceReference(BackgroundProperty, "CodeEditorBackgroundBrush");
        box.SetResourceReference(BorderBrushProperty, "CodeEditorBorderBrush");
        box.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        return box;
    }
}
