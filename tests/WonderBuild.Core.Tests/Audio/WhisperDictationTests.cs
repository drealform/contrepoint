using WonderBuild.Core.Audio;

namespace WonderBuild.Core.Tests.Audio;

public sealed class WhisperDictationTests : IDisposable
{
    private readonly string _tempDir;

    public WhisperDictationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"wb-whisper-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task IsModelReadyAsync_MissingFile_ReturnsFalse()
    {
        var whisper = new WhisperDictation(_tempDir);

        Assert.False(await whisper.IsModelReadyAsync(CancellationToken.None));
    }

    [Fact]
    public async Task IsModelReadyAsync_WrongSizeFile_ReturnsFalse()
    {
        File.WriteAllBytes(Path.Combine(_tempDir, "ggml-base.bin"), [1, 2, 3]);
        var whisper = new WhisperDictation(_tempDir);

        Assert.False(await whisper.IsModelReadyAsync(CancellationToken.None));
    }

    [Fact]
    public async Task TranscribeAsync_TooShortOrAllZeroSamples_ReturnsEmptyWithoutModel()
    {
        var whisper = new WhisperDictation(_tempDir);
        var tooShort = new float[(MicrophoneRecordingBuffer.SampleRate / 10) - 1];
        Array.Fill(tooShort, 0.25f);
        var silent = new float[MicrophoneRecordingBuffer.SampleRate];

        Assert.Equal(string.Empty, await whisper.TranscribeAsync(tooShort, CancellationToken.None));
        Assert.Equal(string.Empty, await whisper.TranscribeAsync(silent, CancellationToken.None));
    }
}
