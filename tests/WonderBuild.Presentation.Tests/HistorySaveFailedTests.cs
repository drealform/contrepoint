using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.ViewModels.Components;
using WonderBuild.Presentation.ViewModels.Settings;

namespace WonderBuild.Presentation.Tests;

/// <summary>History that can no longer be saved is told in a dialog, once, instead of only in the log.</summary>
public sealed class HistorySaveFailedTests
{
    [Fact]
    public async Task A_history_that_cannot_be_saved_is_told_once_with_the_reason()
    {
        var store = DispatchProxy.Create<ISessionRepository, UnwritableSessions>();
        var dialogs = new RecordingDialogs();
        var services = PresentationHost.Create(s =>
        {
            s.AddSingleton(store);
            s.AddSingleton<IUserConfirmationService>(dialogs);
        });
        await services.GetRequiredService<SessionHistoryViewModel>().InitializeAsync();
        var history = services.GetRequiredService<SessionHistoryService>();
        ((UnwritableSessions)(object)store).Fail = true;

        for (int i = 0; i < 2; i++) await Assert.ThrowsAsync<IOException>(() => history.RenameSessionAsync(history.ActiveSession!.Id, $"name {i}"));

        string message = await dialogs.First.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains("The disk is full.", message);
        await Task.Delay(100); // a second dialog would come from another thread
        Assert.Equal(1, dialogs.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // no backup yet: only OK
    public async Task A_history_that_cannot_be_opened_is_told_and_offers_the_backups(bool hasBackup)
    {
        string folder = Directory.CreateTempSubdirectory("WB_HistoryError_").FullName;
        try
        {
            if (hasBackup) File.WriteAllText(Path.Combine(folder, "history-backup.db"), "a backup");
            var dialogs = new RecordingDialogs();
            var shell = new FolderOpener();
            var services = PresentationHost.Create(s =>
            {
                s.AddSingleton<ISessionRepository>(new EphemeralInMemorySessionRepository("not a database", isUnreadable: true));
                s.AddSingleton(new HistoryBackups(Path.Combine(folder, "history.db")));
                s.AddSingleton<IUserConfirmationService>(dialogs);
                s.AddSingleton<IExternalBrowserService>(shell);
            });

            await services.GetRequiredService<SessionHistoryViewModel>().InitializeAsync();

            Assert.Contains("not a database", await dialogs.First.Task.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Equal(hasBackup ? ["Open backups", "OK"] : ["OK"], dialogs.Choices);
            if (hasBackup) Assert.Equal(folder, await shell.Opened.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 3)]
    public async Task Settings_deletes_the_old_backups_only_after_a_yes(bool yes, int left)
    {
        string folder = Directory.CreateTempSubdirectory("WB_HistorySection_").FullName;
        try
        {
            foreach (var name in new[] { "history-backup.db", "history-backup-1.db", "history-backup-2.db" }) File.WriteAllText(Path.Combine(folder, name), name);
            var backups = new HistoryBackups(Path.Combine(folder, "history.db"));
            var section = new HistorySettingsSectionViewModel(backups, new RecordingDialogs { Yes = yes }, new FolderOpener());
            section.LoadFrom(new UserSettings());
            Assert.StartsWith("3 backups", section.StatusText);

            await section.DeleteOldBackupsAsync(CancellationToken.None);

            Assert.Equal(left, backups.Find().Count);
            Assert.StartsWith(yes ? "Deleted 2 backups. 1 backup" : "3 backups", section.StatusText);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    public class UnwritableSessions : DispatchProxy
    {
        private readonly EphemeralInMemorySessionRepository _inner = new();
        public bool Fail { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            Fail && targetMethod!.Name == nameof(ISessionRepository.SaveSessionAsync)
                ? Task.FromException(new IOException("The disk is full."))
                : targetMethod!.Invoke(_inner, args);
    }

    private sealed class RecordingDialogs : IUserConfirmationService
    {
        private int _count;
        public int Count => _count;
        public bool Yes { get; init; } = true;
        public IReadOnlyList<string> Choices { get; private set; } = [];
        public TaskCompletionSource<string> First { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) => Task.FromResult(Yes);

        public Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> choices, CancellationToken ct = default)
        {
            if (title is SessionHistoryViewModel.SaveFailedTitle or SessionHistoryViewModel.UnreadableTitle)
            {
                Choices = choices;
                Interlocked.Increment(ref _count);
                First.TrySetResult(message);
            }
            return Task.FromResult(0);
        }
    }

    private sealed class FolderOpener : IExternalBrowserService
    {
        public TaskCompletionSource<string> Opened { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void OpenUrl(string url) => throw new NotSupportedException();

        public void OpenDocument(string path) => throw new NotSupportedException();

        public void OpenFolder(string path) => Opened.TrySetResult(path);
    }
}
