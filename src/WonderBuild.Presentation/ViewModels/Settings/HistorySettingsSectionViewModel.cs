using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.ViewModels.Settings;

/// <summary>The History backups group on the General tab. Its buttons act at once, outside Save/Cancel.</summary>
[GenViewModel]
public sealed partial class HistorySettingsSectionViewModel : ViewModelBase, ISettingsSectionViewModel
{
    public const string DeleteConfirmTitle = "Delete old backups";

    private readonly HistoryBackups _backups;
    private readonly IUserConfirmationService _dialogs;
    private readonly IExternalBrowserService _shell;
    private string _statusText = string.Empty;

    public HistorySettingsSectionViewModel(HistoryBackups backups, IUserConfirmationService dialogs, IExternalBrowserService shell)
    {
        _backups = backups ?? throw new ArgumentNullException(nameof(backups));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
    }

    public string SectionTitle => "History backups";

    public string Description =>
        "Once a week, when the app starts, your history file is copied as a backup. Backups older than a month are deleted; the newest is always kept.";

    /// <summary>What there is now, or the outcome of the last button press.</summary>
    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    [GenCommand(Name = "OpenBackupsFolderCommand")]
    public void OpenBackupsFolder()
    {
        try
        {
            _shell.OpenFolder(_backups.Folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Log.Warning(ex, "[History] Could not open the backups folder {Folder}.", _backups.Folder);
            StatusText = $"Could not open the folder: {ex.Message}";
        }
    }

    [GenCommand(Name = "DeleteOldBackupsCommand")]
    private Task DeleteOldBackups() => DeleteOldBackupsAsync(CancellationToken.None);

    /// <summary>After a confirmation, deletes every backup but the newest.</summary>
    public async Task DeleteOldBackupsAsync(CancellationToken ct)
    {
        try
        {
            var backups = _backups.Find();
            var old = backups.Skip(1).ToList();
            if (old.Count == 0)
            {
                StatusText = backups.Count == 0 ? "There are no backups yet." : "There is only the newest backup, which is kept.";
                return;
            }

            string question = $"Delete {Count(old.Count)} ({Megabytes(old.Sum(f => f.Length))})? This cannot be undone. " +
                              $"The newest one, of {backups[0].LastWriteTime:d MMM yyyy}, is kept.";
            if (!await _dialogs.ConfirmAsync(DeleteConfirmTitle, question, ct)) return;

            int deleted = _backups.DeleteOlderOnes();
            StatusText = deleted < old.Count
                ? $"Deleted {deleted} of {Count(old.Count)}; the rest could not be deleted (see the log)."
                : $"Deleted {Count(deleted)}. {Describe()}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "[History] Deleting old backups failed.");
            StatusText = $"Could not delete the backups: {ex.Message}";
        }
    }

    public void LoadFrom(UserSettings settings)
    {
        try
        {
            StatusText = Describe();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "[History] The backups could not be listed.");
            StatusText = $"Could not list the backups: {ex.Message}";
        }
    }

    public void SaveTo(UserSettings settings)
    {
    }

    public void ResetToDefaults()
    {
    }

    private string Describe()
    {
        var backups = _backups.Find();
        return backups.Count == 0
            ? "No backups yet."
            : $"{Count(backups.Count)}, {Megabytes(backups.Sum(f => f.Length))}; the newest is of {backups[0].LastWriteTime:d MMM yyyy}.";
    }

    private static string Count(int count) => count == 1 ? "1 backup" : $"{count} backups";

    private static string Megabytes(long bytes) => $"{bytes / 1048576.0:N1} MB";
}
