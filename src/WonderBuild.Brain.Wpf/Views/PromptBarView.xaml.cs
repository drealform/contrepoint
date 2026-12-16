using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using WonderBuild.Brain.Wpf.Common;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels;

namespace WonderBuild.Brain.Wpf.Views;

public partial class PromptBarView : UserControl
{
    private const double PromptMaxHeight = 180;
    private const int PromptCollapseFromLines = 4;
    private const int PromptCollapsedLines = 2;
    private bool _promptCollapsed;

    public PromptBarView()
    {
        InitializeComponent();
        PromptTextBox.TextChanged += (_, _) => QueuePromptCollapseUpdate();
        PromptTextBox.SizeChanged += (_, e) => { if (e.WidthChanged) QueuePromptCollapseUpdate(); };
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is MainWindowViewModel oldVm) oldVm.PromptExecution.PromptFocusRequested -= OnPromptFocusRequested;
        if (e.NewValue is MainWindowViewModel newVm) newVm.PromptExecution.PromptFocusRequested += OnPromptFocusRequested;
    }

    // Queued: the request comes while the tab switch to the staging view is still being applied.
    private void OnPromptFocusRequested() =>
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(() =>
        {
            PromptTextBox.Focus();
            Keyboard.Focus(PromptTextBox);
            PromptTextBox.CaretIndex = PromptTextBox.Text.Length;
        }));

    // ================= PROMPT COLLAPSE (4+ WRAPPED LINES -> 2 LINES WITH A SCROLLBAR) =================

    private void QueuePromptCollapseUpdate() =>
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(UpdatePromptCollapse));

    /// <summary>
    /// LineCount counts wrapped lines once laid out. Showing the button narrows the text (more lines) and hiding it widens
    /// it (fewer lines), so the button cannot flicker at the threshold.
    /// </summary>
    private void UpdatePromptCollapse()
    {
        int lines = PromptTextBox.LineCount;
        if (lines < 0) return;

        bool canCollapse = lines >= PromptCollapseFromLines;
        if (!canCollapse) _promptCollapsed = false;
        PromptCollapseButton.Visibility = canCollapse ? Visibility.Visible : Visibility.Collapsed;
        PromptCollapseButton.Content = _promptCollapsed ? "▾" : "▴";
        PromptCollapseButton.ToolTip = _promptCollapsed ? "Expand the prompt" : "Collapse the prompt to 2 lines";

        double lineHeight = PromptTextBox.FontSize * PromptTextBox.FontFamily.LineSpacing;
        double collapsedHeight = Math.Ceiling(PromptCollapsedLines * lineHeight + PromptTextBox.Padding.Top + PromptTextBox.Padding.Bottom);
        PromptTextBox.MaxHeight = _promptCollapsed ? collapsedHeight : PromptMaxHeight;
    }

    private void OnPromptCollapseClick(object sender, RoutedEventArgs e)
    {
        _promptCollapsed = !_promptCollapsed;
        UpdatePromptCollapse();
        if (_promptCollapsed) PromptTextBox.ScrollToLine(Math.Max(0, PromptTextBox.GetLineIndexFromCharacterIndex(PromptTextBox.CaretIndex)));
    }

    public TextBox InputTextBox => PromptTextBox;

    private void OnRowMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        PromptTextBox.Focus();
        Keyboard.Focus(PromptTextBox);
        PromptTextBox.CaretIndex = PromptTextBox.Text.Length;
    }

    // ================= DRAG AND DROP HANDLERS =================

    private void PromptInput_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) || 
            e.Data.GetDataPresent(DataFormats.Bitmap) ||
            e.Data.GetDataPresent("PNG"))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
    }

    private async void PromptInput_Drop(object sender, DragEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;

        try
        {
            // 1. Files dropped from File Explorer / Desktop
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
                {
                    e.Handled = true;
                    await vm.AddAttachmentFilesAsync(files);
                    return;
                }
            }

            // 2. Direct Bitmap dropped from browser or graphical applications
            if (e.Data.GetDataPresent(DataFormats.Bitmap))
            {
                if (e.Data.GetData(DataFormats.Bitmap) is BitmapSource bmp)
                {
                    e.Handled = true;
                    byte[] pngBytes = WpfClipboardAttachmentProvider.EncodeToPng(bmp);
                    string fileName = $"dropped_image_{DateTime.Now:yyyyMMdd_HHmmss}.png";
                    vm.PromptExecution.AddAttachment(PromptAttachment.FromBytes(fileName, "image/png", pngBytes));
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[PromptBarView] Failed to ingest dropped payload.");
        }
    }

    // ================= KEYBOARD & CLIPBOARD PASTE HANDLERS =================

    private async void PromptTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;

        // Ctrl+V: a screenshot (Snipping Tool, PrtScn) is attached. Excel, Word and OneNote put a picture of the copied
        // content next to its text: then the text is pasted, as the user meant.
        if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            try
            {
                if (Clipboard.ContainsImage() && !Clipboard.ContainsText())
                {
                    e.Handled = true;
                    await vm.PromptExecution.PasteClipboardAttachmentAsync();
                    return;
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "[PromptBarView] Clipboard image check bypassed.");
            }
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        // Ctrl+M: Cycle the Task / Ask / Plan prompt mode (1-click alternative)
        if (e.Key == Key.M && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            if (DataContext is MainWindowViewModel vm)
            {
                // Not while a prompt runs: the mode buttons are disabled then (CanConfigurePrompt), as in Godot.
                if (vm.CanConfigurePrompt) vm.AgentConfig.CyclePromptType();
                e.Handled = true;
                return;
            }
        }

        // Ctrl+T: Cycle Thinking / Reasoning Effort Level
        if (e.Key == Key.T && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            if (DataContext is MainWindowViewModel vm)
            {
                // Not while a prompt runs: the effort picker is disabled then (CanConfigurePrompt), as in Godot.
                if (vm.CanConfigurePrompt) vm.AgentConfig.CycleReasoningLevel();
                e.Handled = true;
                return;
            }
        }

        if (PromptTextBox.IsKeyboardFocusWithin && e.Key == Key.Enter)
        {
            // Shift+Enter or Ctrl+Enter: Insert newline
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                // Through the selection, as typing does: it replaces a selection and stays on the undo stack.
                PromptTextBox.SelectedText = Environment.NewLine;
                PromptTextBox.CaretIndex = PromptTextBox.SelectionStart + PromptTextBox.SelectionLength;
                e.Handled = true;
                return;
            }

            // Enter alone: Submit prompt
            if (Keyboard.Modifiers == ModifierKeys.None)
            {
                if (DataContext is MainWindowViewModel vm &&
                    vm.HandleIntent(UserIntentAction.SubmitPrompt))
                {
                    e.Handled = true;
                    return;
                }
            }
        }

        // Escape: Cancel active generation
        if (e.Key == Key.Escape)
        {
            if (DataContext is MainWindowViewModel vm && vm.CanCancelGeneration)
            {
                vm.CancelGenerationCommand.Execute(null);
                e.Handled = true;
                return;
            }
        }

        base.OnPreviewKeyDown(e);
    }
}
