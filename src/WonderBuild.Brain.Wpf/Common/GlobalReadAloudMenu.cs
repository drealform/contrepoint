using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Path = System.Windows.Shapes.Path;
using Shape = System.Windows.Shapes.Shape;
using Serilog;
using WonderBuild.Core.Audio;

namespace WonderBuild.Brain.Wpf.Common;

/// <summary>
/// Brings the narrator's "Read" item to text the implicit TextBlock style in App.xaml cannot reach:
/// every TextBox / RichTextBox (which only show WPF's built-in Cut/Copy/Paste menu) and every TextBlock
/// whose explicit Style replaced the implicit one and with it the GlobalTextBlockCopyMenu.
/// </summary>
public static class GlobalReadAloudMenu
{
    private const string TextBlockMenuKey = "GlobalTextBlockCopyMenu";
    private const string ReadItemTag = "ReadAloud";
    private const string StopIcon = "■";

    private static bool _registered;

    /// <summary>Call once at startup, after App resources load and before any window shows.</summary>
    public static void Register()
    {
        if (_registered) return;
        _registered = true;

        // Registered on FrameworkElement / FrameworkContentElement rather than on TextBox: TextBox and RichTextBox
        // register WPF's own editor-menu class handler on their exact type, which runs before any handler we could
        // add for them and marks the event handled. A base-type class handler instead runs at the first node of the
        // route (the TextBoxView / ScrollViewer inside the box's template, or a Run inside a RichTextBox), before the
        // event bubbles up to the box itself.
        var handler = new ContextMenuEventHandler(OnContextMenuOpening);
        EventManager.RegisterClassHandler(typeof(FrameworkElement), FrameworkElement.ContextMenuOpeningEvent, handler);
        EventManager.RegisterClassHandler(typeof(FrameworkContentElement), FrameworkContentElement.ContextMenuOpeningEvent, handler);

        if (Application.Current?.TryFindResource(TextBlockMenuKey) is ContextMenu textBlockMenu)
        {
            textBlockMenu.Opened += (_, _) => UpdateReadItem(textBlockMenu.Items.OfType<MenuItem>()
                .FirstOrDefault(i => ReadItemTag.Equals(i.Tag)));
        }
    }

    private static void OnContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (e.Handled || sender is not DependencyObject start) return;

        // Walk up from this node and decide which element the right-click belongs to.
        TextBlock? textBlock = null;
        for (DependencyObject? node = start; node != null; node = GetParent(node))
        {
            if (node is TextBoxBase box)
            {
                if (box.ContextMenu == null)
                {
                    OpenManually(BuildEditorMenu(box), box, e);
                }
                return;
            }

            // Someone owns this right-click already (a TextBlock still carrying the implicit style, or a parent
            // with its own menu): WPF opens that menu, so leave it alone.
            if (GetContextMenu(node) != null) return;

            // Button labels, menu item headers: not reading text.
            if (node is ButtonBase or MenuItem) return;

            if (textBlock == null && node is TextBlock tb) textBlock = tb;
        }

        if (textBlock != null &&
            !string.IsNullOrWhiteSpace((textBlock.Tag as string) ?? textBlock.Text) &&
            Application.Current?.TryFindResource(TextBlockMenuKey) is ContextMenu menu)
        {
            OpenManually(menu, textBlock, e);
        }
    }

    // A ContextMenu handed out during ContextMenuOpening to an element that had none is not opened by WPF
    // (it already decided there was nothing to open), so open it ourselves and stop the default menu.
    private static void OpenManually(ContextMenu menu, UIElement target, ContextMenuEventArgs e)
    {
        menu.IsOpen = false;
        menu.PlacementTarget = target;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private static ContextMenu BuildEditorMenu(TextBoxBase box)
    {
        var menu = new ContextMenu();
        menu.Items.Add(CommandItem(ApplicationCommands.Cut, box, "✂"));
        menu.Items.Add(CommandItem(ApplicationCommands.Copy, box, LineIconGeometry.Folios));
        menu.Items.Add(CommandItem(ApplicationCommands.Paste, box, null));
        menu.Items.Add(CommandItem(ApplicationCommands.SelectAll, box, null));
        menu.Items.Add(new Separator { Margin = new Thickness(0, 2, 0, 2) });

        var read = new MenuItem { Tag = ReadItemTag };
        read.Click += (_, _) =>
        {
            if (Narrator.Instance.IsSpeaking)
            {
                Narrator.Instance.Stop();
                return;
            }
            Speak(GetBoxText(box));
        };
        UpdateReadItem(read);
        menu.Items.Add(read);
        return menu;
    }

    // CommandTarget = the box so CanExecute (and thus enabled state, e.g. Cut/Paste on read-only boxes) is
    // evaluated against it rather than against whatever has keyboard focus while the popup is open.
    private static MenuItem CommandItem(RoutedUICommand command, TextBoxBase box, object? icon) => new()
    {
        Command = command,
        CommandTarget = box,
        Icon = icon switch
        {
            string glyph => Icon(glyph),
            Geometry geometry => LineIcon(geometry),
            _ => null
        }
    };

    /// <summary>Shows "Stop Reading" while the narrator is speaking (the Read click toggles), "Read" otherwise.</summary>
    private static void UpdateReadItem(MenuItem? item)
    {
        if (item == null) return;
        bool speaking = Narrator.Instance.IsSpeaking;
        item.Header = speaking ? "Stop Reading" : "Read";
        item.Icon = speaking ? Icon(StopIcon) : LineIcon(LineIconGeometry.Lyre);
    }

    private static TextBlock Icon(string glyph) => AppFontSizes.Set(new TextBlock
    {
        Text = glyph,
        VerticalAlignment = VerticalAlignment.Center
    }, 12);

    /// <summary>A stroked line icon in the menu item's text colour, like the Copy/Read icons in App.xaml.</summary>
    private static Path LineIcon(Geometry geometry)
    {
        var path = new Path
        {
            Data = geometry,
            StrokeThickness = 1.2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Width = 16,
            Height = 16,
            Stretch = Stretch.None,
            VerticalAlignment = VerticalAlignment.Center
        };
        path.SetBinding(Shape.StrokeProperty, new System.Windows.Data.Binding(nameof(MenuItem.Foreground))
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(MenuItem), 1)
        });
        return path;
    }

    /// <summary>The selection if there is one, otherwise the whole text.</summary>
    private static string GetBoxText(TextBoxBase box) => box switch
    {
        TextBox tb => tb.SelectionLength > 0 ? tb.SelectedText : tb.Text,
        RichTextBox rtb => !rtb.Selection.IsEmpty
            ? rtb.Selection.Text
            : new TextRange(rtb.Document.ContentStart, rtb.Document.ContentEnd).Text,
        _ => string.Empty
    };

    private static void Speak(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        _ = Narrator.Instance.SpeakAsync(text).ContinueWith(
            t => Log.Warning(t.Exception, "[ReadAloud] Narration failed."),
            TaskContinuationOptions.OnlyOnFaulted);
    }

    private static ContextMenu? GetContextMenu(DependencyObject node) => node switch
    {
        FrameworkElement fe => fe.ContextMenu,
        FrameworkContentElement fce => fce.ContextMenu,
        _ => null
    };

    // Visual parent first (template parts, popups), logical parent for content elements such as a Run in a
    // RichTextBox or the root of a popup.
    private static DependencyObject? GetParent(DependencyObject node)
    {
        if (node is Visual or System.Windows.Media.Media3D.Visual3D)
        {
            var visualParent = VisualTreeHelper.GetParent(node);
            if (visualParent != null) return visualParent;
        }
        return LogicalTreeHelper.GetParent(node);
    }
}
