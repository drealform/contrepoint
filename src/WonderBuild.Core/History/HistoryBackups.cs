using System.Text.RegularExpressions;
using Serilog;

namespace WonderBuild.Core.History;

/// <summary>
/// The copies LiteDB leaves beside the history file each time it is compacted (<c>history-backup.db</c>,
/// <c>history-backup-1.db</c>, ...).
/// INVARIANT: the newest one is never deleted here, so there is always one to go back to. Files with any other name, such
/// as a copy the user made, are not touched.
/// </summary>
public sealed class HistoryBackups
{
    /// <summary>Older backups are deleted after each compaction.</summary>
    public static readonly TimeSpan MaximumAge = TimeSpan.FromDays(30);

    private readonly Regex _name;

    public HistoryBackups(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        DatabasePath = Path.GetFullPath(databasePath);
        _name = new Regex(
            $"^{Regex.Escape(Path.GetFileNameWithoutExtension(DatabasePath))}-backup(-\\d+)?{Regex.Escape(Path.GetExtension(DatabasePath))}$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    public string DatabasePath { get; }

    public string Folder => Path.GetDirectoryName(DatabasePath)!;

    /// <summary>The backups by the last change of what they hold, newest first.</summary>
    public IReadOnlyList<FileInfo> Find()
    {
        var folder = new DirectoryInfo(Folder);
        if (!folder.Exists) return [];
        return folder.EnumerateFiles().Where(f => _name.IsMatch(f.Name)).OrderByDescending(f => f.LastWriteTimeUtc).ToList();
    }

    /// <summary>Deletes every backup but the newest. Returns how many were deleted; one that cannot be is logged and stays.</summary>
    public int DeleteOlderOnes() => Delete(Find().Skip(1));

    /// <summary>Deletes the backups older than <see cref="MaximumAge"/>, except the newest.</summary>
    public int DeleteExpired(DateTime nowUtc) => Delete(Find().Skip(1).Where(f => nowUtc - f.LastWriteTimeUtc > MaximumAge));

    private static int Delete(IEnumerable<FileInfo> files)
    {
        int deleted = 0;
        foreach (var file in files.ToList())
        {
            try
            {
                file.Delete();
                deleted++;
                Log.Information("[History] Old backup {File} deleted.", file.Name);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warning(ex, "[History] Old backup {File} could not be deleted.", file.Name);
            }
        }
        return deleted;
    }
}
