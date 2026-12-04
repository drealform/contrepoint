using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Prompts;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Services;
using Xunit;

namespace WonderBuild.Presentation.Tests.Services;

public sealed class PromptLoadCoordinatorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wb-prompt-load-" + Guid.NewGuid().ToString("N"));
    private readonly string _userFolder;
    private readonly PromptCatalogService _catalog;
    private readonly ScriptedDialogs _dialogs = new();
    private readonly FolderOpener _shell = new();
    private readonly PromptLoadCoordinator _loader;

    public PromptLoadCoordinatorTests()
    {
        _userFolder = Path.Combine(_root, "prompts");
        Directory.CreateDirectory(_root);
        _catalog = new PromptCatalogService(PromptCatalogService.BinDefaultsFolder, _userFolder);
        _loader = new PromptLoadCoordinator(_catalog, _dialogs, _shell);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static string AskId => PromptDefinitions.All.First(d => d.FileName == PromptDefinitions.AskFile).Id;

    private string AskPath => Path.Combine(_userFolder, PromptDefinitions.AskFile);

    private async Task BreakAskFileAsync()
    {
        Assert.True(await _loader.LoadAsync(CancellationToken.None)); // first run copies the defaults
        File.WriteAllText(AskPath, "[----- " + AskId + " -----]\n");
    }

    private void FixAskFile() =>
        File.Copy(Path.Combine(PromptCatalogService.BinDefaultsFolder, PromptDefinitions.AskFile), AskPath, overwrite: true);

    [Fact]
    public async Task Without_problems_the_prompts_load_and_no_dialog_shows()
    {
        Assert.True(await _loader.LoadAsync(CancellationToken.None));

        Assert.True(_catalog.IsLoaded);
        Assert.Empty(_dialogs.Messages);
    }

    [Fact]
    public async Task Use_defaults_applies_the_default_text_for_the_faulty_prompt_and_leaves_the_file()
    {
        await BreakAskFileAsync();
        _dialogs.Answers.Enqueue(() => PromptLoadCoordinator.UseDefaultsChoice);

        Assert.True(await _loader.LoadAsync(CancellationToken.None));

        Assert.Single(_dialogs.Messages);
        Assert.Contains(PromptDefinitions.AskFile, _dialogs.Messages[0]);
        Assert.Equal(PromptCatalogService.LoadDefaults(userFolder: _userFolder).Get(AskId), _catalog.Get(AskId));
        Assert.Equal("[----- " + AskId + " -----]\n", File.ReadAllText(AskPath));
    }

    [Fact]
    public async Task Reload_reads_the_folder_again_and_succeeds_once_the_file_is_fixed()
    {
        await BreakAskFileAsync();
        _dialogs.Answers.Enqueue(() => PromptLoadCoordinator.ReloadChoice); // still broken: asks again
        _dialogs.Answers.Enqueue(() =>
        {
            FixAskFile();
            return PromptLoadCoordinator.ReloadChoice;
        });

        Assert.True(await _loader.LoadAsync(CancellationToken.None));

        Assert.Equal(2, _dialogs.Messages.Count);
        Assert.True(_catalog.IsLoaded);
    }

    [Fact]
    public async Task Quit_returns_false()
    {
        Directory.CreateDirectory(_userFolder);
        File.WriteAllText(AskPath, "[----- " + PromptIds.AskQuickInstruction + " -----]\nA.\n[----- " + PromptIds.AskQuickInstruction + " -----]\nB.\n"); // a duplicate id: a missing one is no problem
        _dialogs.Answers.Enqueue(() => PromptLoadCoordinator.QuitChoice);

        Assert.False(await _loader.LoadAsync(CancellationToken.None));

        Assert.False(_catalog.IsLoaded);
        Assert.Equal(PromptLoadCoordinator.Choices, _dialogs.LastChoices);
    }

    [Fact]
    public void LoadUnattended_with_problems_throws_with_the_problem_list()
    {
        Directory.CreateDirectory(_userFolder);
        File.WriteAllText(AskPath, "[----- " + PromptIds.AskQuickInstruction + " -----]\nA.\n[----- " + PromptIds.AskQuickInstruction + " -----]\nB.\n"); // a duplicate id: a missing one is no problem

        var ex = Assert.Throws<InvalidOperationException>(() => _loader.LoadUnattended());

        Assert.Contains($"{PromptDefinitions.AskFile} {PromptIds.AskQuickInstruction}", ex.Message); // the duplicate id
        Assert.DoesNotContain(PromptDefinitions.SystemFile, ex.Message); // missing files are copied in, not reported
        Assert.False(_catalog.IsLoaded);
    }

    // --- Version dialog ---

    private static string LastAskId => PromptDefinitions.All.Last(d => d.FileName == PromptDefinitions.AskFile).Id;

    private static string DefaultText(string id) => PromptCatalogService.LoadDefaults(userFolder: Path.GetTempPath()).Get(id);

    private int BackupCount => Directory.GetDirectories(_root).Length - 1;

    private void WriteUserPromptVariant(bool recordAsShipped = false)
    {
        Directory.CreateDirectory(_userFolder);
        foreach (string file in PromptDefinitions.FileNames)
        {
            File.Copy(Path.Combine(PromptCatalogService.BinDefaultsFolder, file), Path.Combine(_userFolder, file));
        }
        File.AppendAllText(AskPath, "\nMy own line.");
        if (recordAsShipped)
        {
            var previous = new PromptCatalogService(_userFolder, _userFolder);
            previous.CheckVersions(previous.LoadFromUserFolder());
        }
    }

    /// <summary>The ask file's last prompt edited after a load, with a record that differs from both texts: a conflict.</summary>
    private async Task WriteConflictAsync()
    {
        Assert.True(await _loader.LoadAsync(CancellationToken.None)); // first run: copies the defaults and records them
        File.AppendAllText(AskPath, "\nMy own line.");
        string sidecar = Path.Combine(_userFolder, ".shipped.json");
        string json = File.ReadAllText(sidecar);
        string recorded = System.Text.RegularExpressions.Regex.Match(json, "\"" + LastAskId.Replace(".", "\\.") + "\": \"([0-9a-f]{64})\"").Groups[1].Value;
        Assert.Equal(64, recorded.Length);
        File.WriteAllText(sidecar, json.Replace(recorded, new string('a', 64), StringComparison.Ordinal));
    }

    [Fact]
    public async Task No_version_dialog_when_nothing_changed()
    {
        Assert.True(await _loader.LoadAsync(CancellationToken.None));
        Assert.True(await _loader.LoadAsync(CancellationToken.None));

        Assert.Empty(_dialogs.Messages);
        Assert.False(_loader.LastVersionReport.HasChanges);
    }

    [Fact]
    public async Task Unedited_prompts_are_backed_up_and_updated_without_a_dialog()
    {
        WriteUserPromptVariant(recordAsShipped: true);

        Assert.True(await _loader.LoadAsync(CancellationToken.None));

        Assert.Empty(_dialogs.Messages);
        Assert.DoesNotContain("My own line.", File.ReadAllText(AskPath));
        Assert.Equal(1, BackupCount);
        Assert.Equal(DefaultText(LastAskId), _catalog.Get(LastAskId));
        Assert.False(_loader.LastVersionReport.HasChanges);
    }

    [Fact]
    public async Task Keep_acknowledges_the_changes_and_writes_no_prompt_file()
    {
        WriteUserPromptVariant();
        _dialogs.Answers.Enqueue(() => 0);

        Assert.True(await _loader.LoadAsync(CancellationToken.None));
        Assert.True(await _loader.LoadAsync(CancellationToken.None)); // no second dialog

        Assert.Single(_dialogs.Messages);
        Assert.Equal(new[] { "Keep my versions", "Edit them myself", "Quit" }, _dialogs.LastChoices);
        Assert.Contains($"({LastAskId}). Update preserves your text.", _dialogs.Messages[0]);
        Assert.Contains("My own line.", File.ReadAllText(AskPath));
        Assert.Equal(0, BackupCount);
        Assert.False(_loader.LastVersionReport.HasChanges);
    }

    [Fact]
    public async Task Edit_them_myself_opens_the_folder_writes_nothing_and_asks_again_on_the_next_load()
    {
        WriteUserPromptVariant();
        byte[] before = File.ReadAllBytes(AskPath);
        _dialogs.Answers.Enqueue(() => 1);
        _dialogs.Answers.Enqueue(() => 1);

        Assert.True(await _loader.LoadAsync(CancellationToken.None));
        Assert.Equal(_userFolder, _shell.OpenedFolder);
        Assert.True(await _loader.LoadAsync(CancellationToken.None));

        Assert.Equal(2, _dialogs.Messages.Count);
        Assert.Equal(before, File.ReadAllBytes(AskPath));
        Assert.Equal(0, BackupCount);
        Assert.True(_catalog.IsLoaded);
        Assert.True(_loader.LastVersionReport.HasChanges);
    }

    [Fact]
    public async Task Quit_or_closing_the_version_dialog_returns_false()
    {
        WriteUserPromptVariant();
        _dialogs.Answers.Enqueue(() => PromptLoadCoordinator.VersionChoicesFor(_loader.LastVersionReport).Count - 1);

        Assert.False(await _loader.LoadAsync(CancellationToken.None));

        Assert.Equal("Quit", PromptLoadCoordinator.VersionChoices[^1]);
        Assert.Contains("My own line.", File.ReadAllText(AskPath));
        Assert.Equal(0, BackupCount);
    }

    [Fact]
    public async Task Only_edited_and_changed_prompts_leave_out_Update_and_map_the_choices_by_label()
    {
        await WriteConflictAsync();
        _dialogs.Answers.Enqueue(() => 0); // the first button of this layout: Keep my versions

        Assert.True(await _loader.LoadAsync(CancellationToken.None));

        Assert.Equal(new[] { "Keep my versions", "Edit them myself", "Quit" }, _dialogs.LastChoices);
        Assert.DoesNotContain("Update unedited prompts:", _dialogs.Messages[0]);
        Assert.Contains($"1 you edited ({LastAskId})", _dialogs.Messages[0]);
        Assert.False(_loader.LastVersionReport.HasChanges); // kept
        Assert.Contains("My own line.", File.ReadAllText(AskPath));
    }

    [Fact]
    public async Task A_failed_automatic_update_offers_Update_in_the_dialog_and_a_failed_retry_still_loads()
    {
        // An open FileShare.Read stream blocks the replacement on Windows only; Linux and macOS do not lock files.
        if (!OperatingSystem.IsWindows()) return;
        WriteUserPromptVariant(recordAsShipped: true);
        // Readable, but the updater cannot replace it: the automatic Update and the retry from the dialog both fail.
        using (new FileStream(AskPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            _dialogs.Answers.Enqueue(() => PromptLoadCoordinator.UpdateVersionChoice);

            Assert.True(await _loader.LoadAsync(CancellationToken.None));
        }

        Assert.Single(_dialogs.Messages);
        Assert.Equal(PromptLoadCoordinator.VersionChoices, _dialogs.LastChoices);
        Assert.Contains("Update unedited prompts: back up", _dialogs.Messages[0]);
        Assert.True(_catalog.IsLoaded);
        Assert.Contains("My own line.", File.ReadAllText(AskPath));
    }

    [Fact]
    public async Task Unedited_prompts_update_without_asking_and_the_dialog_shows_only_the_edited_ones()
    {
        await WriteConflictAsync();
        string sidecar = Path.Combine(_userFolder, ".shipped.json");
        string systemId = PromptDefinitions.All.First(d => d.FileName == PromptDefinitions.SystemFile).Id;
        // A prompt missing from its file, recorded with an older shipped text, is added by Update; the conflict stays for the user.
        string systemPath = Path.Combine(_userFolder, PromptDefinitions.SystemFile);
        string system = File.ReadAllText(systemPath);
        int start = system.IndexOf("[----- " + systemId + " -----]", StringComparison.Ordinal);
        int next = system.IndexOf("[-----", start + 1, StringComparison.Ordinal);
        File.WriteAllText(systemPath, system.Remove(start, (next < 0 ? system.Length : next) - start));
        File.WriteAllText(sidecar, System.Text.RegularExpressions.Regex.Replace(
            File.ReadAllText(sidecar), "(\"" + systemId.Replace(".", "\\.") + "\": \")[0-9a-f]{64}", "${1}" + new string('b', 64)));
        _dialogs.Answers.Enqueue(() => 0); // Keep my versions

        Assert.True(await _loader.LoadAsync(CancellationToken.None));

        Assert.Single(_dialogs.Messages);
        Assert.Equal(new[] { "Keep my versions", "Edit them myself", "Quit" }, _dialogs.LastChoices);
        Assert.Contains($"1 you edited ({LastAskId})", _dialogs.Messages[0]);
        Assert.DoesNotContain("new prompt", _dialogs.Messages[0]);
        Assert.Contains("[----- " + systemId + " -----]", File.ReadAllText(systemPath));
        Assert.Contains("My own line.", File.ReadAllText(AskPath));
        Assert.Equal(1, BackupCount);
    }

    [Fact]
    public void LoadUnattended_never_shows_the_version_dialog()
    {
        WriteUserPromptVariant();

        _loader.LoadUnattended();

        Assert.Empty(_dialogs.Messages);
        Assert.True(_loader.LastVersionReport.HasChanges);
    }

    [Fact]
    public void A_load_checks_the_versions_and_raises_the_change_once()
    {
        Directory.CreateDirectory(_userFolder);
        foreach (string file in PromptDefinitions.FileNames)
        {
            File.Copy(Path.Combine(PromptCatalogService.BinDefaultsFolder, file), Path.Combine(_userFolder, file));
        }
        File.AppendAllText(AskPath, "\nMy own line."); // no record yet: the edit cannot be told from an older shipped text
        int changes = 0;
        _loader.VersionReportChanged += OnChanged;
        try
        {
            _loader.LoadUnattended();
            Assert.NotNull(_loader.LastVersionReport.SidecarWarning);
            _loader.LoadUnattended(); // the record exists now: the warning is gone
            _loader.LoadUnattended(); // the same report: no event

            Assert.Equal(2, changes);
            Assert.Null(_loader.LastVersionReport.SidecarWarning);
            Assert.Empty(_loader.LastVersionReport.Outdated);
            Assert.Single(_loader.LastVersionReport.Unrecorded);

            _loader.KeepCurrent();

            Assert.Equal(3, changes);
            Assert.False(_loader.LastVersionReport.HasChanges);
        }
        finally
        {
            _loader.VersionReportChanged -= OnChanged;
        }

        void OnChanged(object? sender, EventArgs e) => changes++;
    }

    [Fact]
    public void DescribeProblems_lists_up_to_the_limit_then_counts_the_rest()
    {
        Directory.CreateDirectory(_userFolder);
        // Upper-case ids are malformed separators: problems, not the warnings an unused id gives.
        var lines = Enumerable.Range(1, PromptLoadCoordinator.MaxListedProblems + 5).Select(i => $"[----- BAD.P{i} -----]\ntext");
        File.WriteAllText(AskPath, string.Join("\n", lines));
        var result = _catalog.LoadFromUserFolder();
        Assert.True(result.Problems.Count > PromptLoadCoordinator.MaxListedProblems);

        string text = PromptLoadCoordinator.DescribeProblems(result);

        Assert.Equal(PromptLoadCoordinator.MaxListedProblems, text.Split('\n').Count(l => l.StartsWith("• ", StringComparison.Ordinal)));
        Assert.Contains($"+{result.Problems.Count - PromptLoadCoordinator.MaxListedProblems} more", text);
    }

    private sealed class FolderOpener : IExternalBrowserService
    {
        public string? OpenedFolder { get; private set; }

        public void OpenUrl(string url) => throw new NotSupportedException();

        public void OpenDocument(string path) => throw new NotSupportedException();

        public void OpenFolder(string path) => OpenedFolder = path;
    }

    private sealed class ScriptedDialogs : IUserConfirmationService
    {
        public Queue<Func<int>> Answers { get; } = new();

        public List<string> Messages { get; } = new();

        public IReadOnlyList<string>? LastChoices { get; private set; }

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> choices, CancellationToken ct = default)
        {
            Messages.Add(message);
            LastChoices = choices;
            if (Answers.Count == 0) throw new InvalidOperationException($"Unexpected dialog: {message}");
            return Task.FromResult(Answers.Dequeue()());
        }
    }

    [Fact]
    public void A_folder_filled_from_the_defaults_by_this_load_is_new_and_an_existing_one_is_not()
    {
        var first = _catalog.LoadFromUserFolder();
        var second = _catalog.LoadFromUserFolder();

        Assert.True(PromptLoadCoordinator.IsNewFolder(first));
        Assert.False(PromptLoadCoordinator.IsNewFolder(second));
    }

    [Fact]
    public void A_folder_missing_only_some_files_is_not_new()
    {
        _catalog.LoadFromUserFolder();
        File.Delete(Path.Combine(_userFolder, PromptDefinitions.SchemaFile));

        Assert.False(PromptLoadCoordinator.IsNewFolder(_catalog.LoadFromUserFolder()));
    }
}
