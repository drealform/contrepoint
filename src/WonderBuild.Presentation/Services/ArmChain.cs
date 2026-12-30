using System;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// Arm &amp; Locate runs as a chain: once the armed change is applied (saved or marked done) or rejected, the task's next
/// change (IStagingAreaCoordinator.NextToApply) is armed at once, with the editor left behind the app. The app comes
/// forward on the apply as always, showing the armed change to read; Arm next (Space in Inspection Focus) goes to it.
/// Any arm starts the chain, in Inspection Focus or outside it; a disarm (by the user or the editor), a conflict,
/// another task shown, Stop, or no change left ends it.
/// A Manual change is only shown (nothing of it goes to the editor); the chain goes on once the user has done or rejected it.
/// </summary>
public sealed class ArmChain : IDisposable
{
    private readonly IMutationWorkflowEngine _engine;
    private readonly IStagingAreaCoordinator _staging;
    private readonly IDiagnosticsLogSink? _log;

    // "Arm the next change at once" (off by default): read at each apply.
    private readonly Func<bool> _armAtOnce;

    // The chain's armed change: it continues once that change is both settled (applied or rejected) and released (no
    // longer armed). The engine does the two in either order (a save settles first, Mark Done releases first).
    private ScopedMutationId? _armedId;
    private bool _settled;
    private bool _released;
    private bool _armingNext;

    // Bumped whenever the chain ends, a new change is armed, or the chain is disposed: an arm of the next change that
    // was scheduled before then is dropped (after a session switch NextToApply is the new session's change).
    private int _generation;
    private bool _disposed;

    // The arm of the next change scheduled last: only it clears _armingNext. Not the generation, which that arm's own
    // success bumps (OnArmedItemChanged).
    private int _armTicket;

    public ArmChain(IMutationWorkflowEngine engine, IStagingAreaCoordinator staging, IUserSettingsSource settings, IDiagnosticsLogSink? log = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _staging = staging ?? throw new ArgumentNullException(nameof(staging));
        _log = log;
        ArgumentNullException.ThrowIfNull(settings);
        _armAtOnce = () => settings.Current.ArmNextChangeAtOnce;

        _engine.ArmedItemChanged += OnArmedItemChanged;
        _engine.ItemStateChanged += OnItemStateChanged;
        _staging.SelectedSessionChanged += Stop;
    }

    /// <summary>A change was armed and the chain will arm the next one once it is applied or rejected.</summary>
    public bool IsActive { get; private set; }

    /// <summary>The chain could not arm the next change (still loading, refused by the editor): Arm next is up to the user.</summary>
    public bool AwaitsArm => IsActive && !_armingNext && _engine.CurrentlyArmedItem == null;

    /// <summary>The arm of the next change started last (completed when none is running).</summary>
    public Task Continuation { get; private set; } = Task.CompletedTask;

    /// <summary>Raised when <see cref="IsActive"/> or <see cref="AwaitsArm"/> may have changed.</summary>
    public event Action? Changed;

    /// <summary>Ends the chain; the armed change, if any, stays armed.</summary>
    public void Stop()
    {
        _generation++;
        if (!IsActive && _armedId == null) return;
        IsActive = false;
        _armedId = null;
        Changed?.Invoke();
    }

    private void OnArmedItemChanged(MutationItemState? item)
    {
        if (item is { State: MutationLifecycleState.Armed })
        {
            _generation++;
            IsActive = true;
            _armedId = item.Id;
            _settled = false;
            _released = false;
            Changed?.Invoke();
            return;
        }

        if (item == null && _armedId != null)
        {
            _released = true;
            TryContinue();
        }
    }

    private void OnItemStateChanged(MutationItemState item)
    {
        if (_armedId is not { } armed)
        {
            // Nothing is armed while the chain waits at a Manual change: that one being settled moves it on.
            if (AwaitsArm && item.Action.IsManual() && item.State is MutationLifecycleState.Applied or MutationLifecycleState.Discarded) Continue();
            return;
        }
        if (!armed.Equals(item.Id)) return;

        switch (item.State)
        {
            case MutationLifecycleState.Applied or MutationLifecycleState.Discarded:
                _settled = true;
                TryContinue();
                break;
            case MutationLifecycleState.Ready or MutationLifecycleState.Conflict:
                Stop();
                break;
        }
    }

    private void TryContinue()
    {
        if (!_settled || !_released) return;
        _armedId = null;
        if (IsActive) Continue();
    }

    private void Continue()
    {
        if (_staging.NextToApply is not { } next)
        {
            Stop();
            return;
        }

        // The setting off, or a Manual change next: it is only shown (AwaitsArm: the HUD and Inspection Focus offer it), so
        // the editor's selection and the clipboard change only when the user arms one.
        if (next.Action.IsManual() || !_armAtOnce())
        {
            Changed?.Invoke();
            return;
        }

        _armingNext = true;
        Continuation = ArmNextAsync(_generation, ++_armTicket);
        Changed?.Invoke();
    }

    // The arm must not run inside the engine's event: it would raise the next change's arm before the listeners after
    // this one hear that the last one was released. The yield defers it past the event only where the event is raised
    // on the UI thread (editor events are); elsewhere (tests, a thread-pool caller) the arm may run alongside it. So a
    // listener subscribed after the chain must read the engine's current armed change, not the event's value (as the
    // arming HUD does).
    private async Task ArmNextAsync(int generation, int ticket)
    {
        await Task.Yield();
        try
        {
            // The chain may have ended (session switch, Stop, a disarm) or moved on (another arm) during the yield.
            if (_disposed || !IsActive || generation != _generation) return;
            if (_staging.NextToApply != null) await _staging.ArmNextAsync(bringEditorForward: false);
        }
        catch (Exception ex)
        {
            _log?.AppendLog($"[{DateTime.Now:HH:mm:ss}] [WARN] Arm next after an apply failed: {ex.Message}");
        }
        finally
        {
            // A stale arm (dropped above, or overtaken while it ran) leaves a newer one's pending flag alone.
            if (ticket == _armTicket) _armingNext = false;
        }

        if (!_disposed) Changed?.Invoke();
    }

    public void Dispose()
    {
        _disposed = true;
        _generation++;
        _engine.ArmedItemChanged -= OnArmedItemChanged;
        _engine.ItemStateChanged -= OnItemStateChanged;
        _staging.SelectedSessionChanged -= Stop;
    }
}
