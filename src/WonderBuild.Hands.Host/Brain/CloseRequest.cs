using System;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Hands.Host.Brain;

/// <summary>What came of asking the Brain to close.</summary>
public enum CloseOutcome
{
    /// <summary>The Brain is closing (it said so, or an older Brain dropped its connection without answering).</summary>
    Closing,

    /// <summary>The Brain's user kept it open.</summary>
    Cancelled,

    /// <summary>No answer in time: the Brain is left as it is.</summary>
    NoAnswer,
}

/// <summary>
/// Close Brain asks the Brain to close (<c>window/closeBrain</c>). The Brain asks its user first when there is work to
/// lose, as its own window close does, and answers <c>window/closeAnswer</c> with <c>{ closing }</c> before its
/// connection drops; this waits for that answer (VS Code Hands: closeRequest.ts). A Brain from before the answer closes
/// without one: its dropped connection counts as closing.
/// </summary>
public sealed class CloseRequest
{
    /// <summary>How long the Brain's user has to answer before Hands gives up and leaves the Brain as it is.</summary>
    public static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(10);

    private readonly object _gate = new();
    private TaskCompletionSource<bool>? _pending;
    private Task<CloseOutcome>? _inFlight;

    /// <summary>The Brain's <c>window/closeAnswer</c>; an answer nobody waits for (Hands gave up) is ignored.</summary>
    public void Receive(bool closing)
    {
        TaskCompletionSource<bool>? pending;
        lock (_gate)
        {
            pending = _pending;
            _pending = null;
        }
        pending?.TrySetResult(closing);
    }

    /// <summary>
    /// Sends the close request and waits for the Brain's answer, its dropped connection, or the timeout. A second request
    /// while one waits (Close pressed twice) joins it: the Brain is asked once and both get the same outcome.
    /// </summary>
    public Task<CloseOutcome> AskAsync(Action send, Func<bool> isConnected, TimeSpan timeout, CancellationToken ct)
    {
        lock (_gate)
        {
            if (_inFlight is { IsCompleted: false } running) return running;
            _inFlight = AskOnceAsync(send, isConnected, timeout, ct);
            return _inFlight;
        }
    }

    private async Task<CloseOutcome> AskOnceAsync(Action send, Func<bool> isConnected, TimeSpan timeout, CancellationToken ct)
    {
        await Task.Yield(); // out of the lock before send() runs

        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate) _pending = answer;
        try
        {
            send();
            var deadline = DateTime.UtcNow + timeout;
            while (!answer.Task.IsCompleted)
            {
                if (!isConnected()) return CloseOutcome.Closing;
                if (DateTime.UtcNow >= deadline) return CloseOutcome.NoAnswer;
                await Task.WhenAny(answer.Task, Task.Delay(50, ct)).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
            }
            return await answer.Task.ConfigureAwait(false) ? CloseOutcome.Closing : CloseOutcome.Cancelled;
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_pending, answer)) _pending = null;
            }
        }
    }
}
