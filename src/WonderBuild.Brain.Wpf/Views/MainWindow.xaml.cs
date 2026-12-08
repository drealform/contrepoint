using System;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Brain.Wpf.Common;
using WonderBuild.Brain.Wpf.Interop;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Logging;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Common.Interop;
using WonderBuild.Presentation.ViewModels;

namespace WonderBuild.Brain.Wpf;

public partial class MainWindow : Window
{
    private const int WM_NCHITTEST = 0x0084;
    private const int HTTOP = 12;
    private const int HTTOPLEFT = 13;
    private const int HTTOPRIGHT = 14;
    private const double TopResizeThreshold = 6.0;

    private readonly MainWindowViewModel _viewModel;
    private WindowsWindowPlacement? _windowPlacement;

    public MainWindow(MainWindowViewModel viewModel)
    {
        InitializeComponent();
        ToolsMenuPopup.CustomPopupPlacementCallback = PlacePopupBottomRight;

        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = _viewModel;

        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
        ContentRendered += MainWindow_ContentRendered;
        // App-level, so moving between the Brain's own windows does not count as coming back.
        Application.Current.Activated += OnAppActivated;
        Closed += (_, _) => Application.Current.Activated -= OnAppActivated;
    }

    private void OnAppActivated(object? sender, EventArgs e)
    {
        if (_viewModel.IsFocusModeActive)
        {
            App.Services?.GetService<ICueSoundPlayer>().PlayIfEnabled(CueSound.FocusReturn);
        }
    }

    public MainWindow() : this(App.Services!.GetRequiredService<MainWindowViewModel>())
    {
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);

        if (!BrainLaunchOptions.Current.IsUnattended)
        {
            _windowPlacement = WindowsWindowPlacement.Attach(
                hwnd,
                Path.Combine(UserSettingsManager.Instance.AppFolder, "window-placement-wpf.json"),
                () => WindowState = WindowState.Maximized);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Frameless (WindowStyle None): maximized, stay inside the monitor's work area instead of covering the taskbar.
        if (msg == MaximizedWorkArea.WM_GETMINMAXINFO)
        {
            MaximizedWorkArea.Apply(hwnd, lParam);
            return IntPtr.Zero;
        }

        // Restore native top/corner resizing in Normal state
        if (msg == WM_NCHITTEST && WindowState == WindowState.Normal)
        {
            int screenX = unchecked((short)(lParam.ToInt64() & 0xFFFF));
            int screenY = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));

            Point pt = PointFromScreen(new Point(screenX, screenY));

            if (pt.Y <= TopResizeThreshold)
            {
                if (pt.X <= TopResizeThreshold * 2)
                {
                    handled = true;
                    return (IntPtr)HTTOPLEFT;
                }

                if (pt.X >= ActualWidth - (TopResizeThreshold * 2))
                {
                    handled = true;
                    return (IntPtr)HTTOPRIGHT;
                }

                handled = true;
                return (IntPtr)HTTOP;
            }
        }

        return IntPtr.Zero;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        await _viewModel.InitializeAsync();
    }

    private void MainWindow_ContentRendered(object? sender, EventArgs e)
    {
        ContentRendered -= MainWindow_ContentRendered;
        StartupTimeline.Mark("first frame (ContentRendered)");
    }

    private bool _bypassCloseConfirmation;

    public void CloseFromPeripheral()
    {
        _bypassCloseConfirmation = true;
        Close();
    }

    /// <summary>
    /// Asks before exiting when there is work to lose (a running prompt, prompts or changes since startup); true when
    /// there is nothing to lose or the user said Yes. The window's own close and the editor's close request both ask it.
    /// </summary>
    public bool ConfirmExit()
    {
        if (!_viewModel.ShouldConfirmClose()) return true;

        var message = _viewModel.IsGenerating
            ? "A prompt is currently being executed. Are you sure you want to cancel and exit Contrepoint?"
            : "Prompts or changes were made since startup. Are you sure you want to exit Contrepoint?";

        var result = MessageBox.Show(
            this,
            message,
            "Confirm Exit",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        return result == MessageBoxResult.Yes;
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!_bypassCloseConfirmation && !ConfirmExit())
        {
            e.Cancel = true;
            return;
        }

        _windowPlacement?.Save();
        PromptBar.CancelDictation();
        Loaded -= MainWindow_Loaded;
        Closing -= MainWindow_Closing;
        ContentRendered -= MainWindow_ContentRendered;


    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (PromptBar.TryHandleDictationKey(e))
        {
            e.Handled = true;
            return;
        }

        if (DataContext is MainWindowViewModel vm)
        {
            var shortcut = WpfInputMapper.ToShortcut(e.Key, Keyboard.Modifiers);
            if (shortcut.HasValue && vm.Intents.TryExecuteShortcut(shortcut.Value, textFieldFocused: IsTextFieldFocused()))
            {
                e.Handled = true;
                return;
            }
        }

        base.OnPreviewKeyDown(e);
    }

    private static bool IsTextFieldFocused() => Keyboard.FocusedElement switch
    {
        System.Windows.Controls.Primitives.TextBoxBase { IsReadOnly: false } => true,
        System.Windows.Controls.PasswordBox => true,
        System.Windows.Controls.ComboBox { IsEditable: true } => true,
        _ => false
    };

    // ================= TITLE BAR DRAGGING & CAPTION BUTTONS =================

    private void OnTitleBarMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Don't drag if user clicked an interactive control (ComboBox, Button, CheckBox, TextBox)
        if (IsInteractiveControl(e.OriginalSource as DependencyObject))
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            OnMaximizeRestoreClick(sender, e);
        }
        else if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private static bool IsInteractiveControl(DependencyObject? element)
    {
        while (element != null)
        {
            if (element is System.Windows.Controls.Primitives.ButtonBase or
                TextBox or
                ComboBox or
                System.Windows.Controls.Primitives.Selector or
                System.Windows.Controls.Primitives.ScrollBar or
                System.Windows.Controls.Primitives.Thumb)
            {
                return true;
            }

            element = element is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);
        }

        return false;
    }

    private static System.Windows.Controls.Primitives.CustomPopupPlacement[] PlacePopupBottomRight(Size popupSize, Size targetSize, Point offset) =>
    [
        new System.Windows.Controls.Primitives.CustomPopupPlacement(
            new Point(targetSize.Width - popupSize.Width, targetSize.Height + 4),
            System.Windows.Controls.Primitives.PopupPrimaryAxis.Horizontal)
    ];

    private void OnToolsMenuActionClick(object sender, RoutedEventArgs e)
    {
        ToolsMenuToggle.IsChecked = false;
    }

    private void OnPinClick(object sender, RoutedEventArgs e)
    {
        Topmost = PinButton.IsChecked == true;
        PinButton.ToolTip = Topmost ? "Unpin (Disable Always on Top)" : "Pin (Always on Top)";
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void OnMaximizeRestoreClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized 
            ? WindowState.Normal 
            : WindowState.Maximized;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);

        if (MaximizeIconPath == null) return;

        if (WindowState == WindowState.Maximized)
        {
            // Restore icon (two overlapping boxes)
            MaximizeIconPath.Data = Geometry.Parse("M 3,1 L 9,1 L 9,7 L 7,7 M 1,3 L 7,3 L 7,9 L 1,9 Z");
        }
        else
        {
            // Maximize icon (single square box)
            MaximizeIconPath.Data = Geometry.Parse("M 1,1 L 9,1 L 9,9 L 1,9 Z");
        }
    }
}
