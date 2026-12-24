using WonderBuild.Core.History;

namespace WonderBuild.Core.Tests.History;

public sealed class HistoryBackupsTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);
    private readonly string _folder = Directory.CreateTempSubdirectory("WB_HistoryBackups_").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private HistoryBackups Backups(params (string Name, int DaysOld)[] files)
    {
        foreach (var (name, daysOld) in files)
        {
            string path = Path.Combine(_folder, name);
            File.WriteAllText(path, name);
            File.SetLastWriteTimeUtc(path, Now.AddDays(-daysOld));
        }
        return new HistoryBackups(Path.Combine(_folder, "history.db"));
    }

    private string[] Left() => Directory.GetFiles(_folder).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public void Backups_older_than_a_month_go_and_other_files_stay()
    {
        var backups = Backups(("history.db", 90), ("history-log.db", 90), ("history.db.bak-20261109", 90), ("history-backup-old.db", 90),
            ("history-backup.db", 60), ("history-backup-1.db", 31), ("history-backup-2.db", 29), ("history-backup-3.db", 2));

        Assert.Equal(2, backups.DeleteExpired(Now));

        Assert.Equal(["history-backup-2.db", "history-backup-3.db", "history-backup-old.db", "history-log.db", "history.db", "history.db.bak-20261109"], Left());
    }

    [Fact]
    public void The_newest_backup_stays_however_old_it_is()
    {
        var backups = Backups(("history-backup.db", 200), ("history-backup-1.db", 100));

        Assert.Equal(1, backups.DeleteExpired(Now));
        Assert.Equal(0, backups.DeleteOlderOnes());

        Assert.Equal(["history-backup-1.db"], Left());
    }

    [Fact]
    public void Clean_up_keeps_only_the_newest_by_date_not_by_number()
    {
        var backups = Backups(("history-backup.db", 1), ("history-backup-1.db", 20), ("history-backup-2.db", 10));

        Assert.Equal(2, backups.DeleteOlderOnes());

        Assert.Equal(["history-backup.db"], Left());
    }
}
