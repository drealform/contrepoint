using WonderBuild.Core.Audio.Phonon;

namespace WonderBuild.Presentation.Tests;

/// <summary>Phonon without files, network or program: an install succeeds, fails or waits as the test says.</summary>
internal sealed class FakePhononVoice : IPhononVoice
{
    private readonly TaskCompletionSource _installed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string? UnsupportedReason { get; init; }
    public bool IsInstalled { get; set; }
    public long DownloadSize => 75_000_000;
    public int Installs { get; private set; }
    public Func<IProgress<long>?, CancellationToken, Task> Install { get; init; } = (_, _) => Task.CompletedTask;
    public Func<string, string, Stream, Task> Speak { get; init; } = (_, _, _) => Task.CompletedTask;

    /// <summary>Ends when an install has succeeded.</summary>
    public Task Installed => _installed.Task;

    public async Task InstallAsync(IProgress<long>? progress, CancellationToken ct)
    {
        Installs++;
        await Install(progress, ct);
        IsInstalled = true;
        _installed.TrySetResult();
    }

    /// <summary>Runs while the files are being removed.</summary>
    public Action Removing { get; init; } = () => { };

    public void Remove()
    {
        IsInstalled = false;
        Removing();
    }

    public Task SpeakAsync(string text, string voice, Stream output, CancellationToken ct) => Speak(text, voice, output);
}
