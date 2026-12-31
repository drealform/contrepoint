using System;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Audio.Phonon;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.Services.Audio;

/// <summary>
/// Installs and removes Phonon for the whole app: Settings shows its state and its one button, and the message that no
/// voice is configured can start it too. INVARIANT: nothing is downloaded before the user presses a button that says so.
/// </summary>
public sealed class PhononInstall
{
    private const long Megabyte = 1_000_000;

    private readonly IPhononVoice _phonon;
    private readonly IUiDispatcher _dispatcher;
    private CancellationTokenSource? _installing;
    private long _downloaded;
    private string? _failure;
    private bool _isRemoving;

    public PhononInstall(IPhononVoice phonon, IUiDispatcher dispatcher)
    {
        _phonon = phonon ?? throw new ArgumentNullException(nameof(phonon));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    /// <summary>The state, and so the button and the status, changed. Raised on the UI thread.</summary>
    public event Action? Changed;

    public bool IsSupported => _phonon.UnsupportedReason == null;
    public bool IsInstalled => _phonon.IsInstalled;
    public bool IsInstalling => Volatile.Read(ref _installing) != null;

    public string Size => $"{Megabytes(_phonon.DownloadSize)} MB";

    public string ButtonText => IsInstalling ? "Cancel" : IsInstalled ? "Remove" : $"Install Phonon ({Size})";

    public string Status
    {
        get
        {
            if (_phonon.UnsupportedReason is { } reason) return reason;
            if (IsInstalling)
            {
                long done = Interlocked.Read(ref _downloaded);
                return done < _phonon.DownloadSize ? $"Downloading: {done / Megabyte} of {Size}" : "Checking that it can speak…";
            }
            if (_failure != null) return _failure;
            return IsInstalled ? "Installed." : "Not installed.";
        }
    }

    /// <summary>What the button does now: installs, cancels the install, or removes it.</summary>
    public async Task PressAsync()
    {
        if (_isRemoving) return; // half removed it counts as not installed: a second press would download it again
        if (Volatile.Read(ref _installing) is { } running)
        {
            running.Cancel();
            return;
        }
        if (!IsInstalled)
        {
            await InstallAsync();
            return;
        }

        _failure = null;
        _isRemoving = true;
        try
        {
            await Task.Run(_phonon.Remove);
        }
        catch (PhononException ex)
        {
            _failure = ex.Message;
        }
        finally
        {
            _isRemoving = false;
        }
        Announce();
    }

    /// <summary>Installs it unless it is installed or being installed. A failure is in <see cref="Status"/>, never thrown.</summary>
    public async Task InstallAsync()
    {
        using var cancel = new CancellationTokenSource();
        if (!IsSupported || IsInstalled || Interlocked.CompareExchange(ref _installing, cancel, null) != null) return;

        _failure = null;
        Interlocked.Exchange(ref _downloaded, 0);
        Announce();
        try
        {
            await Task.Run(() => _phonon.InstallAsync(new Downloaded(this), cancel.Token), CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            // Cancelled by the button: back to "Not installed."
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[Phonon] The install failed.");
            _failure = ex is PhononException ? ex.Message : $"Phonon could not be installed: {ex.Message}";
        }
        finally
        {
            Volatile.Write(ref _installing, null);
        }
        Announce();
    }

    private void OnDownloaded(long bytes)
    {
        long before = Interlocked.Exchange(ref _downloaded, bytes);
        if (before / Megabyte != bytes / Megabyte || bytes == _phonon.DownloadSize) Announce();
    }

    private void Announce() => _ = _dispatcher.InvokeAsync(() => Changed?.Invoke());

    private static long Megabytes(long bytes) => (bytes + Megabyte / 2) / Megabyte;

    /// <summary>Reports in order and at once, unlike <see cref="Progress{T}"/>.</summary>
    private sealed class Downloaded(PhononInstall owner) : IProgress<long>
    {
        public void Report(long value) => owner.OnDownloaded(value);
    }
}
