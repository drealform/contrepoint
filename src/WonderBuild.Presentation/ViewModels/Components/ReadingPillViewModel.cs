using System;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Audio;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.ViewModels.Components;

/// <summary>
/// The floating reading pill: shown while the narrator reads, with Pause/Resume (when the voice can pause) and Stop.
/// It collapses to a small button so it never sits on top of anything important; the choice holds for the session.
/// </summary>
[GenViewModel]
public sealed partial class ReadingPillViewModel : ViewModelBase, IDisposable
{
    private readonly INarrationControl _narration;
    private readonly IUiDispatcher _dispatcher;

    [GenProp(isPrivateSet: true)]
    private bool _isReading;

    [GenProp(isPrivateSet: true)]
    private bool _isPaused;

    [GenProp(isPrivateSet: true)]
    private bool _canPause;

    [GenProp]
    private bool _isExpanded = true;

    public ReadingPillViewModel(INarrationControl narration, IUiDispatcher dispatcher)
    {
        _narration = narration ?? throw new ArgumentNullException(nameof(narration));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _narration.StateChanged += OnNarrationStateChanged;
        Sync();
    }

    [GenCommand]
    private void TogglePause()
    {
        if (!IsReading || !CanPause) return;
        if (IsPaused) _narration.Resume();
        else _narration.Pause();
    }

    [GenCommand]
    private void StopReading() => _narration.Stop();

    [GenCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;

    private void OnNarrationStateChanged() => _ = _dispatcher.InvokeAsync(Sync);

    private void Sync()
    {
        IsReading = _narration.IsReading;
        IsPaused = _narration.IsPaused;
        CanPause = _narration.CanPause;
    }

    public void Dispose() => _narration.StateChanged -= OnNarrationStateChanged;
}
