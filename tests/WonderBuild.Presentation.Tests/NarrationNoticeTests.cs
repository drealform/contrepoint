using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.Services.Audio;
using WonderBuild.Presentation.ViewModels;

namespace WonderBuild.Presentation.Tests;

/// <summary>Read without a voice (the default, or the Windows voices in the Godot app, which does not have them) says why.</summary>
public class NarrationNoticeTests
{
    [Theory]
    [InlineData(NarratorType.WindowsOffline, "No narrator is chosen")] // not registered here, as in the Godot app
    [InlineData(NarratorType.LlmAudioApi, "No narrator is chosen")] // not registered here either
    [InlineData(NarratorType.Disabled, "turned off")]
    public async Task ReadWithoutAVoice_ShowsWhyAndDoesNotStartReading(NarratorType selected, string expected)
    {
        var dialogs = new ScriptedDialogs("Close");
        using var narrator = NewNarrator(selected);
        using var notice = NewNotice(narrator, dialogs, new FakePhononVoice());
        int settingsRequests = 0;
        notice.AudioTabRequested += () => settingsRequests++;

        await narrator.SpeakAsync("hello");

        var (title, message) = Assert.Single(dialogs.Shown);
        Assert.Equal("Voice is not configured", title);
        Assert.Contains(expected, message);
        Assert.Contains("Phonon", message);
        Assert.False(narrator.IsReading);
        Assert.Equal(0, settingsRequests); // closed, not "Open Settings"
    }

    [Fact]
    public async Task InstallPhonon_PicksIt_InstallsIt_AndShowsSettings()
    {
        var phonon = new FakePhononVoice();
        var dialogs = new ScriptedDialogs("Install Phonon");
        var settings = TestSettings.NewManager();
        using var narrator = new Narrator(settings);
        using var notice = new NarrationNotice(narrator, dialogs, new ImmediateUiDispatcher(), new PhononInstall(phonon, new ImmediateUiDispatcher()), settings);
        var settingsShown = new TaskCompletionSource();
        notice.AudioTabRequested += settingsShown.SetResult;

        await narrator.SpeakAsync("hello");
        await settingsShown.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await phonon.Installed.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(NarratorType.Phonon, settings.Current.SelectedNarrator);
        Assert.Contains("GitHub and Hugging Face", dialogs.Shown[0].Message);
    }

    [Fact]
    public async Task AnInstalledPhonon_IsOffered_WithoutADownload()
    {
        var phonon = new FakePhononVoice { IsInstalled = true };
        var dialogs = new ScriptedDialogs("Use Phonon");
        var settings = TestSettings.NewManager();
        using var narrator = new Narrator(settings);
        using var notice = new NarrationNotice(narrator, dialogs, new ImmediateUiDispatcher(), new PhononInstall(phonon, new ImmediateUiDispatcher()), settings);

        var picked = new TaskCompletionSource();
        settings.SettingsChanged += saved => { if (saved.SelectedNarrator == NarratorType.Phonon) picked.TrySetResult(); };

        await narrator.SpeakAsync("hello");
        await picked.Task.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(0, phonon.Installs);
    }

    [Fact]
    public async Task WherePhononCannotRun_ItIsNotOffered()
    {
        var dialogs = new ScriptedDialogs("Close");
        using var narrator = NewNarrator(NarratorType.Disabled);
        using var notice = NewNotice(narrator, dialogs, new FakePhononVoice { UnsupportedReason = "Not here." });

        await narrator.SpeakAsync("hello");

        Assert.Equal(new[] { "Open Settings", "Close" }, dialogs.Offered);
        Assert.DoesNotContain("Phonon", dialogs.Shown[0].Message);
    }

    [Fact]
    public async Task OpenSettings_OpensTheAudioTab()
    {
        using var narrator = NewNarrator(NarratorType.WindowsOffline);
        var services = (ServiceProvider)PresentationHost.Create(
            s => s.AddSingleton<IUserConfirmationService>(new ScriptedDialogs("Open Settings")),
            s => s.AddSingleton(narrator));
        await using var _ = services;
        services.GetRequiredService<MainWindowViewModel>();

        await narrator.SpeakAsync("hello");

        var settings = (DummySettingsDialogService)services.GetRequiredService<ISettingsDialogService>();
        Assert.Equal(new[] { SettingsTabNames.Audio }, settings.OpenedTabs);
    }

    [Fact]
    public async Task AVoiceThatWorks_OrNothingToRead_ShowsNothing()
    {
        var dialogs = new ScriptedDialogs("Close");
        using var narrator = NewNarrator(NarratorType.WindowsOffline);
        using var notice = NewNotice(narrator, dialogs, new FakePhononVoice());

        await narrator.SpeakAsync("  ");
        narrator.RegisterProvider(new SilentVoice());
        await narrator.SpeakAsync("hello");

        Assert.Empty(dialogs.Shown);
    }

    private static NarrationNotice NewNotice(Narrator narrator, ScriptedDialogs dialogs, FakePhononVoice phonon) =>
        new(narrator, dialogs, new ImmediateUiDispatcher(), new PhononInstall(phonon, new ImmediateUiDispatcher()), TestSettings.NewManager());

    private static Narrator NewNarrator(NarratorType selected)
    {
        var settings = TestSettings.NewManager();
        settings.Current.SelectedNarrator = selected;
        return new Narrator(settings);
    }

    private sealed class ScriptedDialogs(string answer) : IUserConfirmationService
    {
        public List<(string Title, string Message)> Shown { get; } = new();
        public IReadOnlyList<string> Offered { get; private set; } = [];

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) =>
            throw new InvalidOperationException($"Unexpected question '{title}'.");

        public Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> choices, CancellationToken ct = default)
        {
            Shown.Add((title, message));
            Offered = choices;
            int index = choices.ToList().FindIndex(choice => choice.StartsWith(answer, StringComparison.Ordinal));
            return Task.FromResult(index >= 0 ? index : throw new InvalidOperationException($"'{answer}' was not offered."));
        }
    }

    private sealed class SilentVoice : INarratorVoiceProvider
    {
        public NarratorType ProviderType => NarratorType.WindowsOffline;
        public bool IsSpeaking => false;
        public Task SpeakAsync(string text, CancellationToken ct = default) => Task.CompletedTask;
        public void Stop() { }
        public void Dispose() { }
    }
}
