using System.IO;
using System.Security.Cryptography;
using System.Text;
using Serilog;
using Whisper.net;
using Whisper.net.Ggml;

namespace WonderBuild.Core.Audio;

public sealed class WhisperDictation
{
    private const string ModelFileName = "ggml-base.bin";
    private const long ModelSize = 147_951_465;
    private const string ModelSha256 = "60ED5BC3DD14EEA856493D334349B405782DDCAF0028D4B5DF4088345FBA2EFE";
    private const string EnglishLanguage = "en";
    private const int LanguageProbeSeconds = 30;
    private const float EnglishLanguageWeight = 2f;
    private const string TechnicalVocabularyPrompt =
        "C#, TypeScript, WPF, XAML, Godot, .NET, ViewModel, async, refactor.";

    private static readonly string[] EnglishLanguageCandidate = [EnglishLanguage];
    private readonly string _modelPath;
    private readonly object _stampLock = new();
    private (long Length, DateTime LastWriteUtc)? _verifiedModelStamp;

    public WhisperDictation()
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Contrepoint", "Models", "Whisper"))
    {
    }

    public WhisperDictation(string modelDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelDirectory);
        _modelPath = Path.Combine(Path.GetFullPath(modelDirectory), ModelFileName);
    }

    public async Task<bool> IsModelReadyAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var info = new FileInfo(_modelPath);
        if (!info.Exists || info.Length != ModelSize)
        {
            ClearVerifiedStamp();
            return false;
        }

        var stamp = (info.Length, info.LastWriteTimeUtc);
        if (HasVerifiedStamp(stamp))
        {
            return true;
        }

        if (!await IsValidModelAsync(_modelPath, cancellationToken).ConfigureAwait(false))
        {
            ClearVerifiedStamp();
            return false;
        }

        SetVerifiedStamp(stamp);
        return true;
    }

    public async Task DownloadModelAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(_modelPath)!);
        string pendingPath = $"{_modelPath}.{Guid.NewGuid():N}.download";
        try
        {
            await DownloadAsync(pendingPath, cancellationToken).ConfigureAwait(false);
            if (!await IsValidModelAsync(pendingPath, cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidDataException("The downloaded Whisper Base model failed its checksum.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(pendingPath, _modelPath, overwrite: true);
            var info = new FileInfo(_modelPath);
            if (info.Exists && info.Length == ModelSize)
            {
                SetVerifiedStamp((info.Length, info.LastWriteTimeUtc));
            }
        }
        finally
        {
            DeletePendingDownload(pendingPath);
        }
    }

    public Task<string> TranscribeAsync(ReadOnlyMemory<float> samples, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (samples.Length < MicrophoneRecordingBuffer.SampleRate / 10 || !HasSignal(samples.Span))
            {
                return string.Empty;
            }

            WhisperFactory factory;
            try
            {
                factory = WhisperFactory.FromPath(_modelPath);
            }
            catch
            {
                ClearVerifiedStamp();
                throw;
            }

            using (factory)
            {
                await using var processor = factory.CreateBuilder()
                    .WithLanguage(EnglishLanguage)
                    .WithPrompt(TechnicalVocabularyPrompt)
                    .Build();
                var probe = samples[..Math.Min(samples.Length, LanguageProbeSeconds * MicrophoneRecordingBuffer.SampleRate)];
                string language = SelectLanguage(processor, probe.Span, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (language != EnglishLanguage)
                {
                    processor.ChangeLanguage(language);
                }

                var transcript = new StringBuilder();
                await foreach (var segment in processor.ProcessAsync(samples, cancellationToken).ConfigureAwait(false))
                {
                    transcript.Append(segment.Text);
                }

                return transcript.ToString().Trim();
            }
        }, cancellationToken);

    private bool HasVerifiedStamp((long Length, DateTime LastWriteUtc) stamp)
    {
        lock (_stampLock)
        {
            return _verifiedModelStamp == stamp;
        }
    }

    private void SetVerifiedStamp((long Length, DateTime LastWriteUtc) stamp)
    {
        lock (_stampLock)
        {
            _verifiedModelStamp = stamp;
        }
    }

    private void ClearVerifiedStamp()
    {
        lock (_stampLock)
        {
            _verifiedModelStamp = null;
        }
    }

    private static string SelectLanguage(
        WhisperProcessor processor, ReadOnlySpan<float> samples, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (detectedLanguage, detectedProbability) = processor.DetectLanguageWithProbability(
            samples, ReadOnlySpan<string>.Empty);
        if (detectedLanguage == null)
        {
            Log.Debug("Whisper returned no language for dictation. Using English.");
            return EnglishLanguage;
        }

        // Skip the second probe when the remaining probability cannot make English win.
        if (detectedLanguage == EnglishLanguage ||
            detectedProbability > EnglishLanguageWeight / (1f + EnglishLanguageWeight))
        {
            return detectedLanguage;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var (_, englishProbability) = processor.DetectLanguageWithProbability(samples, EnglishLanguageCandidate);
        if (englishProbability * EnglishLanguageWeight < detectedProbability)
        {
            return detectedLanguage;
        }

        Log.Debug("Preferring English for ambiguous dictation language detection.");
        return EnglishLanguage;
    }

    private static async Task DownloadAsync(string path, CancellationToken cancellationToken)
    {
        await using var source = await WhisperGgmlDownloader.Default
            .GetGgmlModelAsync(GgmlType.Base, cancellationToken: cancellationToken).ConfigureAwait(false);
        await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            bufferSize: 81920, useAsync: true);
        await source.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<bool> IsValidModelAsync(string path, CancellationToken cancellationToken)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            bufferSize: 81920, useAsync: true);
        if (file.Length != ModelSize)
        {
            return false;
        }

        var hash = await SHA256.HashDataAsync(file, cancellationToken).ConfigureAwait(false);
        return string.Equals(Convert.ToHexString(hash), ModelSha256, StringComparison.OrdinalIgnoreCase);
    }

    private static void DeletePendingDownload(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log.Warning(error, "Could not remove the unfinished Whisper model download {Path}", path);
        }
    }

    private static bool HasSignal(ReadOnlySpan<float> samples)
    {
        foreach (float sample in samples)
        {
            if (sample != 0f)
            {
                return true;
            }
        }

        return false;
    }
}
