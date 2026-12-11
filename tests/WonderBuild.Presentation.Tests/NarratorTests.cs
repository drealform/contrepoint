using WonderBuild.Core.Audio;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Presentation.Tests;

public class NarratorTests
{
    [Fact]
    public async Task Reading_PausesResumesAndEnds()
    {
        await WithNarratorAsync(async (narrator, voice) =>
        {
            int changes = 0;
            narrator.StateChanged += () => changes++;

            var reading = narrator.SpeakAsync("hello");
            Assert.True(narrator.IsReading);
            Assert.True(narrator.CanPause);

            narrator.Pause();
            Assert.True(narrator.IsPaused);
            Assert.True(voice.IsPaused);

            narrator.Resume();
            Assert.False(narrator.IsPaused);
            Assert.False(voice.IsPaused);

            voice.Finish();
            await reading;
            Assert.False(narrator.IsReading);
            Assert.Equal(4, changes); // started, paused, resumed, ended
        });
    }

    [Fact]
    public async Task Stop_EndsReadingAndClearsPause()
    {
        await WithNarratorAsync(async (narrator, voice) =>
        {
            var reading = narrator.SpeakAsync("hello");
            narrator.Pause();

            narrator.Stop();
            await reading;

            Assert.False(narrator.IsReading);
            Assert.False(narrator.IsPaused);
            Assert.True(voice.StopCalls > 0);
        });
    }

    [Fact]
    public async Task NewReading_IsNotEndedByTheOneItReplaced()
    {
        await WithNarratorAsync(async (narrator, voice) =>
        {
            var first = narrator.SpeakAsync("first");
            var second = narrator.SpeakAsync("second");
            await first;

            Assert.True(narrator.IsReading);

            voice.Finish();
            await second;
            Assert.False(narrator.IsReading);
        });
    }

    [Fact]
    public void UpdateFromSettings_PropagatesVoiceToConfigurableProvider()
    {
        var manager = TestSettings.NewManager();
        var fakeProvider = new FakeConfigurableVoiceNarratorProvider();
        var narrator = new Narrator(manager);
        narrator.RegisterProvider(fakeProvider);

        var settings = manager.Current;
        string originalVoice = settings.EdgeNarratorVoice;
        try
        {
            settings.EdgeNarratorVoice = "en-US-AvaMultilingualNeural";
            narrator.UpdateFromSettings();

            Assert.Equal("en-US-AvaMultilingualNeural", fakeProvider.Voice);
        }
        finally
        {
            settings.EdgeNarratorVoice = originalVoice;
        }
    }

    [Fact]
    public async Task Fallback_NeverPicksEdgeNeural_WhenTheChosenNarratorIsMissing()
    {
        var manager = TestSettings.NewManager();
        var settings = manager.Current;
        var previous = settings.SelectedNarrator;
        settings.SelectedNarrator = NarratorType.WindowsOffline;
        try
        {
            var edge = new SpeechRecordingEdgeProvider();
            using var narrator = new Narrator(manager);
            narrator.RegisterProvider(edge);

            await narrator.SpeakAsync("hello");
            Assert.Equal(0, edge.SpeakCalls);

            settings.SelectedNarrator = NarratorType.EdgeNeural;
            narrator.UpdateFromSettings();
            await narrator.SpeakAsync("hello");
            Assert.Equal(1, edge.SpeakCalls);
        }
        finally
        {
            settings.SelectedNarrator = previous;
        }
    }

    [Fact]
    public void ReRegisteringTheSameProvider_DoesNotDisposeIt()
    {
        var manager = TestSettings.NewManager();
        var registered = new FakeConfigurableVoiceNarratorProvider();
        var narrator = new Narrator(manager);

        narrator.RegisterProvider(registered);
        narrator.RegisterProvider(registered);
        narrator.Dispose();

        Assert.Equal(0, registered.DisposeCount);
    }

    [Fact]
    public void UpdateFromSettings_PropagatesClampedReadingVolumeToConfigurableProvider()
    {
        var manager = TestSettings.NewManager();
        var fakeProvider = new FakeConfigurableVoiceNarratorProvider();
        using var narrator = new Narrator(manager);
        narrator.RegisterProvider(fakeProvider);

        var settings = manager.Current;
        int originalVolume = settings.ReadingVolumePercent;
        try
        {
            settings.ReadingVolumePercent = 42;
            narrator.UpdateFromSettings();
            Assert.Equal(42, fakeProvider.VolumePercent);

            settings.ReadingVolumePercent = 150;
            narrator.UpdateFromSettings();
            Assert.Equal(100, fakeProvider.VolumePercent);
        }
        finally
        {
            settings.ReadingVolumePercent = originalVolume;
        }
    }

    private static async Task WithNarratorAsync(Func<Narrator, FakePausableVoice, Task> test)
    {
        var manager = TestSettings.NewManager();
        var settings = manager.Current;
        var previous = settings.SelectedNarrator;
        settings.SelectedNarrator = NarratorType.WindowsOffline;
        var voice = new FakePausableVoice();
        using var narrator = new Narrator(manager);
        try
        {
            narrator.RegisterProvider(voice);
            await test(narrator, voice);
        }
        finally
        {
            settings.SelectedNarrator = previous;
        }
    }

    private sealed class FakePausableVoice : IPausableNarratorProvider
    {
        private TaskCompletionSource? _current;

        public NarratorType ProviderType => NarratorType.WindowsOffline;
        public bool IsSpeaking => _current != null;
        public bool IsPaused { get; private set; }
        public int StopCalls { get; private set; }

        public Task SpeakAsync(string text, CancellationToken ct = default)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _current = tcs;
            ct.Register(() => tcs.TrySetCanceled(ct));
            return tcs.Task;
        }

        public void Finish() => _current?.TrySetResult();
        public void Pause() => IsPaused = true;
        public void Resume() => IsPaused = false;

        public void Stop()
        {
            StopCalls++;
            IsPaused = false;
        }

        public void Dispose() { }
    }

    private sealed class SpeechRecordingEdgeProvider : INarratorVoiceProvider
    {
        public NarratorType ProviderType => NarratorType.EdgeNeural;
        public bool IsSpeaking => false;
        public int SpeakCalls { get; private set; }

        public Task SpeakAsync(string text, CancellationToken ct = default)
        {
            SpeakCalls++;
            return Task.CompletedTask;
        }

        public void Stop() { }
        public void Dispose() { }
    }

    private sealed class FakeConfigurableVoiceNarratorProvider : IVoiceConfigurableNarratorProvider, IVolumeConfigurableNarratorProvider
    {
        public NarratorType ProviderType => NarratorType.EdgeNeural;
        public bool IsSpeaking => false;
        public string Voice { get; set; } = string.Empty;
        public int VolumePercent { get; set; } = 100;
        public int DisposeCount { get; private set; }

        public Task SpeakAsync(string text, CancellationToken ct = default) => Task.CompletedTask;
        public void Stop() { }
        public void Dispose() => DisposeCount++;
    }
}
