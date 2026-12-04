using System.ComponentModel;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests.Services;

public sealed class PromptDictationTests : IDisposable
{
    private readonly string _tempDir;

    public PromptDictationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"wb-dictation-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData("", 0, "hello", "hello")]
    [InlineData("world", 0, "hello", "hello ")]
    [InlineData(" world", 0, "hello", "hello")]
    [InlineData("hello", 5, "world", " world")]
    [InlineData("hello ", 6, "world", "world")]
    [InlineData("ab", 1, "x", " x ")]
    [InlineData("a b", 2, "x", "x ")]
    public void FormatInsertion_AddsBoundarySpacesOnlyWhenAdjacentCharactersAreNotWhitespace(
        string text, int caret, string transcript, string expected)
    {
        Assert.Equal(expected, PromptDictation.FormatInsertion(text, caret, transcript));
    }

    [Theory]
    [InlineData("abc", -1)]
    [InlineData("abc", 4)]
    public void FormatInsertion_InvalidCaret_ThrowsArgumentOutOfRange(string text, int caret)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PromptDictation.FormatInsertion(text, caret, "x"));
    }

    [Theory]
    [InlineData(nameof(MainWindowViewModel.IsGenerating), true)]
    [InlineData(nameof(MainWindowViewModel.IsFocusModeActive), true)]
    [InlineData(nameof(MainWindowViewModel.IsArmed), true)]
    [InlineData(nameof(SessionHistoryViewModel.IsRenamingSession), true)]
    [InlineData(nameof(SessionHistoryViewModel.SelectedSession), true)]
    [InlineData(nameof(SessionHistoryViewModel.SelectedTaskTab), true)]
    [InlineData("UnrelatedProperty", false)]
    public void HasPromptContextChanged_MatchesPromptLockProperties(string propertyName, bool expected)
    {
        Assert.Equal(expected, PromptDictation.HasPromptContextChanged(new PropertyChangedEventArgs(propertyName)));
    }

    [Fact]
    public async Task RunAsync_WhenModelMissingAndUserDeclinesDownload_ReturnsNullWithoutRecording()
    {
        var whisper = new WhisperDictation(_tempDir);
        var recorder = new SpyRecorder();
        var confirmation = new StubConfirmation(choice: 1);
        var dictation = new PromptDictation(whisper, recorder, confirmation);
        var statuses = new List<string>();

        string? result = await dictation.RunAsync(() => true, statuses.Add, CancellationToken.None);

        Assert.Null(result);
        Assert.False(recorder.Called);
        Assert.Equal(1, confirmation.CallCount);
        Assert.False(dictation.CanStop);
    }

    [Fact]
    public async Task RunAsync_CalledTwiceOnSameInstance_ThrowsInvalidOperationException()
    {
        var whisper = new WhisperDictation(_tempDir);
        var dictation = new PromptDictation(whisper, new SpyRecorder(), new StubConfirmation(choice: 1));

        await dictation.RunAsync(() => true, _ => { }, CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => dictation.RunAsync(() => true, _ => { }, CancellationToken.None));
    }

    [Fact]
    public void Stop_WhenNotRecording_DoesNotThrow()
    {
        var whisper = new WhisperDictation(_tempDir);
        var dictation = new PromptDictation(whisper, new SpyRecorder(), new StubConfirmation(choice: 1));

        dictation.Stop();

        Assert.False(dictation.CanStop);
    }

    [Fact]
    public async Task RecordAsync_PlaysStartCueBeforeRecordingAndEndCueAfter()
    {
        var events = new List<string>();
        var recorder = new LoggingRecorder(events, cancel: null);
        var dictation = new PromptDictation(
            new WhisperDictation(_tempDir), recorder, new StubConfirmation(choice: 1), new SpyCueSounds(events));

        await dictation.RecordAsync(_ => { }, CancellationToken.None);

        Assert.Equal(["cue:DictationStart", "record", "cue:DictationEnd"], events);
    }

    [Fact]
    public async Task RecordAsync_WhenCancelledWhileRecording_PlaysNoEndCue()
    {
        var events = new List<string>();
        using var cancellation = new CancellationTokenSource();
        var recorder = new LoggingRecorder(events, cancel: cancellation);
        var dictation = new PromptDictation(
            new WhisperDictation(_tempDir), recorder, new StubConfirmation(choice: 1), new SpyCueSounds(events));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => dictation.RecordAsync(_ => { }, cancellation.Token));

        Assert.Equal(["cue:DictationStart", "record"], events);
    }

    [Fact]
    public async Task RecordAsync_WhenSoundsAreOff_PlaysNoCues()
    {
        var settings = UserSettingsManager.Instance.Current;
        bool original = settings.UseSounds;
        settings.UseSounds = false;
        try
        {
            var events = new List<string>();
            var dictation = new PromptDictation(
                new WhisperDictation(_tempDir), new LoggingRecorder(events, cancel: null), new StubConfirmation(choice: 1),
                new SpyCueSounds(events));

            await dictation.RecordAsync(_ => { }, CancellationToken.None);

            Assert.Equal(["record"], events);
        }
        finally
        {
            settings.UseSounds = original;
        }
    }

    [Fact]
    public async Task RecordAsync_WaitsForStartCueToFinishBeforeRecordingAndReportingListening()
    {
        var settings = UserSettingsManager.Instance.Current;
        bool original = settings.UseSounds;
        settings.UseSounds = true;
        try
        {
            var events = new List<string>();
            var cueSounds = new GatingCueSounds(events);
            var recorder = new LoggingRecorder(events, cancel: null);
            var dictation = new PromptDictation(
                new WhisperDictation(_tempDir), recorder, new StubConfirmation(choice: 1), cueSounds);

            var recordTask = dictation.RecordAsync(status => events.Add($"status:{status}"), CancellationToken.None);

            Assert.False(recordTask.IsCompleted);
            Assert.False(dictation.CanStop);
            Assert.Equal(["cue-start:DictationStart"], events);

            cueSounds.Release();
            await recordTask;

            Assert.Equal(
                ["cue-start:DictationStart", "cue-end:DictationStart", "status:Listening…", "record", "cue:DictationEnd"],
                events);
        }
        finally
        {
            settings.UseSounds = original;
        }
    }

    [Fact]
    public async Task RecordAsync_WhenCancelledDuringStartCue_DoesNotRecordOrPlayEndCue()
    {
        var settings = UserSettingsManager.Instance.Current;
        bool original = settings.UseSounds;
        settings.UseSounds = true;
        try
        {
            var events = new List<string>();
            using var cancellation = new CancellationTokenSource();
            var cueSounds = new GatingCueSounds(events);
            var recorder = new LoggingRecorder(events, cancel: null);
            var dictation = new PromptDictation(
                new WhisperDictation(_tempDir), recorder, new StubConfirmation(choice: 1), cueSounds);

            var recordTask = dictation.RecordAsync(status => events.Add($"status:{status}"), cancellation.Token);
            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => recordTask);
            Assert.False(dictation.CanStop);
            Assert.Equal(["cue-start:DictationStart"], events);
        }
        finally
        {
            settings.UseSounds = original;
        }
    }

    private sealed class LoggingRecorder(List<string> events, CancellationTokenSource? cancel) : IMicrophoneRecorder
    {
        public Task<ReadOnlyMemory<float>> RecordAsync(Task finish, CancellationToken cancellationToken)
        {
            events.Add("record");
            cancel?.Cancel();
            return Task.FromResult(ReadOnlyMemory<float>.Empty);
        }
    }

    private sealed class SpyCueSounds(List<string> events) : ICueSoundPlayer
    {
        public void Play(CueSound cue) => events.Add($"cue:{cue}");

        public Task PlayAsync(CueSound cue, CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromCanceled(cancellationToken);
            }

            Play(cue);
            return Task.CompletedTask;
        }
    }

    private sealed class GatingCueSounds(List<string> events) : ICueSoundPlayer
    {
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Play(CueSound cue) => events.Add($"cue:{cue}");

        public async Task PlayAsync(CueSound cue, CancellationToken cancellationToken = default)
        {
            events.Add($"cue-start:{cue}");
            using var registration = cancellationToken.Register(() => _gate.TrySetCanceled(cancellationToken));
            await _gate.Task;
            events.Add($"cue-end:{cue}");
        }

        public void Release() => _gate.TrySetResult();
    }

    private sealed class SpyRecorder : IMicrophoneRecorder
    {
        public bool Called { get; private set; }

        public Task<ReadOnlyMemory<float>> RecordAsync(Task finish, CancellationToken cancellationToken)
        {
            Called = true;
            return Task.FromResult(ReadOnlyMemory<float>.Empty);
        }
    }

    private sealed class StubConfirmation(int choice) : IUserConfirmationService
    {
        public int CallCount { get; private set; }

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) =>
            Task.FromResult(choice == 0);

        public Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> choices, CancellationToken ct = default)
        {
            CallCount++;
            return Task.FromResult(choice);
        }
    }
}
