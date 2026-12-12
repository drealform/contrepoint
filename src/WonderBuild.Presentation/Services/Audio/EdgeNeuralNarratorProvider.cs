using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Services.Audio.EdgeReadAloud;

namespace WonderBuild.Presentation.Services.Audio;

public sealed class EdgeNeuralNarratorProvider : IVoiceConfigurableNarratorProvider, IVolumeConfigurableNarratorProvider, IPausableNarratorProvider
{
    public enum VoiceGender
    {
        Female,
        Male
    }

    public sealed class VoiceOption
    {
        public string ShortName { get; }
        public string Description { get; }
        public VoiceGender Gender { get; }
        public string DisplayName => $"{ShortName} — {Description}";

        public VoiceOption(string shortName, string description, VoiceGender gender)
        {
            ShortName = shortName;
            Description = description;
            Gender = gender;
        }

        public override string ToString() => DisplayName;
    }

    public static IReadOnlyList<VoiceOption> MajorVoices { get; } = new List<VoiceOption>
    {
        new("en-US-EmmaMultilingualNeural", "Female / US — Natural, warm, expressive", VoiceGender.Female),
        new("en-US-AvaMultilingualNeural", "Female / US — Crisp, clear, friendly assistant", VoiceGender.Female),
        new("en-US-AriaNeural", "Female / US — Neutral, polished, classic news / reader", VoiceGender.Female),
        new("en-GB-SoniaNeural", "Female / UK — Crisp, polite, formal British", VoiceGender.Female),
        new("en-AU-NatashaNeural", "Female / Australia — Friendly, clear Australian accent", VoiceGender.Female),
        new("en-US-ChristopherNeural", "Male / US — Professional, technical explainer (default)", VoiceGender.Male),
        new("en-US-AndrewMultilingualNeural", "Male / US — Warm, conversational, documentary style", VoiceGender.Male),
        new("en-US-BrianMultilingualNeural", "Male / US — Deep, authoritative, clear diction", VoiceGender.Male),
        new("en-US-GuyNeural", "Male / US — Casual, energetic, everyday narrator", VoiceGender.Male),
        new("en-GB-RyanNeural", "Male / UK — Modern, calm British narration", VoiceGender.Male),
    }.OrderBy(v => v.Gender).ThenBy(v => v.ShortName).ToList();

    private const int DefaultMaxChunkLength = 2000;
    private const int MaxPrefetchBuffer = 2;

    // Retries for one chunk. A busy service (HTTP 429) gets longer waits, but all waits for a chunk stay under
    // RateLimitWaitBudget: past that the listener has waited too long and the chunk is skipped, with a status.
    private const int MaxAttemptsOnError = 3;
    internal static readonly TimeSpan RateLimitWaitBudget = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan[] RateLimitDelays = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)];
    private static readonly TimeSpan MaxJitter = TimeSpan.FromMilliseconds(500);

    private readonly IUiDispatcher _uiDispatcher;
    private readonly IAudioPlayer _audioPlayer;
    private readonly Func<EdgeSpeechRequest, Stream, CancellationToken, Task> _synthesize;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly object _stateLock = new();
    private readonly HashSet<string> _tempFiles = new(StringComparer.OrdinalIgnoreCase);

    private CancellationTokenSource? _speakCts;
    private bool _isSpeaking;
    private int _volumePercent = UserSettings.DefaultReadingVolumePercent;

    public string Voice { get; set; } = "en-US-ChristopherNeural";
    public string Rate { get; set; } = "+0%";
    public string Pitch { get; set; } = "+0Hz";
    public string Volume { get; set; } = "+0%";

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

    public NarratorType ProviderType => NarratorType.EdgeNeural;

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

    public EdgeNeuralNarratorProvider(IUiDispatcher uiDispatcher, IAudioPlayer audioPlayer)
        : this(uiDispatcher, audioPlayer, new EdgeReadAloudClient().SynthesizeAsync, Task.Delay)
    {
    }

    /// <summary>Tests replace the speech service and the waits.</summary>
    internal EdgeNeuralNarratorProvider(
        IUiDispatcher uiDispatcher,
        IAudioPlayer audioPlayer,
        Func<EdgeSpeechRequest, Stream, CancellationToken, Task> synthesize,
        Func<TimeSpan, CancellationToken, Task> delay)
    {
        _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));
        _audioPlayer = audioPlayer ?? throw new ArgumentNullException(nameof(audioPlayer));
        _synthesize = synthesize ?? throw new ArgumentNullException(nameof(synthesize));
        _delay = delay ?? throw new ArgumentNullException(nameof(delay));
        _audioPlayer.Volume = AudioVolumeMath.PercentToLinear(_volumePercent);
    }

    public async Task SpeakAsync(string text, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text)) return;

        Stop();

        var chunks = SplitIntoChunks(text, DefaultMaxChunkLength).ToList();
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
            Serilog.Log.Error(ex, "[EdgeNeural] Unhandled error during speech pipeline.");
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
                        Serilog.Log.Error(ex, "[EdgeNeural] Failed to synthesize chunk {Index}; skipping.", i + 1);
                        lock (skipped) skipped.Add(i + 1);
                        ReportStatus($"Skipped part {i + 1} of {total}: {FailureReason(ex)}.");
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
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(consumer.Exception!.GetBaseException()).Throw();
        }
    }

    private async Task<string> SynthesizeChunkAsync(string text, bool reportWaits, CancellationToken ct)
    {
        var waited = TimeSpan.Zero;

        for (int attempt = 1; ; attempt++)
        {
            var tempFilePath = Path.Combine(Path.GetTempPath(), $"wb_tts_{Guid.NewGuid():N}.mp3");
            ct.ThrowIfCancellationRequested();

            TimeSpan? retryIn = null;
            try
            {
                await using (var file = new FileStream(tempFilePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
                {
                    await _synthesize(new EdgeSpeechRequest(text, Voice, Rate, Pitch, Volume), file, ct);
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
                Serilog.Log.Warning(ex, "[EdgeNeural] Synthesis attempt {Attempt} failed; retrying in {Delay}.", attempt, retryIn.Value);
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
    /// <see cref="RateLimitWaitBudget"/>; other failures wait 1 and 2 seconds; invalid settings are not retried.
    /// </summary>
    internal static TimeSpan? RetryDelay(Exception ex, int attempt, TimeSpan waitedSoFar, double jitter)
    {
        if (ex is ArgumentException) return null;

        if (IsRateLimited(ex))
        {
            TimeSpan delay;
            if (((EdgeReadAloudException)ex).RetryAfter is TimeSpan asked) delay = asked;
            else if (attempt <= RateLimitDelays.Length) delay = RateLimitDelays[attempt - 1] + MaxJitter * Math.Clamp(jitter, 0, 1);
            else return null;

            return waitedSoFar + delay < RateLimitWaitBudget ? delay : null;
        }

        return attempt < MaxAttemptsOnError ? TimeSpan.FromSeconds(attempt) : null;
    }

    private static bool IsRateLimited(Exception ex) => ex is EdgeReadAloudException { StatusCode: 429 };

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
                    Serilog.Log.Warning(ex, "[EdgeNeural] Failed to delete temp file {File}", filePath);
                    return;
                }
            }
        });
    }

    private void ReportStatus(string status)
    {
        _uiDispatcher.Invoke(() => StatusChanged?.Invoke(this, status));
    }

    public static IEnumerable<string> SplitIntoChunks(string text, int maxChunkLength = DefaultMaxChunkLength)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            yield break;
        }

        var paragraphs = text.Split(new[] { "\r\n\r\n", "\n\n", "\r\r" }, StringSplitOptions.RemoveEmptyEntries);

        // Short paragraphs are batched into one chunk up to the length limit so
        // playback does not open a new file (and pause) after every single line.
        var batch = new StringBuilder();
        foreach (var paragraph in paragraphs)
        {
            var trimmed = paragraph.Trim();
            if (string.IsNullOrWhiteSpace(trimmed)) continue;

            if (trimmed.Length <= maxChunkLength)
            {
                if (batch.Length > 0 && batch.Length + trimmed.Length + 2 > maxChunkLength)
                {
                    yield return batch.ToString();
                    batch.Clear();
                }
                if (batch.Length > 0) batch.Append("\n\n");
                batch.Append(trimmed);
                continue;
            }

            if (batch.Length > 0)
            {
                yield return batch.ToString();
                batch.Clear();
            }

            foreach (var chunk in SplitParagraph(trimmed, maxChunkLength))
            {
                yield return chunk;
            }
        }

        if (batch.Length > 0)
        {
            yield return batch.ToString();
        }
    }

    private static IEnumerable<string> SplitParagraph(string paragraph, int maxChunkLength)
    {
        var sentences = SplitSentences(paragraph);
        var currentChunk = new StringBuilder();

        foreach (var sentence in sentences)
        {
            if (sentence.Length > maxChunkLength)
            {
                if (currentChunk.Length > 0)
                {
                    yield return currentChunk.ToString().Trim();
                    currentChunk.Clear();
                }

                foreach (var piece in SplitByWords(sentence, maxChunkLength))
                {
                    yield return piece;
                }
                continue;
            }

            if (currentChunk.Length > 0 && currentChunk.Length + sentence.Length + 1 > maxChunkLength)
            {
                yield return currentChunk.ToString().Trim();
                currentChunk.Clear();
            }

            currentChunk.Append(sentence).Append(' ');
        }

        if (currentChunk.Length > 0)
        {
            yield return currentChunk.ToString().Trim();
        }
    }

    private static List<string> SplitSentences(string text)
    {
        var sentences = new List<string>();
        var current = new StringBuilder();

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            current.Append(c);

            if (c is '.' or '?' or '!')
            {
                int peek = i + 1;
                while (peek < text.Length && text[peek] is '"' or '\'' or ')' or ']')
                {
                    current.Append(text[peek]);
                    i = peek;
                    peek++;
                }

                if (peek >= text.Length || char.IsWhiteSpace(text[peek]))
                {
                    sentences.Add(current.ToString().Trim());
                    current.Clear();
                }
            }
        }

        if (current.Length > 0)
        {
            var remaining = current.ToString().Trim();
            if (!string.IsNullOrEmpty(remaining))
                sentences.Add(remaining);
        }

        return sentences;
    }

    private static IEnumerable<string> SplitByWords(string longText, int maxChunkLength)
    {
        var words = longText.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var chunk = new StringBuilder();

        foreach (var word in words)
        {
            if (chunk.Length > 0 && chunk.Length + word.Length + 1 > maxChunkLength)
            {
                yield return chunk.ToString().Trim();
                chunk.Clear();
            }

            chunk.Append(word).Append(' ');
        }

        if (chunk.Length > 0)
        {
            yield return chunk.ToString().Trim();
        }
    }

    public void Dispose() => Stop();
}
