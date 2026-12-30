using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.Services.Audio;

/// <summary>
/// Reads a text with an online or local speech service: splits it into parts (<see cref="SpeechTextSplitter"/>), fetches the next parts' audio while one
/// plays, retries a busy service, and stops, pauses and cleans up. A narrator adds only how one part becomes audio.
/// </summary>
public abstract class ChunkedNarratorProvider : IVolumeConfigurableNarratorProvider, IPausableNarratorProvider
{
    private const int MaxPrefetchBuffer = 2;

    // Retries for one chunk. A busy service (HTTP 429) gets longer waits, but all waits for a chunk stay under
    // RateLimitWaitBudget: past that the listener has waited too long and the chunk is skipped, with a status.
    private const int MaxAttemptsOnError = 3;
    internal static readonly TimeSpan RateLimitWaitBudget = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan[] RateLimitDelays = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)];
    private static readonly TimeSpan MaxJitter = TimeSpan.FromMilliseconds(500);

    private readonly IUiDispatcher _uiDispatcher;
    private readonly IAudioPlayer _audioPlayer;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly object _stateLock = new();
    private readonly HashSet<string> _tempFiles = new(StringComparer.OrdinalIgnoreCase);

    private CancellationTokenSource? _speakCts;
    private bool _isSpeaking;
    private int _volumePercent = UserSettings.DefaultReadingVolumePercent;

    public int VolumePercent
    {
        get => Volatile.Read(ref _volumePercent);
        set
        {
            int clamped = Math.Clamp(value, UserSettings.MinimumAudioVolumePercent, UserSettings.MaximumAudioVolumePercent);
            Volatile.Write(ref _volumePercent, clamped);
            _audioPlayer.Volume = AudioVolumeMath.PercentToLinear(clamped);
        }
    }

    public abstract NarratorType ProviderType { get; }

    public bool IsSpeaking
    {
        get { lock (_stateLock) return _isSpeaking; }
        private set
        {
            lock (_stateLock) _isSpeaking = value;
            _uiDispatcher.Invoke(() => IsSpeakingChanged?.Invoke(this, value));
        }
    }

    public event EventHandler<string>? StatusChanged;
    public event EventHandler<bool>? IsSpeakingChanged;

    /// <param name="delay">Waits between attempts; tests replace it.</param>
    protected ChunkedNarratorProvider(IUiDispatcher uiDispatcher, IAudioPlayer audioPlayer, Func<TimeSpan, CancellationToken, Task> delay)
    {
        _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));
        _audioPlayer = audioPlayer ?? throw new ArgumentNullException(nameof(audioPlayer));
        _delay = delay ?? throw new ArgumentNullException(nameof(delay));
        _audioPlayer.Volume = AudioVolumeMath.PercentToLinear(_volumePercent);
    }

    /// <summary>What the audio is, as a file extension: the players tell the format by it.</summary>
    protected virtual string AudioExtension => ".mp3";

    /// <summary>Writes the audio of one part of the text to <paramref name="output"/>.</summary>
    protected abstract Task SynthesizeAsync(string text, Stream output, CancellationToken ct);

    public async Task SpeakAsync(string text, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text)) return;

        Stop();

        var chunks = SpeechTextSplitter.Split(text);
        if (chunks.Count == 0) return;

        CancellationTokenSource linkedCts;
        lock (_stateLock)
        {
            _speakCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linkedCts = _speakCts;
        }

        IsSpeaking = true;

        try
        {
            await SpeakChunksPipelineAsync(chunks, linkedCts.Token);
        }
        catch (OperationCanceledException)
        {
            // Not when a newer reading has started: its status is the one shown. A plain Stop has already cleared
            // _speakCts, so that still reports the stop.
            bool newerReading;
            lock (_stateLock) newerReading = _speakCts != null && !ReferenceEquals(_speakCts, linkedCts);
            if (!newerReading) ReportStatus("Playback stopped.");
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[{Provider}] Unhandled error during speech pipeline.", ProviderType);
            ReportStatus($"Error: {ex.Message}");
            throw;
        }
        finally
        {
            // A newer reading may already own the player and the temp files (the Narrator calls Stop and then
            // SpeakAsync while this one is still unwinding): only the reading that is still current cleans up.
            StopCore(onlyIfCurrent: linkedCts);
        }
    }

    private async Task SpeakChunksPipelineAsync(IReadOnlyList<string> chunks, CancellationToken readingToken)
    {
        // INVARIANT: when playback fails, the producer is cancelled too: it may be waiting on a full prefetch buffer that
        // nothing reads any more, and the reading must end (with the player's error) rather than hang.
        using var pipeline = CancellationTokenSource.CreateLinkedTokenSource(readingToken);
        var ct = pipeline.Token;
        var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(MaxPrefetchBuffer)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleWriter = true,
            SingleReader = true
        });

        var total = chunks.Count;
        var skipped = new List<int>();
        Exception? failure = null; // written by the producer, read once it has ended

        var producer = Task.Run(async () =>
        {
            try
            {
                for (int i = 0; i < total; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    ReportStatus($"Preparing chunk {i + 1} of {total}...");

                    string file;
                    try
                    {
                        // Only the first chunk keeps the listener waiting in silence; later ones load while audio plays.
                        file = await SynthesizeChunkAsync(chunks[i], reportWaits: i == 0, ct);
                        RegisterTempFile(file);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        Serilog.Log.Error(ex, "[{Provider}] Failed to synthesize chunk {Index}; skipping.", ProviderType, i + 1);
                        failure = ex;
                        lock (skipped) skipped.Add(i + 1);
                        ReportStatus($"Skipped part {i + 1} of {total}: {FailureReason(ex)}.");
                        if (IsPermanent(ex)) break; // a refused key or an unknown voice fails for every part
                        continue;
                    }

                    await channel.Writer.WriteAsync(file, ct);
                }
            }
            finally
            {
                channel.Writer.TryComplete();
            }
        }, ct);

        var consumer = Task.Run(async () =>
        {
            try
            {
                var played = 0;
                while (await channel.Reader.WaitToReadAsync(ct))
                {
                    while (channel.Reader.TryRead(out var file))
                    {
                        ct.ThrowIfCancellationRequested();
                        played++;

                        ReportStatus($"Playing chunk {played} of {total}...");

                        try
                        {
                            await _audioPlayer.PlayFileAsync(file, ct);
                        }
                        finally
                        {
                            UnregisterTempFile(file);
                            TryDeleteFileWithRetry(file);
                        }
                    }
                }

                await producer;
                // INVARIANT: a reading that says nothing, or breaks off for good, ends with the reason, never silently.
                if (failure != null && (played == 0 || IsPermanent(failure))) ExceptionDispatchInfo.Capture(failure).Throw();
                ReportStatus(FinishedStatus(skipped, total));
            }
            catch
            {
                // Any way playback ends early (an error, or a cancellation the player raised on its own) stops the
                // producer; after a Stop it is already cancelled and this changes nothing.
                pipeline.Cancel();
                throw;
            }
        }, ct);

        try
        {
            await Task.WhenAll(producer, consumer);
        }
        catch when (consumer.IsFaulted && !readingToken.IsCancellationRequested)
        {
            // The producer's cancellation is only the consequence: the reading reports what playback failed with.
            ExceptionDispatchInfo.Capture(consumer.Exception!.GetBaseException()).Throw();
        }
    }

    private async Task<string> SynthesizeChunkAsync(string text, bool reportWaits, CancellationToken ct)
    {
        var waited = TimeSpan.Zero;

        for (int attempt = 1; ; attempt++)
        {
            var tempFilePath = Path.Combine(Path.GetTempPath(), $"wb_tts_{Guid.NewGuid():N}{AudioExtension}");
            ct.ThrowIfCancellationRequested();

            TimeSpan? retryIn = null;
            try
            {
                await using (var file = new FileStream(tempFilePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
                {
                    await SynthesizeAsync(text, file, ct);
                }
                return tempFilePath;
            }
            catch (OperationCanceledException)
            {
                TryDeleteFileWithRetry(tempFilePath);
                throw;
            }
            catch (Exception ex) when ((retryIn = RetryDelay(ex, attempt, waited, Random.Shared.NextDouble())) is not null)
            {
                TryDeleteFileWithRetry(tempFilePath);
                Serilog.Log.Warning(ex, "[{Provider}] Synthesis attempt {Attempt} failed; retrying in {Delay}.", ProviderType, attempt, retryIn.Value);
                if (reportWaits && IsRateLimited(ex))
                    ReportStatus($"Speech service busy, retrying in {Math.Max(1, (int)Math.Round(retryIn.Value.TotalSeconds))} s...");
                await _delay(retryIn.Value, ct);
                waited += retryIn.Value;
            }
            catch
            {
                TryDeleteFileWithRetry(tempFilePath);
                throw;
            }
        }
    }

    /// <summary>
    /// How long to wait before the next attempt, or null to give up. A busy service (429) waits 1, 2 and 4 seconds
    /// plus up to half a second (or what its Retry-After asks), as long as all waits for the chunk stay under
    /// <see cref="RateLimitWaitBudget"/>; other failures wait 1 and 2 seconds; invalid settings and
    /// a permanent refusal are not retried.
    /// </summary>
    internal static TimeSpan? RetryDelay(Exception ex, int attempt, TimeSpan waitedSoFar, double jitter)
    {
        if (ex is ArgumentException || IsPermanent(ex)) return null;

        if (IsRateLimited(ex))
        {
            TimeSpan delay;
            if (((SpeechServiceException)ex).RetryAfter is TimeSpan asked) delay = asked;
            else if (attempt <= RateLimitDelays.Length) delay = RateLimitDelays[attempt - 1] + MaxJitter * Math.Clamp(jitter, 0, 1);
            else return null;

            return waitedSoFar + delay < RateLimitWaitBudget ? delay : null;
        }

        return attempt < MaxAttemptsOnError ? TimeSpan.FromSeconds(attempt) : null;
    }

    private static bool IsRateLimited(Exception ex) => ex is SpeechServiceException { StatusCode: 429 };

    private static bool IsPermanent(Exception ex) => ex is SpeechServiceException { IsPermanent: true };

    private static string FailureReason(Exception ex) => IsRateLimited(ex) ? "speech service busy" : "speech service error";

    internal static string FinishedStatus(List<int> skipped, int total)
    {
        int[] parts;
        lock (skipped) parts = skipped.ToArray();
        if (parts.Length == 0) return "Playback finished.";
        string list = string.Join(", ", parts);
        return parts.Length == 1
            ? $"Playback finished; part {list} of {total} was skipped (speech service unavailable)."
            : $"Playback finished; parts {list} of {total} were skipped (speech service unavailable).";
    }

    /// <summary>Holds the audio; chunks keep synthesizing, and the next one waits in the player until resumed.</summary>
    public void Pause() => _audioPlayer.Pause();

    public void Resume() => _audioPlayer.Resume();

    public void Stop() => StopCore(onlyIfCurrent: null);

    /// <summary>Stops the current reading; with <paramref name="onlyIfCurrent"/>, only when that reading is still the current one.</summary>
    private void StopCore(CancellationTokenSource? onlyIfCurrent)
    {
        lock (_stateLock)
        {
            if (onlyIfCurrent != null && !ReferenceEquals(_speakCts, onlyIfCurrent)) return;

            if (_speakCts != null)
            {
                try
                {
                    _speakCts.Cancel();
                    _speakCts.Dispose();
                }
                catch (ObjectDisposedException) { }
                _speakCts = null;
            }
        }

        _audioPlayer.Stop();
        DeleteAllTempFiles();
        IsSpeaking = false;
    }

    private void RegisterTempFile(string filePath)
    {
        lock (_tempFiles) _tempFiles.Add(filePath);
    }

    private void UnregisterTempFile(string filePath)
    {
        lock (_tempFiles) _tempFiles.Remove(filePath);
    }

    private void DeleteAllTempFiles()
    {
        List<string> filesToDelete;
        lock (_tempFiles)
        {
            filesToDelete = _tempFiles.ToList();
            _tempFiles.Clear();
        }

        foreach (var file in filesToDelete)
        {
            TryDeleteFileWithRetry(file);
        }
    }

    private static void TryDeleteFileWithRetry(string filePath, int retries = 3)
    {
        Task.Run(async () =>
        {
            for (int i = 0; i < retries; i++)
            {
                try
                {
                    if (File.Exists(filePath))
                    {
                        File.Delete(filePath);
                        return;
                    }
                }
                catch (IOException)
                {
                    await Task.Delay(100);
                }
                catch (Exception ex)
                {
                    Serilog.Log.Warning(ex, "[ReadAloud] Failed to delete temp file {File}", filePath);
                    return;
                }
            }
        });
    }

    private void ReportStatus(string status)
    {
        _uiDispatcher.Invoke(() => StatusChanged?.Invoke(this, status));
    }

    public virtual void Dispose() => Stop();
}
