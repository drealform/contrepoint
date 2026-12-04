using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels;

namespace WonderBuild.Brain.Wpf.Views;

public partial class PromptBarView
{
    public static RoutedUICommand DictateCommand { get; } = new("Dictate", nameof(DictateCommand), typeof(PromptBarView));

    private static readonly DependencyPropertyKey DictationStatusPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(DictationStatus), typeof(string), typeof(PromptBarView), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty DictationStatusProperty = DictationStatusPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey IsDictatingPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(IsDictating), typeof(bool), typeof(PromptBarView), new PropertyMetadata(false));

    public static readonly DependencyProperty IsDictatingProperty = IsDictatingPropertyKey.DependencyProperty;

    private PromptDictation? _dictation;
    private CancellationTokenSource? _dictationCancellation;

    public string DictationStatus
    {
        get => (string)GetValue(DictationStatusProperty);
        private set => SetValue(DictationStatusPropertyKey, value);
    }

    public bool IsDictating
    {
        get => (bool)GetValue(IsDictatingProperty);
        private set => SetValue(IsDictatingPropertyKey, value);
    }

    internal bool TryHandleDictationKey(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None &&
            _dictationCancellation is { IsCancellationRequested: false })
        {
            CancelDictation();
            return true;
        }

        if (e.Key != Key.D || Keyboard.Modifiers != (ModifierKeys.Control | ModifierKeys.Shift))
        {
            return false;
        }

        if (!e.IsRepeat && DictateCommand.CanExecute(null, this))
        {
            DictateCommand.Execute(null, this);
        }

        return true;
    }

    internal void CancelDictation() => _dictationCancellation?.Cancel();

    private void OnDictationUnloaded(object sender, RoutedEventArgs e) => CancelDictation();

    private bool CanEditPrompt(MainWindowViewModel vm) =>
        IsLoaded && IsEnabled && ReferenceEquals(DataContext, vm) && PromptTextBox.IsEnabled &&
        !PromptTextBox.IsReadOnly && PromptDictation.IsPromptAvailable(vm);

    private void OnDictateCanExecute(object sender, CanExecuteRoutedEventArgs e)
    {
        e.CanExecute = DataContext is MainWindowViewModel vm && CanEditPrompt(vm) &&
            (_dictationCancellation == null ||
             (!_dictationCancellation.IsCancellationRequested && _dictation is { CanStop: true }));
        e.Handled = true;
    }

    private async void OnDictateExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        e.Handled = true;
        if (DataContext is not MainWindowViewModel vm || !CanEditPrompt(vm))
        {
            return;
        }

        if (_dictationCancellation != null)
        {
            _dictation?.Stop();
            CommandManager.InvalidateRequerySuggested();
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _dictationCancellation = cancellation;
        PropertyChangedEventHandler contextChanged = (_, args) => OnDictationContextChanged(args, cancellation);
        vm.PropertyChanged += contextChanged;
        vm.History.PropertyChanged += contextChanged;
        try
        {
            var services = App.Services ?? throw new InvalidOperationException("Application services are unavailable.");
            _dictation = services.GetRequiredService<PromptDictation>();
            string? transcript = await _dictation.RunAsync(() => CanEditPrompt(vm), ShowDictationStatus, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            ShowDictationStatus(transcript == string.Empty ? "No speech detected." : string.Empty);
            if (!string.IsNullOrEmpty(transcript) && CanEditPrompt(vm))
            {
                InsertTranscript(transcript);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            DictationStatus = string.Empty;
        }
        catch (Exception error)
        {
            Log.Warning(error, "Prompt dictation failed.");
            DictationStatus = $"Dictation failed. {error.Message}";
        }
        finally
        {
            vm.History.PropertyChanged -= contextChanged;
            vm.PropertyChanged -= contextChanged;
            _dictation = null;
            _dictationCancellation = null;
            IsDictating = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private void OnDictationContextChanged(PropertyChangedEventArgs args, CancellationTokenSource cancellation)
    {
        if (PromptDictation.HasPromptContextChanged(args))
        {
            if (Dispatcher.CheckAccess())
            {
                CancelIfActive(cancellation);
            }
            else
            {
                Dispatcher.InvokeAsync(() => CancelIfActive(cancellation));
            }
        }
    }

    private void CancelIfActive(CancellationTokenSource cancellation)
    {
        if (ReferenceEquals(_dictationCancellation, cancellation))
        {
            cancellation.Cancel();
        }
    }

    private void ShowDictationStatus(string status)
    {
        DictationStatus = status;
        IsDictating = _dictation is { CanStop: true };
        CommandManager.InvalidateRequerySuggested();
    }

    private void InsertTranscript(string transcript)
    {
        int caret = PromptTextBox.CaretIndex;
        string insertion = PromptDictation.FormatInsertion(PromptTextBox.Text, caret, transcript);
        PromptTextBox.Select(caret, 0);
        PromptTextBox.SelectedText = insertion;
        PromptTextBox.CaretIndex = caret + insertion.Length;
        PromptTextBox.Focus();
    }
}
