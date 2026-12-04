using System.ComponentModel;
using Godot;
using Serilog;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels;

namespace WonderBuild.Brain.Godot.Views;

public partial class PromptBarViewNode
{
    [Export] private Button _dictateBtn = null!;
    [Export] private Label _dictationStatusLabel = null!;

    private Func<PromptDictation>? _createDictation;
    private PromptDictation? _dictation;
    private CancellationTokenSource? _dictationCancellation;
    private volatile bool _dictationControlsDirty;
    private bool _dictatingButtonActive;

    internal bool TryHandleDictationKey(InputEventKey key)
    {
        if (_createDictation == null || key.AltPressed || key.MetaPressed)
        {
            return false;
        }

        if (key.Keycode == Key.Escape && !key.CtrlPressed && !key.ShiftPressed &&
            _dictationCancellation is { IsCancellationRequested: false })
        {
            CancelDictation();
            return true;
        }

        if (key.Keycode != Key.D || !key.CtrlPressed || !key.ShiftPressed)
        {
            return false;
        }

        if (!key.Echo)
        {
            _dictateBtn.EmitSignal(BaseButton.SignalName.Pressed);
        }

        return true;
    }

    internal void CancelDictation() => _dictationCancellation?.Cancel();

    private bool CanEditDictationPrompt(MainWindowViewModel vm) =>
        IsInstanceValid(this) && IsInsideTree() && IsVisibleInTree() &&
        ReferenceEquals(vm, _viewModel) && _promptTextEdit.Editable && PromptDictation.IsPromptAvailable(vm);

    private void RefreshDictationControls()
    {
        bool isRecording = _dictation is { CanStop: true };
        _dictateBtn.Visible = _createDictation != null;
        _dictateBtn.Disabled = _viewModel == null || !CanEditDictationPrompt(_viewModel) ||
            (_dictationCancellation != null &&
             (_dictationCancellation.IsCancellationRequested || !isRecording));

        if (isRecording != _dictatingButtonActive)
        {
            _dictatingButtonActive = isRecording;
            GodotStyleFactory.ApplyWpfButton(
                _dictateBtn, isRecording ? WpfButtonKind.Danger : WpfButtonKind.Secondary, 0, 0);
            _dictateBtn.TooltipText = isRecording
                ? "Recording… Click or press Ctrl+Shift+D to stop. Esc cancels."
                : "Dictate (Ctrl+Shift+D). Press again to stop recording. Esc cancels.";
        }
    }

    private void OnDictationAvailabilityChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (PromptDictation.HasPromptContextChanged(args))
        {
            _dictationControlsDirty = true;
        }
    }

    private async void OnDictatePressed()
    {
        var vm = _viewModel;
        var createDictation = _createDictation;
        if (vm == null || createDictation == null || !CanEditDictationPrompt(vm))
        {
            return;
        }

        if (_dictationCancellation != null)
        {
            _dictation?.Stop();
            RefreshDictationControls();
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _dictationCancellation = cancellation;
        PropertyChangedEventHandler contextChanged = (_, args) => OnActiveDictationContextChanged(args, cancellation);
        vm.PropertyChanged += contextChanged;
        vm.History.PropertyChanged += contextChanged;
        try
        {
            _dictation = createDictation();
            await RunDictationAsync(_dictation, vm, cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (ReferenceEquals(vm, _viewModel))
            {
                ShowDictationStatus(string.Empty);
            }
        }
        catch (Exception error)
        {
            Log.Warning(error, "Prompt dictation failed.");
            if (ReferenceEquals(vm, _viewModel) && !cancellation.IsCancellationRequested)
            {
                ShowDictationStatus($"Dictation failed. {error.Message}");
            }
        }
        finally
        {
            vm.History.PropertyChanged -= contextChanged;
            vm.PropertyChanged -= contextChanged;
            _dictation = null;
            _dictationCancellation = null;
            _dictationControlsDirty = true;
        }
    }

    private void OnActiveDictationContextChanged(PropertyChangedEventArgs args, CancellationTokenSource cancellation)
    {
        if (!PromptDictation.HasPromptContextChanged(args))
        {
            return;
        }

        if (OS.GetMainThreadId() == OS.GetThreadCallerId())
        {
            CancelIfActive(cancellation);
        }
        else
        {
            Callable.From(() => CancelIfActive(cancellation)).CallDeferred();
        }
    }

    private void CancelIfActive(CancellationTokenSource cancellation)
    {
        if (ReferenceEquals(_dictationCancellation, cancellation))
        {
            cancellation.Cancel();
        }
    }

    private async Task RunDictationAsync(PromptDictation dictation, MainWindowViewModel vm, CancellationToken cancellationToken)
    {
        var transcript = await dictation.RunAsync(
            () => CanEditDictationPrompt(vm), ShowDictationStatus, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!ReferenceEquals(vm, _viewModel))
        {
            return;
        }

        ShowDictationStatus(transcript == string.Empty ? "No speech detected." : string.Empty);
        if (!string.IsNullOrEmpty(transcript) && CanEditDictationPrompt(vm))
        {
            InsertTranscript(transcript);
        }
    }

    private void ShowDictationStatus(string status)
    {
        _dictationControlsDirty = true;
        if (IsInstanceValid(_dictationStatusLabel))
        {
            _dictationStatusLabel.Text = status;
            _dictationStatusLabel.TooltipText = status;
            _dictationStatusLabel.Visible = status.Length > 0;
        }
    }

    private void InsertTranscript(string transcript)
    {
        string line = _promptTextEdit.GetLine(_promptTextEdit.GetCaretLine());
        int caretColumn = _promptTextEdit.GetCaretColumn();
        int stringIndex = 0;
        for (int column = 0; column < caretColumn && stringIndex < line.Length; column++)
        {
            stringIndex += char.IsSurrogatePair(line, stringIndex) ? 2 : 1;
        }

        string insertion = PromptDictation.FormatInsertion(line, stringIndex, transcript);
        _promptTextEdit.Deselect(0);
        _promptTextEdit.InsertTextAtCaret(insertion, 0);
        _promptTextEdit.GrabFocus();
    }
}
