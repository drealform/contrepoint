using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Prompts;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels.Settings;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public sealed class PromptsSettingsSectionViewModelTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wb-prompt-settings-" + Guid.NewGuid().ToString("N"));
    private readonly string _userFolder;
    private readonly PromptCatalogService _catalog;
    private readonly Dialogs _dialogs = new();
    private readonly FolderOpener _shell = new();
    private readonly DummyHostDockingService _host = new();
    private readonly PromptLoadCoordinator _loader;
    private readonly PromptsSettingsSectionViewModel _vm;

    public PromptsSettingsSectionViewModelTests()
    {
        _userFolder = Path.Combine(_root, "prompts");
        Directory.CreateDirectory(_root);
        _catalog = new PromptCatalogService(PromptCatalogService.BinDefaultsFolder, _userFolder, () => new DateTime(2026, 11, 17, 9, 30, 0));
        _loader = new PromptLoadCoordinator(_catalog, _dialogs, _shell);
        _vm = new PromptsSettingsSectionViewModel(_loader, _dialogs, _shell, _host);
    }

    public void Dispose()
    {
        _vm.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string AskPath => Path.Combine(_userFolder, PromptDefinitions.AskFile);

    private void WriteEditedUserFolder()
    {
        Directory.CreateDirectory(_userFolder);
        foreach (string file in PromptDefinitions.FileNames)
        {
            File.Copy(Path.Combine(PromptCatalogService.BinDefaultsFolder, file), Path.Combine(_userFolder, file));
        }
        File.AppendAllText(AskPath, "\nMy own line.");
    }

    [Fact]
    public async Task Declining_the_reset_changes_nothing()
    {
        WriteEditedUserFolder();
        _dialogs.ConfirmAnswer = false;

        await _vm.ResetPromptsAsync(CancellationToken.None);

        Assert.Equal(1, _dialogs.ConfirmCount);
        Assert.Contains("My own line.", File.ReadAllText(AskPath));
        Assert.Single(Directory.GetDirectories(_root)); // no backup folder
        Assert.False(_catalog.IsLoaded);
        Assert.Equal(string.Empty, _vm.StatusText);
    }

    [Fact]
    public async Task Confirmed_reset_backs_up_restores_the_defaults_and_loads_them()
    {
        WriteEditedUserFolder();
        _dialogs.ConfirmAnswer = true;

        await _vm.ResetPromptsAsync(CancellationToken.None);

        string backup = Path.Combine(_root, "prompts.bak-20261117-093000");
        Assert.Equal(1, _dialogs.ConfirmCount);
        Assert.Contains("My own line.", File.ReadAllText(Path.Combine(backup, PromptDefinitions.AskFile)));
        Assert.DoesNotContain("My own line.", File.ReadAllText(AskPath));
        Assert.True(_catalog.IsLoaded);
        Assert.Contains(backup, _vm.StatusText);
    }

    [Fact]
    public async Task Reload_with_problems_and_Quit_closes_the_app()
    {
        Directory.CreateDirectory(_userFolder);
        File.WriteAllText(AskPath, "[----- " + PromptIds.AskQuickInstruction + " -----]\nA.\n[----- " + PromptIds.AskQuickInstruction + " -----]\nB.\n"); // a duplicate id: a missing one is no problem
        _dialogs.Choice = PromptLoadCoordinator.QuitChoice;

        await _vm.ReloadPromptsAsync(CancellationToken.None);

        Assert.True(_host.CloseRequested);
        Assert.False(_catalog.IsLoaded);
    }

    [Fact]
    public async Task Reload_without_problems_loads_and_reports_it()
    {
        WriteEditedUserFolder();
        _dialogs.Choice = 1; // Edit them myself in the dialog without Update

        await _vm.ReloadPromptsAsync(CancellationToken.None);

        Assert.True(_catalog.IsLoaded);
        Assert.False(_host.CloseRequested);
        Assert.StartsWith("Prompts reloaded", _vm.StatusText);
    }

    [Fact]
    public void The_settings_footer_reset_does_not_touch_the_prompt_files()
    {
        WriteEditedUserFolder();

        _vm.ResetToDefaults();
        _vm.SaveTo(new UserSettings());

        Assert.Contains("My own line.", File.ReadAllText(AskPath));
        Assert.Single(Directory.GetDirectories(_root));
    }

    [Fact]
    public void Open_prompts_folder_opens_the_user_folder()
    {
        _vm.OpenPromptsFolder();

        Assert.Equal(_catalog.UserFolder, _shell.OpenedFolder);
    }

    // --- Version notice ---

    private static PromptVersionReport Report(
        string[]? outdated = null, string[]? unrecorded = null, string[]? conflicts = null, string[]? added = null) =>
        new(outdated ?? [], unrecorded ?? [], conflicts ?? [], added ?? [], null);

    private void RecordEditedFolderAsShipped()
    {
        WriteEditedUserFolder();
        var previous = new PromptCatalogService(_userFolder, _userFolder);
        previous.CheckVersions(previous.LoadFromUserFolder());
    }

    // An interactive load updates unedited prompts itself; the unattended one only reports, which leaves the notice up.
    private Task ReloadWithOutdatedPromptAsync()
    {
        RecordEditedFolderAsShipped();
        _loader.LoadUnattended();
        Assert.True(_vm.HasVersionNotice);
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Reload_updates_unedited_prompts_without_asking()
    {
        RecordEditedFolderAsShipped();

        await _vm.ReloadPromptsAsync(CancellationToken.None);

        Assert.DoesNotContain("My own line.", File.ReadAllText(AskPath));
        Assert.Equal(2, Directory.GetDirectories(_root).Length); // the folder and its backup
        Assert.False(_vm.HasVersionNotice);
        Assert.Equal(0, _dialogs.ConfirmCount);
    }

    [Fact]
    public void Nothing_to_report_gives_no_notice()
    {
        Assert.Equal(string.Empty, PromptLoadCoordinator.DescribeVersionReport(PromptVersionReport.Empty));
        Assert.False(_vm.HasVersionNotice);
    }

    [Fact]
    public void The_notice_names_unedited_prompts_by_count_and_conflicts_by_id()
    {
        var report = Report(outdated: ["a.one", "a.two"], conflicts: ["task.planning.rules"]);

        Assert.Equal(
            "This version changed 3 prompts. 2 you have not edited: Update unedited prompts replaces them. " +
            "1 you edited (task.planning.rules): compare it with the shipped file and edit it, or keep yours.",
            PromptLoadCoordinator.DescribeVersionReport(report));
    }

    [Fact]
    public void The_notice_says_when_edits_cannot_be_told_apart_and_counts_added_prompts()
    {
        var report = Report(unrecorded: ["a.one"], added: ["a.new"]);

        Assert.Equal(
            "A shipped version is missing from the record for 1 prompt (a.one). Update preserves your text. " +
            "Compare it with the shipped file or keep yours. 1 new prompt is added by Update.",
            PromptLoadCoordinator.DescribeVersionReport(report));
    }

    [Fact]
    public void The_notice_lists_at_most_five_conflicts()
    {
        var report = Report(conflicts: ["c.1", "c.2", "c.3", "c.4", "c.5", "c.6", "c.7"]);

        string notice = PromptLoadCoordinator.DescribeVersionReport(report);

        Assert.Contains("7 you edited (c.1, c.2, c.3, c.4, c.5, +2 more): compare them", notice);
        Assert.DoesNotContain("c.6", notice);
    }

    [Fact]
    public async Task Declining_the_update_changes_nothing()
    {
        await ReloadWithOutdatedPromptAsync();
        _dialogs.ConfirmAnswer = false;

        await _vm.UpdatePromptsAsync(CancellationToken.None);

        Assert.Equal(1, _dialogs.ConfirmCount);
        Assert.Equal(PromptsSettingsSectionViewModel.UpdateConfirmMessage(1), _dialogs.LastConfirmMessage);
        Assert.Contains("My own line.", File.ReadAllText(AskPath));
        Assert.Single(Directory.GetDirectories(_root));
        Assert.True(_vm.HasVersionNotice);
    }

    [Fact]
    public async Task Confirmed_update_backs_up_replaces_the_prompt_reloads_and_clears_the_notice()
    {
        await ReloadWithOutdatedPromptAsync();
        _dialogs.ConfirmAnswer = true;

        await _vm.UpdatePromptsAsync(CancellationToken.None);

        string backup = Path.Combine(_root, "prompts.bak-20261117-093000");
        Assert.Contains("My own line.", File.ReadAllText(Path.Combine(backup, PromptDefinitions.AskFile)));
        Assert.DoesNotContain("My own line.", File.ReadAllText(AskPath));
        Assert.False(_vm.HasVersionNotice);
        Assert.Equal(string.Empty, _vm.VersionNotice);
        Assert.Contains(backup, _vm.StatusText);
    }

    [Fact]
    public async Task Keep_clears_the_notice_and_leaves_the_files()
    {
        await ReloadWithOutdatedPromptAsync();

        _vm.KeepPrompts();

        Assert.False(_vm.HasVersionNotice);
        Assert.Contains("My own line.", File.ReadAllText(AskPath));
        Assert.Single(Directory.GetDirectories(_root));
        Assert.StartsWith("Kept your prompts", _vm.StatusText);
        Assert.Equal(0, _dialogs.ConfirmCount);
    }

    [Fact]
    public async Task While_an_update_waits_for_its_confirmation_the_other_prompt_buttons_do_nothing()
    {
        await ReloadWithOutdatedPromptAsync();
        var gate = new TaskCompletionSource<bool>();
        _dialogs.ConfirmGate = gate;

        var update = _vm.UpdatePromptsAsync(CancellationToken.None);
        _vm.KeepPrompts();
        await _vm.ResetPromptsAsync(CancellationToken.None);
        await _vm.UpdatePromptsAsync(CancellationToken.None);
        gate.SetResult(false);
        await update;

        Assert.Equal(1, _dialogs.ConfirmCount);
        Assert.True(_vm.HasVersionNotice); // Keep did not run
        Assert.Contains("My own line.", File.ReadAllText(AskPath));
    }

    private sealed class Dialogs : IUserConfirmationService
    {
        public bool ConfirmAnswer { get; set; }
        public int ConfirmCount { get; private set; }
        public string? LastConfirmMessage { get; private set; }
        public TaskCompletionSource<bool>? ConfirmGate { get; set; }
        public int? Choice { get; set; }

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default)
        {
            ConfirmCount++;
            LastConfirmMessage = message;
            return ConfirmGate?.Task ?? Task.FromResult(ConfirmAnswer);
        }

        public Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> choices, CancellationToken ct = default) =>
            Task.FromResult(Choice ?? throw new InvalidOperationException($"Unexpected dialog: {message}"));
    }

    private sealed class FolderOpener : IExternalBrowserService
    {
        public string? OpenedFolder { get; private set; }

        public void OpenUrl(string url) => throw new NotSupportedException();

        public void OpenDocument(string path) => throw new NotSupportedException();

        public void OpenFolder(string path) => OpenedFolder = path;
    }
}
