using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using Serilog.Events;
using WonderBuild.Core.Prompts;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// Loads the user's prompt files, at startup and on "Reload prompts". When the files have problems the user picks:
/// use the defaults for the faulty prompts, reload (after fixing the files), or quit. When a release changed shipped
/// prompts, the unedited and added ones are updated without asking; for the rest (edited and changed, or without a
/// record) the user picks: keep their versions, edit them by hand, or quit.
/// </summary>
public sealed class PromptLoadCoordinator
{
    public const int UseDefaultsChoice = 0;
    public const int ReloadChoice = 1;
    public const int QuitChoice = 2;
    public const int MaxListedProblems = 15;
    public const string DialogTitle = "Contrepoint — Prompt problems";

    /// <summary>The dialog's buttons, by the choice constants; Quit is last, so closing the dialog quits.</summary>
    public static readonly IReadOnlyList<string> Choices = new[] { "Use defaults", "Reload", "Quit" };

    public const int UpdateVersionChoice = 0;
    public const int KeepVersionChoice = 1;
    public const int EditVersionChoice = 2;
    public const int QuitVersionChoice = 3;
    public const int MaxListedConflicts = 5;
    public const string VersionDialogTitle = "Contrepoint — Prompt version review";

    /// <summary>The version dialog's buttons, by the version choice constants; Quit is last, so closing the dialog quits.</summary>
    public static readonly IReadOnlyList<string> VersionChoices = new[] { "Update unedited prompts", "Keep my versions", "Edit them myself", "Quit" };

    private static readonly IReadOnlyList<string> _versionChoicesWithoutUpdate = VersionChoices.Skip(1).ToArray();

    private readonly PromptCatalogService _catalog;
    private readonly IUserConfirmationService _dialogs;
    private readonly IExternalBrowserService _shell;

    public PromptLoadCoordinator(PromptCatalogService catalog, IUserConfirmationService dialogs, IExternalBrowserService shell)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
    }

    private enum VersionOutcome
    {
        Continue,
        Reload,
        Quit,
    }

    public string UserFolder => _catalog.UserFolder;

    /// <summary>The user's prompts compared with this version's shipped ones, as of the last load, Update or Keep.</summary>
    public PromptVersionReport LastVersionReport { get; private set; } = PromptVersionReport.Empty;

    /// <summary>Raised when <see cref="LastVersionReport"/> changes.</summary>
    public event EventHandler? VersionReportChanged;

    /// <summary>
    /// Backs up the user's folder, then writes the shipped text of every outdated prompt and inserts every added one;
    /// edited prompts are not changed. Does not load (reload afterwards, as after a reset).
    /// </summary>
    public PromptUpdateResult UpdateUnedited()
    {
        var result = _catalog.UpdateUnedited();
        Log.Information("[Prompts] Updated {Replaced} outdated and added {Added} new prompt(s); backup: {Backup}.",
            result.ReplacedCount, result.AddedCount, result.BackupPath ?? "(none)");
        return result;
    }

    /// <summary>Keeps the user's text of every changed prompt and stops reporting them.</summary>
    public void KeepCurrent()
    {
        var report = _catalog.KeepCurrent();
        Log.Information("[Prompts] Kept the current text of the changed prompts.");
        SetVersionReport(report);
    }

    /// <summary>Backs up the user's folder and restores the default files; returns the backup path (null: nothing to back up). Does not load.</summary>
    public string? ResetToDefaults() => _catalog.ResetToDefaults();

    /// <summary>
    /// Loads the prompts, asking the user while there are problems, then updates the unedited prompts and asks what to do
    /// with the remaining shipped prompt changes.
    /// Returns false only when the user chose Quit in either dialog.
    /// </summary>
    public async Task<bool> LoadAsync(CancellationToken ct)
    {
        Log.Information("[Prompts] Loading {UserFolder} (defaults: {DefaultsFolder}).", _catalog.UserFolder, _catalog.DefaultsFolder);
        bool autoUpdateTried = false;

        async Task<VersionOutcome> ResolveVersionsAsync()
        {
            // INVARIANT: at most one automatic Update per load, so an Update that writes nothing cannot loop.
            if (!autoUpdateTried && LastVersionReport.UpdatableCount > 0)
            {
                autoUpdateTried = true;
                if (TryAutoUpdate()) return VersionOutcome.Reload;
            }

            return await OfferVersionUpdateAsync(ct);
        }

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var result = _catalog.LoadFromUserFolder();
            LogWarnings(result);
            Log.Information("[Prompts] Loaded with {ProblemCount} problem(s).", result.Problems.Count);
            if (!result.HasProblems)
            {
                CheckVersions(result);
                var outcome = await ResolveVersionsAsync();
                if (outcome == VersionOutcome.Reload) continue;
                return outcome != VersionOutcome.Quit;
            }

            long dialogStart = Stopwatch.GetTimestamp();
            int choice = await _dialogs.ChooseAsync(DialogTitle, DescribeProblems(result), Choices, ct);
            Log.Information("[Prompts] Problems dialog was open {DialogMs} ms; choice {Choice}.",
                (long)Stopwatch.GetElapsedTime(dialogStart).TotalMilliseconds, choice);
            ct.ThrowIfCancellationRequested();
            switch (choice)
            {
                case UseDefaultsChoice:
                    _catalog.ApplyWithDefaultsForProblems(result);
                    CheckVersions(result);
                    var outcome = await ResolveVersionsAsync();
                    if (outcome == VersionOutcome.Reload) continue;
                    return outcome != VersionOutcome.Quit;
                case ReloadChoice:
                    continue;
                case QuitChoice:
                    return false;
                default:
                    throw new InvalidOperationException($"The prompt problems dialog returned an unknown choice {choice}.");
            }
        }
    }

    /// <summary>For a host nobody watches (automation): loads the prompts, or throws with the problem list.</summary>
    public void LoadUnattended()
    {
        var result = _catalog.LoadFromUserFolder();
        LogWarnings(result);
        if (result.HasProblems)
        {
            throw new InvalidOperationException(DescribeProblems(result));
        }

        CheckVersions(result);
    }

    /// <summary>
    /// Updates the outdated and added prompts without asking: Update backs up first and never changes an edited prompt.
    /// Returns false when it failed (logged), so the dialog offers it instead.
    /// </summary>
    private bool TryAutoUpdate()
    {
        try
        {
            Log.Information("[Prompts] Updating the unedited prompts without asking.");
            UpdateUnedited();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "[Prompts] The automatic update failed; the prompts stay as loaded.");
            return false;
        }
    }

    /// <summary>
    /// Asks what to do with the shipped prompt changes, if any. Update asks for a reload; Edit them myself opens the
    /// folder and writes nothing, so the dialog shows again on the next load. A failed Update, Keep or open is logged
    /// and never blocks loading.
    /// </summary>
    private async Task<VersionOutcome> OfferVersionUpdateAsync(CancellationToken ct)
    {
        var report = LastVersionReport;
        if (!report.HasChanges) return VersionOutcome.Continue;

        var choices = VersionChoicesFor(report);
        long dialogStart = Stopwatch.GetTimestamp();
        int index = await _dialogs.ChooseAsync(VersionDialogTitle, DescribeVersionDialog(report), choices, ct);
        ct.ThrowIfCancellationRequested();
        if (index < 0 || index >= choices.Count)
        {
            throw new InvalidOperationException($"The prompt version dialog returned an unknown choice {index}.");
        }

        // INVARIANT: mapped by label, since the layout without Update shifts the indexes.
        int choice = IndexOf(VersionChoices, choices[index]);
        Log.Information("[Prompts] Version dialog was open {DialogMs} ms; choice {Choice}.",
            (long)Stopwatch.GetElapsedTime(dialogStart).TotalMilliseconds, choices[index]);
        try
        {
            switch (choice)
            {
                case UpdateVersionChoice:
                    UpdateUnedited();
                    return VersionOutcome.Reload;
                case KeepVersionChoice:
                    KeepCurrent();
                    return VersionOutcome.Continue;
                case EditVersionChoice:
                    _shell.OpenFolder(UserFolder);
                    return VersionOutcome.Continue;
                case QuitVersionChoice:
                    return VersionOutcome.Quit;
                default:
                    throw new InvalidOperationException($"The prompt version dialog choice '{choices[index]}' is not handled.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Log.Warning(ex, "[Prompts] {Choice} failed; the prompts stay as loaded.", choices[index]);
            return VersionOutcome.Continue;
        }
    }

    private static int IndexOf(IReadOnlyList<string> list, string value)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i], value, StringComparison.Ordinal)) return i;
        }

        return -1;
    }

    /// <summary>The version dialog's buttons. Update is offered when there is something to write. Quit is last.</summary>
    public static IReadOnlyList<string> VersionChoicesFor(PromptVersionReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return report.UpdatableCount > 0 ? VersionChoices : _versionChoicesWithoutUpdate;
    }

    /// <summary>The version dialog text: the notice, then one line per button it shows.</summary>
    public static string DescribeVersionDialog(PromptVersionReport report)
    {
        var text = new StringBuilder(DescribeVersionReport(report)).AppendLine().AppendLine();
        if (report.UpdatableCount > 0)
        {
            text.Append(VersionChoices[UpdateVersionChoice])
                .AppendLine(": back up your files to prompts.bak-…, then replace the prompts you have not edited with this version's text.");
        }

        return text
            .Append(VersionChoices[KeepVersionChoice]).AppendLine(": keep your files as they are and stop reporting these changes.")
            .Append(VersionChoices[EditVersionChoice]).AppendLine(": open the prompts folder; this shows again on the next load until the prompts are resolved.")
            .Append(VersionChoices[QuitVersionChoice]).Append(": close WonderBuild.")
            .ToString();
    }

    /// <summary>What changed in the shipped prompts and what Update or Keep would do; empty when nothing did.</summary>
    public static string DescribeVersionReport(PromptVersionReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var text = new StringBuilder();
        int changed = report.Outdated.Count + report.Conflicts.Count;
        if (changed > 0)
        {
            text.Append($"This version changed {changed} {Plural(changed, "prompt", "prompts")}.");
        }

        int unedited = report.Outdated.Count;
        if (unedited > 0)
        {
            text.Append($" {unedited} you have not edited: Update unedited prompts replaces {Plural(unedited, "it", "them")}.");
        }

        if (report.Unrecorded.Count > 0)
        {
            int count = report.Unrecorded.Count;
            string them = Plural(count, "it", "them");
            text.Append($" A shipped version is missing from the record for {count} {Plural(count, "prompt", "prompts")} " +
                $"({ListPromptIds(report.Unrecorded)}). Update preserves your text. Compare {them} with the shipped file or keep yours.");
        }

        if (report.Conflicts.Count > 0)
        {
            int count = report.Conflicts.Count;
            string them = Plural(count, "it", "them");
            text.Append($" {count} you edited ({ListPromptIds(report.Conflicts)}): compare {them} with the shipped file and edit {them}, or keep yours.");
        }

        if (report.Added.Count > 0)
        {
            text.Append(report.Added.Count == 1 ? " 1 new prompt is added by Update." : $" {report.Added.Count} new prompts are added by Update.");
        }

        return text.ToString().Trim();
    }

    /// <summary>True when this load copied every prompt file from the defaults, i.e. the folder is new.</summary>
    internal static bool IsNewFolder(PromptLoadResult result) =>
        PromptDefinitions.FileNames.All(file => result.AddedFiles.Contains(file, StringComparer.Ordinal));

    private static string Plural(int count, string one, string many) => count == 1 ? one : many;

    private static string ListPromptIds(IReadOnlyList<string> ids)
    {
        string listed = string.Join(", ", ids.Take(MaxListedConflicts));
        return ids.Count > MaxListedConflicts ? $"{listed}, +{ids.Count - MaxListedConflicts} more" : listed;
    }

    // A failed check never blocks loading: the prompts are applied already; it is logged and reports nothing.
    private void CheckVersions(PromptLoadResult result)
    {
        PromptVersionReport report;
        try
        {
            report = _catalog.CheckVersions(result);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "[Prompts] The version check failed; no prompt changes are reported.");
            SetVersionReport(PromptVersionReport.Empty);
            return;
        }

        if (report.SidecarWarning != null)
        {
            // A folder this load filled from the defaults (first run, or the e2e runner's reset) has no record yet by
            // design, and this same check writes one; only an existing folder's missing or unreadable record is a warning.
            Log.Write(IsNewFolder(result) ? LogEventLevel.Information : LogEventLevel.Warning, "[Prompts] {Warning}", report.SidecarWarning);
        }

        Log.Information("[Prompts] Version check: {Outdated} outdated, {Unrecorded} without a record, {Conflicts} edited and changed, {Added} added.",
            report.Outdated.Count, report.Unrecorded.Count, report.Conflicts.Count, report.Added.Count);
        SetVersionReport(report);
    }

    private void SetVersionReport(PromptVersionReport report)
    {
        if (report.SameAs(LastVersionReport)) return;
        LastVersionReport = report;
        VersionReportChanged?.Invoke(this, EventArgs.Empty);
    }

    private static void LogWarnings(PromptLoadResult result)
    {
        foreach (string file in result.AddedFiles)
        {
            Log.Information("[Prompts] Added {File} from the defaults (it was not in {Folder}).", file, result.Folder);
        }

        foreach (var warning in result.Warnings)
        {
            Log.Warning("[Prompts] {File} {Id}: {Message}", warning.FileName, warning.Id, warning.Message);
        }
    }

    /// <summary>The dialog text: the folder, up to <see cref="MaxListedProblems"/> problems, then "+N more".</summary>
    public static string DescribeProblems(PromptLoadResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var text = new StringBuilder()
            .Append("The prompt files in ").Append(result.Folder).Append(" have ")
            .Append(result.Problems.Count).Append(result.Problems.Count == 1 ? " problem:" : " problems:").AppendLine()
            .AppendLine();

        foreach (var problem in result.Problems.Take(MaxListedProblems))
        {
            text.Append("• ").Append(problem.FileName);
            if (problem.Id.Length > 0) text.Append(' ').Append(problem.Id);
            text.Append(": ").Append(problem.Message).AppendLine();
        }

        int more = result.Problems.Count - MaxListedProblems;
        if (more > 0) text.Append("+").Append(more).Append(" more").AppendLine();

        return text.AppendLine()
            .Append("Use defaults: the faulty prompts use the shipped text until you fix them; your files are not changed. ")
            .Append("Reload: read the files again after fixing them. Quit: close WonderBuild.")
            .ToString();
    }
}
