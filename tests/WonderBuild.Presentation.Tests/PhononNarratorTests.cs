using WonderBuild.Core.Audio;
using WonderBuild.Core.Audio.Phonon;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Services.Audio;
using WonderBuild.Presentation.ViewModels.Settings;

namespace WonderBuild.Presentation.Tests;

public sealed class PhononNarratorTests
{
    [Fact]
    public async Task TheButton_Installs_ShowsHowFarItIs_AndThenRemoves()
    {
        var goOn = new TaskCompletionSource();
        var phonon = new FakePhononVoice { Install = async (progress, _) => { progress!.Report(34_000_000); await goOn.Task; } };
        var install = new PhononInstall(phonon, new ImmediateUiDispatcher());
        Assert.Equal(("Install Phonon (75 MB)", "Not installed."), (install.ButtonText, install.Status));

        var reached = new TaskCompletionSource();
        install.Changed += () => { if (install.Status == "Downloading: 34 of 75 MB") reached.TrySetResult(); };
        var press = install.PressAsync();
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal("Cancel", install.ButtonText);

        goOn.SetResult();
        await press;
        Assert.Equal(("Remove", "Installed."), (install.ButtonText, install.Status));

        await install.PressAsync();
        Assert.False(phonon.IsInstalled);
    }

    [Fact]
    public async Task PressedAgain_ItCancels()
    {
        var phonon = new FakePhononVoice { Install = (_, ct) => Task.Delay(Timeout.Infinite, ct) };
        var install = new PhononInstall(phonon, new ImmediateUiDispatcher());

        var press = install.PressAsync();
        await install.PressAsync();
        await press.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal("Not installed.", install.Status);
        Assert.False(install.IsInstalling);
    }

    [Fact]
    public async Task AFailedInstall_SaysWhy_AndCanBeTriedAgain()
    {
        var install = new PhononInstall(new FakePhononVoice { Install = (_, _) => throw new PhononException("Blocked.") }, new ImmediateUiDispatcher());

        await install.PressAsync();

        Assert.Equal(("Install Phonon (75 MB)", "Blocked."), (install.ButtonText, install.Status));
    }

    [Fact]
    public async Task Settings_ShowTheButtonAndTheVoice_OnlyWhilePhononIsChosen()
    {
        var phonon = new FakePhononVoice();
        var section = new AudioSettingsSectionViewModel(phonon: new PhononInstall(phonon, new ImmediateUiDispatcher()));
        var button = section.PropertyItems.OfType<ActionSettingPropertyViewModel>().Single();
        var voice = section.PropertyItems.Single(item => item.PropertyName == nameof(AudioSettingsSectionViewModel.PhononVoiceName));
        Assert.False(button.IsVisible || voice.IsVisible);

        section.SelectedNarrator = NarratorType.Phonon;
        Assert.True(button.IsVisible && voice.IsVisible);

        var texts = new List<string>();
        button.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(button.ButtonText)) texts.Add(button.ButtonText); };
        var installed = new TaskCompletionSource();
        button.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(button.Note) && button.Note == "Installed.") installed.TrySetResult(); };
        button.PressCommand.Execute(null);
        await installed.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal("Cancel", texts[0]);
        Assert.Equal("Remove", button.ButtonText);
    }

    [Fact]
    public void TheVoice_IsSavedByItsName()
    {
        var section = new AudioSettingsSectionViewModel();
        var settings = new UserSettings { PhononVoice = "Imogen" };
        section.LoadFrom(settings);
        Assert.Equal("Imogen (UK, female)", section.PhononVoiceName);

        section.PhononVoiceName = "Hugh (UK, male)";
        section.SaveTo(settings);
        Assert.Equal("Hugh", settings.PhononVoice);

        section.LoadFrom(new UserSettings { PhononVoice = "Nobody" });
        Assert.StartsWith(PhononFiles.DefaultVoice, section.PhononVoiceName);
    }

    [Fact]
    public async Task Remove_PressedTwice_DownloadsNothing()
    {
        using var half = new ManualResetEventSlim();
        using var goOn = new ManualResetEventSlim();
        var phonon = new FakePhononVoice { IsInstalled = true, Removing = () => { half.Set(); goOn.Wait(TimeSpan.FromSeconds(30)); } };
        var install = new PhononInstall(phonon, new ImmediateUiDispatcher());

        var first = install.PressAsync();
        Assert.True(half.Wait(TimeSpan.FromSeconds(30)));
        await install.PressAsync(); // some files are gone already, so it no longer counts as installed
        goOn.Set();
        await first;

        Assert.Equal(0, phonon.Installs);
        Assert.False(phonon.IsInstalled);
    }

    [Fact]
    public async Task ItReads_WithTheChosenVoice_AsWav()
    {
        var spoken = new List<(string Text, string Voice)>();
        var phonon = new FakePhononVoice { IsInstalled = true, Speak = (text, voice, output) => { spoken.Add((text, voice)); output.WriteByte(1); return Task.CompletedTask; } };
        var settings = TestSettings.NewManager();
        settings.Current.PhononVoice = "Imogen";
        var player = new Player();
        using var narrator = new PhononNarratorProvider(new ImmediateUiDispatcher(), player, phonon, settings);
        Assert.Null(narrator.NotReadyReason);

        await narrator.SpeakAsync("Open flow.py.");

        Assert.Equal([("Open flow dot P-Y.", "Imogen")], spoken);
        Assert.Equal(".wav", Path.GetExtension(Assert.Single(player.Files)));
    }

    [Fact]
    public async Task AFailure_EndsTheReading_WithTheReason()
    {
        var phonon = new FakePhononVoice { IsInstalled = true, Speak = (_, _, _) => throw new PhononException("Blocked.") };
        using var narrator = new PhononNarratorProvider(new ImmediateUiDispatcher(), new Player(), phonon, TestSettings.NewManager());

        var error = await Assert.ThrowsAsync<SpeechServiceException>(() => narrator.SpeakAsync("Hello."));

        Assert.Equal("Blocked.", error.Message);
    }

    [Fact]
    public void NotInstalled_ItIsNotReady()
    {
        using var narrator = new PhononNarratorProvider(new ImmediateUiDispatcher(), new Player(), new FakePhononVoice(), TestSettings.NewManager());

        Assert.Equal("Phonon is not installed.", narrator.NotReadyReason);
    }

    private sealed class Player : IAudioPlayer
    {
        public List<string> Files { get; } = [];
        public bool IsPlaying => false;
        public double Volume { get; set; }

        public Task PlayFileAsync(string filePath, CancellationToken ct = default)
        {
            Files.Add(filePath);
            return Task.CompletedTask;
        }

        public void Pause() { }
        public void Resume() { }
        public void Stop() { }
        public void Dispose() { }
    }
}
