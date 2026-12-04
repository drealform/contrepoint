using System;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// Whether the active session is being switched (a session or task switch, or following the editor to another
/// workspace). A run waits for the switch to end, so it is recorded in the session the switch lands on. Kept apart from
/// <see cref="SessionInteractionGate"/>, which depends on the prompt view model the run path belongs to.
/// </summary>
public sealed class SessionSwitchState
{
    private readonly object _lock = new();
    private int _depth;
    private TaskCompletionSource? _idle;

    public bool IsSwitching
    {
        get { lock (_lock) return _depth > 0; }
    }

    /// <summary>Marks a switch until the returned scope is disposed; scopes may overlap.</summary>
    public IDisposable Begin()
    {
        lock (_lock) _depth++;
        return new Scope(this);
    }

    /// <summary>Completes when no switch is running (at once when none is).</summary>
    public Task WhenIdleAsync()
    {
        lock (_lock)
        {
            if (_depth == 0) return Task.CompletedTask;
            _idle ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return _idle.Task;
        }
    }

    private void End()
    {
        TaskCompletionSource? idle = null;
        lock (_lock)
        {
            if (_depth == 0) return;
            if (--_depth == 0)
            {
                idle = _idle;
                _idle = null;
            }
        }

        idle?.TrySetResult();
    }

    private sealed class Scope : IDisposable
    {
        private SessionSwitchState? _owner;

        public Scope(SessionSwitchState owner) => _owner = owner;

        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.End();
    }
}
