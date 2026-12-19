using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WonderBuild.Brain.Wpf.Common;

namespace WonderBuild.Brain.Wpf.Views;

/// <summary>
/// A modal dialog with one button per choice (styled like <see cref="InstanceConflictDialog"/>). The first choice is the
/// default button and the last is styled as the way out. Esc does nothing (the last choice may quit the app); Alt+F4 or
/// closing otherwise picks the last choice.
/// </summary>
public sealed class ChoiceDialog : Window
{
    private readonly int _cancelIndex;

    public int Choice { get; private set; }

    private readonly CheckBox? _check;

    /// <summary>The checkbox was ticked when a button was pressed (false without one).</summary>
    public bool IsChecked => _check?.IsChecked == true;

    public ChoiceDialog(string title, string message, IReadOnlyList<string> choices, string? checkLabel = null)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(choices);
        if (choices.Count == 0) throw new ArgumentException("A choice dialog needs at least one choice.", nameof(choices));

        _cancelIndex = choices.Count - 1;
        Choice = _cancelIndex;

        Title = title;
        Width = 640;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize;
        WindowStyle = WindowStyle.None;
        ShowInTaskbar = true;
        Background = new SolidColorBrush(Color.FromRgb(0x0D, 0x11, 0x17));
        Foreground = new SolidColorBrush(Color.FromRgb(0xE6, 0xED, 0xF3));

        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == System.Windows.Input.MouseButtonState.Pressed)
            {
                DragMove();
            }
        };

        var stack = new StackPanel();
        stack.Children.Add(AppFontSizes.Set(new TextBlock
        {
            Text = title,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0xE5, 0xC0, 0x7B)),
            Margin = new Thickness(0, 0, 0, 14)
        }, 15));

        stack.Children.Add(new ScrollViewer
        {
            MaxHeight = 420,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 0, 0, 22),
            Content = AppFontSizes.Set(new TextBox
            {
                Text = message,
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1))
            }, 12.5)
        });

        if (!string.IsNullOrWhiteSpace(checkLabel))
        {
            _check = AppFontSizes.Set(new CheckBox
            {
                // A TextBlock: wraps, and an underscore in the label is text, not an access key.
                Content = new TextBlock { Text = checkLabel, TextWrapping = TextWrapping.Wrap },
                Foreground = new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1)),
                Margin = new Thickness(0, -8, 0, 18),
            }, 12.5);
            System.Windows.Automation.AutomationProperties.SetAutomationId(_check, "ChoiceDialog.Check");
            stack.Children.Add(_check);
        }

        var buttonRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        for (int i = 0; i < choices.Count; i++)
        {
            buttonRow.Children.Add(CreateButton(choices[i], i, isDefault: i == 0, isCancel: i == _cancelIndex));
        }
        stack.Children.Add(buttonRow);

        Content = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xD4, 0xAF, 0x37)),
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(24),
            Child = stack
        };
    }

    /// <summary>Shows the dialog modally (owned by <paramref name="owner"/> when given) and returns the chosen index.</summary>
    public static int Prompt(Window? owner, string title, string message, IReadOnlyList<string> choices) =>
        PromptWithCheck(owner, title, message, choices, null).Choice;

    /// <summary>As <see cref="Prompt"/>, with a checkbox under the message; returns the choice and whether it was ticked.</summary>
    public static (int Choice, bool Checked) PromptWithCheck(Window? owner, string title, string message, IReadOnlyList<string> choices, string? checkLabel)
    {
        var dialog = new ChoiceDialog(title, message, choices, checkLabel);
        if (owner != null)
        {
            dialog.Owner = owner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }

        dialog.ShowDialog();
        return (dialog.Choice, dialog.IsChecked);
    }

    private Button CreateButton(string text, int index, bool isDefault, bool isCancel)
    {
        var accent = isCancel ? Color.FromRgb(0xF8, 0x71, 0x71) : Color.FromRgb(0x38, 0xBD, 0xF8);
        var button = new Button
        {
            Content = text,
            MinWidth = 104,
            Height = 32,
            Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(10, 0, 0, 0),
            FontWeight = isDefault ? FontWeights.Bold : FontWeights.SemiBold,
            Cursor = System.Windows.Input.Cursors.Hand,
            Background = new SolidColorBrush(isCancel ? Color.FromRgb(0x2D, 0x15, 0x15) : Color.FromRgb(0x1E, 0x29, 0x3B)),
            Foreground = new SolidColorBrush(accent),
            BorderBrush = new SolidColorBrush(accent),
            BorderThickness = new Thickness(isDefault ? 1.5 : 1),
            IsDefault = isDefault
        };
        AppFontSizes.Set(button, 12);
        button.Click += (_, _) =>
        {
            Choice = index;
            DialogResult = true;
        };
        return button;
    }
}
