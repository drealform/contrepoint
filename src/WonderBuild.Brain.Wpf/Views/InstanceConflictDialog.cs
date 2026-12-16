using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WonderBuild.Brain.Wpf.Common;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Brain.Wpf.Views;

/// <summary>
/// Dedicated modal dialog displayed at startup when another instance of WonderBuild Brain (WPF or Godot)
/// is already occupying the session database or IPC channel.
/// </summary>
public sealed class InstanceConflictDialog : Window
{
    public InstanceConflictChoice Choice { get; private set; } = InstanceConflictChoice.Exit;

    public InstanceConflictDialog(string message)
    {
        Title = "Contrepoint — Instance Conflict";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        Background = new SolidColorBrush(Color.FromRgb(0x0D, 0x11, 0x17));
        Foreground = new SolidColorBrush(Color.FromRgb(0xE6, 0xED, 0xF3));

        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == System.Windows.Input.MouseButtonState.Pressed)
            {
                DragMove();
            }
        };

        var rootBorder = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xD4, 0xAF, 0x37)), // Celestial Gold
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(24)
        };

        var stack = new StackPanel();

        // 1. Header with Warning Icon
        var headerRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
        var icon = new TextBlock
        {
            Text = "⚠ ",
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0xE5, 0xC0, 0x7B)),
            VerticalAlignment = VerticalAlignment.Center
        };
        var title = new TextBlock
        {
            Text = "Contrepoint — Instance Already Running",
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0xE5, 0xC0, 0x7B)),
            VerticalAlignment = VerticalAlignment.Center
        };
        AppFontSizes.Set(icon, 20);
        AppFontSizes.Set(title, 15);
        headerRow.Children.Add(icon);
        headerRow.Children.Add(title);
        stack.Children.Add(headerRow);

        // 2. Explanatory Message
        var body = new TextBlock
        {
            Text = $"{message}\n\nPlease close the other running instance and click Retry, or click Exit to quit.",
            LineHeight = 18,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1)),
            Margin = new Thickness(0, 0, 0, 22)
        };
        AppFontSizes.Set(body, 12.5);
        stack.Children.Add(body);

        // 3. Action Buttons Row (Retry & Exit)
        var buttonRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        var exitBtn = new Button
        {
            Content = "✕ Exit",
            Width = 96,
            Height = 32,
            FontWeight = FontWeights.SemiBold,
            Cursor = System.Windows.Input.Cursors.Hand,
            Background = new SolidColorBrush(Color.FromRgb(0x2D, 0x15, 0x15)),
            Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x7F, 0x1D, 0x1D)),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 10, 0),
            IsCancel = true // Esc exits (the dialog has no title bar to close it)
        };
        AppFontSizes.Set(exitBtn, 12);
        exitBtn.Click += (_, _) =>
        {
            Choice = InstanceConflictChoice.Exit;
            DialogResult = false;
            Close();
        };

        var retryBtn = new Button
        {
            Content = "⟳ Retry",
            Width = 104,
            Height = 32,
            FontWeight = FontWeights.Bold,
            Cursor = System.Windows.Input.Cursors.Hand,
            Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x29, 0x3B)),
            Foreground = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)),
            BorderThickness = new Thickness(1.5),
            IsDefault = true
        };
        AppFontSizes.Set(retryBtn, 12);
        retryBtn.Click += (_, _) =>
        {
            Choice = InstanceConflictChoice.Retry;
            DialogResult = true;
            Close();
        };

        buttonRow.Children.Add(exitBtn);
        buttonRow.Children.Add(retryBtn);
        stack.Children.Add(buttonRow);

        rootBorder.Child = stack;
        Content = rootBorder;
    }

    public static InstanceConflictChoice Prompt(string message)
    {
        var dialog = new InstanceConflictDialog(message);
        dialog.ShowDialog();
        return dialog.Choice;
    }
}
