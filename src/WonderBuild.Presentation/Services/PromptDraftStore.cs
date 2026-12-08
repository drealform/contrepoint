using System;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Presentation.Services;

/// <summary>Keeps the prompt typed and not sent, so it is shown again after a restart.</summary>
public interface IPromptDraftStore
{
    /// <summary>The saved draft; null when there is none.</summary>
    string? Load();

    /// <summary>Keeps <paramref name="draft"/> (blank: none). The write may come a little later.</summary>
    void Save(string? draft);

    /// <summary>Writes a draft still waiting to be written.</summary>
    Task FlushAsync();
}

/// <summary>
/// Keeps the draft in <see cref="UserSettings.PromptDraft"/>. Typing saves once it pauses (the whole settings file is
/// written each time), without the settings broadcast (only the prompt bar reads it); disposing writes what is pending.
/// </summary>
public sealed class SettingsPromptDraftStore : IPromptDraftStore, IDisposable
{
    public static readonly TimeSpan DefaultDelay = TimeSpan.FromMilliseconds(500);
    // Closing waits only as long as the write takes; the limit is for a hung disk. 2 s was missed on a busy machine
    // (the write's continuations wait for a free thread), which lost the draft.
    private static readonly TimeSpan DisposeFlushTimeout = TimeSpan.FromSeconds(5);

    private readonly UserSettingsManager _settings;
    private readonly TimeSpan _delay;
    private readonly Timer _timer;
    private readonly object _gate = new();
    private string? _draft;
    private bool _pending;
    private bool _disposed;

    // INVARIANT: writes run one after another in the order the drafts were saved, so an older draft never lands last.
    private Task _lastWrite = Task.CompletedTask;

    public SettingsPromptDraftStore(UserSettingsManager settings, TimeSpan? delay = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _delay = delay ?? DefaultDelay;
        _draft = Normalize(_settings.Current.PromptDraft);
        _timer = new Timer(_ => _ = FlushAsync(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public string? Load()
    {
        lock (_gate) return _draft;
    }

    public void Save(string? draft)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _draft = Normalize(draft);
            _pending = true;
            _timer.Change(_delay, Timeout.InfiniteTimeSpan);
        }
    }

    public Task FlushAsync()
    {
        lock (_gate)
        {
            if (!_pending) return _lastWrite;
            _pending = false;
            var draft = _draft;
            var previous = _lastWrite;
            _lastWrite = WriteAfterAsync(previous, draft);
            return _lastWrite;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _timer.Dispose();
            // Written again even when nothing is pending: another save of the settings may have replaced it.
            _pending = true;
        }

        try
        {
            // Off the caller's context: the write's continuations must not need a UI thread blocked here.
            if (!Task.Run(FlushAsync).Wait(DisposeFlushTimeout))
            {
                Serilog.Log.Warning("[PromptDraft] The draft was not written within {Timeout}.", DisposeFlushTimeout);
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[PromptDraft] Could not write the draft on close.");
        }
    }

    private async Task WriteAfterAsync(Task previous, string? draft)
    {
        try
        {
            await previous.ConfigureAwait(false);
        }
        catch
        {
            // The earlier write logged its own failure.
        }

        try
        {
            // Changed and written under the settings lock: this runs off the UI thread, beside other settings saves.
            await _settings.UpdateIfChangedAsync(settings =>
            {
                if (string.Equals(settings.PromptDraft, draft, StringComparison.Ordinal)) return false;
                settings.PromptDraft = draft;
                return true;
            }, notify: false).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[PromptDraft] Could not save the prompt draft.");
        }
    }

    private static string? Normalize(string? draft) => string.IsNullOrWhiteSpace(draft) ? null : draft;
}
