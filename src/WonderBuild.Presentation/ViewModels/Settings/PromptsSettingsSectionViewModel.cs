using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Services;

namespace WonderBuild.Presentation.ViewModels.Settings;

/// <summary>
/// The Prompts group on the Pipeline &amp; Reasoning tab. Its buttons act at once; they are not part of the Settings
/// Save/Cancel, and the footer "Reset defaults" does not touch the prompts.
/// </summary>
[GenViewModel]
public sealed partial class PromptsSettingsSectionViewModel : ViewModelBase, ISettingsSectionViewModel, IDisposable
{
    public const string UpdateConfirmTitle = "Update prompts";
    public const string ResetConfirmTitle = "Reset prompts";
    public const string ResetConfirmMessage = "Restore the default prompts? Your current files are backed up to prompts.bak-… first.";

    private readonly PromptLoadCoordinator _loader;
    private readonly IUserConfirmationService _dialogs;
    private readonly IExternalBrowserService _shell;
    private readonly IHostDockingService _host;
    private bool _busy;
    private string _statusText = string.Empty;
    private string _versionNotice = string.Empty;

    public PromptsSettingsSectionViewModel(
        PromptLoadCoordinator loader,
        IUserConfirmationService dialogs,
        IExternalBrowserService shell,
        IHostDockingService host)
    {
        _loader = loader ?? throw new ArgumentNullException(nameof(loader));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _loader.VersionReportChanged += OnVersionReportChanged;
        RefreshVersionNotice();
    }

    public string SectionTitle => "Prompts";

    public string Description =>
        "The prompts sent to the model are read from this folder at startup and when you press Reload prompts. " +
        "Edit the .md files there, then reload. Reset prompts restores the shipped defaults; your current files are " +
        "first backed up to a prompts.bak-<date-time> folder next to them.";

    public string PromptsFolder => _loader.UserFolder;

    /// <summary>The outcome of the last button press, e.g. where a reset put the backup.</summary>
    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    /// <summary>What changed in the shipped prompts since the user's copy and what Update or Keep would do; empty when nothing did.</summary>
    public string VersionNotice
    {
        get => _versionNotice;
        private set
        {
            if (SetProperty(ref _versionNotice, value)) OnPropertyChanged(nameof(HasVersionNotice));
        }
    }

    public bool HasVersionNotice => _versionNotice.Length > 0;

    [GenCommand(Name = "OpenPromptsFolderCommand")]
    public void OpenPromptsFolder()
    {
        try
        {
            _shell.OpenFolder(PromptsFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Log.Warning(ex, "[Prompts] Could not open the prompts folder {Folder}.", PromptsFolder);
            StatusText = $"Could not open the folder: {ex.Message}";
        }
    }

    [GenCommand(Name = "ReloadPromptsCommand")]
    private Task ReloadPrompts() => ReloadPromptsAsync(CancellationToken.None);

    [GenCommand(Name = "ResetPromptsCommand")]
    private Task ResetPrompts() => ResetPromptsAsync(CancellationToken.None);

    [GenCommand(Name = "UpdatePromptsCommand")]
    private Task UpdatePrompts() => UpdatePromptsAsync(CancellationToken.None);

    /// <summary>Keeps the user's text of every changed prompt; the notice clears and no file changes.</summary>
    [GenCommand(Name = "KeepPromptsCommand")]
    public void KeepPrompts()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            _loader.KeepCurrent();
            StatusText = "Kept your prompts; these shipped changes are no longer reported.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "[Prompts] Keep failed.");
            StatusText = $"Keep failed: {ex.Message}";
        }
        finally
        {
            _busy = false;
        }
    }

    public static string UpdateConfirmMessage(int count) =>
        $"Update {count} {Plural(count, "prompt", "prompts")} to this version? Your files are backed up to prompts.bak-… first; prompts you edited are not changed.";

    /// <summary>After a confirmation, backs up the user's files, updates the unedited prompts and loads them.</summary>
    public async Task UpdatePromptsAsync(CancellationToken ct)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            int count = _loader.LastVersionReport.UpdatableCount;
            if (count == 0)
            {
                StatusText = "No unedited prompts to update.";
                return;
            }

            if (!await _dialogs.ConfirmAsync(UpdateConfirmTitle, UpdateConfirmMessage(count), ct)) return;
            ct.ThrowIfCancellationRequested();

            var result = _loader.UpdateUnedited();
            if (!await LoadOrQuitAsync(ct)) return;

            StatusText = result.BackupPath == null
                ? "No unedited prompts needed updating."
                : $"Updated {result.WrittenCount} {Plural(result.WrittenCount, "prompt", "prompts")} and reloaded. Your previous files are in {result.BackupPath}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "[Prompts] Update failed.");
            StatusText = $"Update failed: {ex.Message}";
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>Reads the prompt files again; on problems the user picks Use defaults, Reload or Quit.</summary>
    public async Task ReloadPromptsAsync(CancellationToken ct)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            if (await LoadOrQuitAsync(ct))
            {
                StatusText = $"Prompts reloaded at {DateTime.Now:HH:mm:ss}.";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "[Prompts] Reload failed.");
            StatusText = $"Reload failed: {ex.Message}";
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>After a confirmation, backs up the user's files, restores the defaults and loads them.</summary>
    public async Task ResetPromptsAsync(CancellationToken ct)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            if (!await _dialogs.ConfirmAsync(ResetConfirmTitle, ResetConfirmMessage, ct)) return;
            ct.ThrowIfCancellationRequested();

            string? backup = _loader.ResetToDefaults();
            if (!await LoadOrQuitAsync(ct)) return;

            StatusText = backup == null
                ? "Default prompts restored and loaded."
                : $"Default prompts restored and loaded. Your previous files are in {backup}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "[Prompts] Reset failed.");
            StatusText = $"Reset failed: {ex.Message}";
        }
        finally
        {
            _busy = false;
        }
    }

    public void LoadFrom(UserSettings settings)
    {
        StatusText = string.Empty;
        RefreshVersionNotice();
    }

    public void SaveTo(UserSettings settings)
    {
    }

    // INVARIANT: the Settings footer "Reset defaults" never touches the prompt files; only Reset prompts does.
    public void ResetToDefaults()
    {
    }

    public void Dispose()
    {
        _loader.VersionReportChanged -= OnVersionReportChanged;
    }

    private void OnVersionReportChanged(object? sender, EventArgs e) => RefreshVersionNotice();

    private void RefreshVersionNotice() => VersionNotice = PromptLoadCoordinator.DescribeVersionReport(_loader.LastVersionReport);

    private static string Plural(int count, string one, string many) => count == 1 ? one : many;

    private async Task<bool> LoadOrQuitAsync(CancellationToken ct)
    {
        if (await _loader.LoadAsync(ct)) return true;

        // Quit from the problems dialog closes the app, as it does at startup.
        _host.RequestClose();
        return false;
    }
}
