using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Core.Tests.Prompts;

public sealed class PromptVersionCheckTests : IDisposable
{
    private const string RoleOld = "ROLE: Plan design.";
    private const string RoleNew = "ROLE: Plan design, shipped in a newer version.";
    private const string RulesOld = "Break the user's goal into a plan of small tasks; write no code. The key files' outlines, and any file shown in full, are the design to fit, not code to change.";
    private const string QuickOld = "MODE: QUICK.";

    private static readonly DateTime Now = new(2026, 11, 18, 10, 0, 0);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "wb-prompt-versions-" + Guid.NewGuid().ToString("N"));
    private readonly string _userFolder;
    private string _defaults = PromptCatalogService.BinDefaultsFolder;

    public PromptVersionCheckTests()
    {
        _userFolder = Path.Combine(_root, "prompts");
    }

    private string EnsureMutableDefaults()
    {
        if (string.Equals(_defaults, PromptCatalogService.BinDefaultsFolder, StringComparison.Ordinal))
        {
            string copy = Path.Combine(_root, "defaults");
            Directory.CreateDirectory(copy);
            foreach (string file in PromptDefinitions.FileNames)
            {
                File.Copy(Path.Combine(PromptCatalogService.BinDefaultsFolder, file), Path.Combine(copy, file));
            }
            _defaults = copy;
        }
        return _defaults;
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string PlanPath => Path.Combine(_userFolder, PromptDefinitions.PlanFile);

    private string SidecarPath => Path.Combine(_userFolder, ".shipped.json");

    private PromptCatalogService Catalog() => new(_defaults, _userFolder, () => Now);

    private PromptVersionReport LoadAndCheck(PromptCatalogService? catalog = null)
    {
        catalog ??= Catalog();
        var result = catalog.LoadFromUserFolder();
        Assert.False(result.HasProblems);
        return catalog.CheckVersions(result);
    }

    private void CopyDefaultsToUser()
    {
        Directory.CreateDirectory(_userFolder);
        foreach (string file in PromptDefinitions.FileNames)
        {
            File.Copy(Path.Combine(_defaults, file), Path.Combine(_userFolder, file));
        }
    }

    private static void Replace(string path, string oldText, string newText)
    {
        string text = File.ReadAllText(path);
        Assert.Contains(oldText, text);
        File.WriteAllText(path, text.Replace(oldText, newText, StringComparison.Ordinal));
    }

    private void ChangeShipped(string oldText, string newText) => Replace(Path.Combine(EnsureMutableDefaults(), PromptDefinitions.PlanFile), oldText, newText);

    private void EditUser(string oldText, string newText) => Replace(PlanPath, oldText, newText);

    private void RemoveUserSection(string id)
    {
        string text = File.ReadAllText(PlanPath);
        int start = text.IndexOf($"[----- {id} -----]", StringComparison.Ordinal);
        Assert.True(start >= 0);
        int next = text.IndexOf("[-----", start + 1, StringComparison.Ordinal);
        File.WriteAllText(PlanPath, next < 0 ? text[..start] : text[..start] + text[next..]);
    }

    private Dictionary<string, string> SidecarPrompts()
    {
        using var json = JsonDocument.Parse(File.ReadAllText(SidecarPath));
        Assert.Equal(1, json.RootElement.GetProperty("version").GetInt32());
        return json.RootElement.GetProperty("prompts").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
    }

    private static string Hash(string text) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static string ShippedText(string defaults, string id) => PromptCatalogService.LoadDefaults(defaults, Path.GetTempPath()).Get(id);

    // --- Classification table ---

    [Theory]
    [InlineData(null, "S", null, "Added")]
    [InlineData(null, "S", "S", "Acknowledged")]
    [InlineData(null, "S", "X", "Added")]
    [InlineData("S", "S", null, "UpToDate")]
    [InlineData("S", "S", "X", "UpToDate")]
    [InlineData("U", "S", null, "Unrecorded")]
    [InlineData("U", "S", "U", "Outdated")]
    [InlineData("U", "S", "S", "Edited")]
    [InlineData("U", "S", "X", "Conflict")]
    public void Classify_follows_the_table(string? user, string shipped, string? baseText, string expected)
    {
        var state = PromptVersionCheck.Classify(user, shipped, baseText == null ? null : Hash(baseText));

        Assert.Equal(expected, state.ToString());
    }

    [Fact]
    public void First_run_reports_nothing_and_records_every_shipped_prompt()
    {
        var report = LoadAndCheck();

        Assert.False(report.HasChanges);
        Assert.NotNull(report.SidecarWarning); // there was no record yet
        var prompts = SidecarPrompts();
        Assert.Equal(PromptDefinitions.All.Select(d => d.Id).OrderBy(i => i, StringComparer.Ordinal), prompts.Keys);
        Assert.Equal(Hash(ShippedText(_defaults, PromptIds.PlanRole)), prompts[PromptIds.PlanRole]);
    }

    [Fact]
    public void Up_to_date_prompts_self_heal_the_record_and_an_unchanged_record_is_not_rewritten()
    {
        CopyDefaultsToUser();

        Assert.False(LoadAndCheck().HasChanges);
        Assert.True(File.Exists(SidecarPath));
        var old = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(SidecarPath, old);

        var again = LoadAndCheck();

        Assert.False(again.HasChanges);
        Assert.Null(again.SidecarWarning);
        Assert.Equal(old, File.GetLastWriteTimeUtc(SidecarPath));
        Assert.False(File.Exists(SidecarPath + ".tmp"));
    }

    [Fact]
    public void A_changed_prompt_without_a_record_is_reported_for_review()
    {
        CopyDefaultsToUser();
        ChangeShipped(RoleOld, RoleNew);

        var report = LoadAndCheck();

        Assert.Empty(report.Outdated);
        Assert.Equal([PromptIds.PlanRole], report.Unrecorded);
        Assert.Equal(0, report.UpdatableCount);
        Assert.True(report.HasChanges);
        Assert.Empty(report.Conflicts);
        Assert.NotNull(report.SidecarWarning);
    }

    [Fact]
    public void An_unedited_prompt_whose_shipped_text_changed_is_outdated()
    {
        LoadAndCheck();
        ChangeShipped(RoleOld, RoleNew);

        var report = LoadAndCheck();

        Assert.Equal([PromptIds.PlanRole], report.Outdated);
        Assert.Empty(report.Unrecorded);
        Assert.Null(report.SidecarWarning);
    }

    [Fact]
    public void A_users_edit_of_an_unchanged_prompt_is_silent()
    {
        LoadAndCheck();
        EditUser(RoleOld, "ROLE: My own planner.");

        Assert.False(LoadAndCheck().HasChanges);
    }

    [Fact]
    public void A_users_edit_of_a_changed_prompt_is_a_conflict()
    {
        LoadAndCheck();
        EditUser(RoleOld, "ROLE: My own planner.");
        ChangeShipped(RoleOld, RoleNew);

        var report = LoadAndCheck();

        Assert.Equal([PromptIds.PlanRole], report.Conflicts);
        Assert.Empty(report.Outdated);
    }

    [Fact]
    public void A_prompt_missing_from_the_users_file_is_added_until_kept()
    {
        CopyDefaultsToUser();
        RemoveUserSection(PromptIds.PlanRetry);

        Assert.Equal([PromptIds.PlanRetry], LoadAndCheck().Added);

        var kept = Catalog().KeepCurrent();

        Assert.False(kept.HasChanges); // acknowledged
        Assert.False(LoadAndCheck().HasChanges);
        Assert.DoesNotContain("[----- plan.retry -----]", File.ReadAllText(PlanPath));
    }

    [Fact]
    public void Line_ends_a_BOM_and_outer_blank_lines_are_not_edits()
    {
        LoadAndCheck();
        string text = File.ReadAllText(PlanPath).Replace(RoleOld, "\n\n" + RoleOld + "\n\n", StringComparison.Ordinal);
        File.WriteAllText(PlanPath, text.Replace("\r\n", "\n").Replace("\n", "\r\n"), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var report = LoadAndCheck();

        Assert.False(report.HasChanges);
        Assert.Null(report.SidecarWarning);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("{ \"version\": 2, \"prompts\": {} }")]
    [InlineData("{ \"version\": 1, \"prompts\": { \"plan.role\": \"XYZ\" } }")]
    public void An_unreadable_record_counts_as_missing_with_a_warning(string content)
    {
        LoadAndCheck();
        File.WriteAllText(SidecarPath, content);
        ChangeShipped(RoleOld, RoleNew);

        var report = LoadAndCheck();

        Assert.NotNull(report.SidecarWarning);
        Assert.Equal([PromptIds.PlanRole], report.Unrecorded);
        Assert.Equal(PromptDefinitions.All.Count - 1, SidecarPrompts().Count);
    }

    [Fact]
    public void The_record_is_written_atomically_without_ids_the_app_does_not_define()
    {
        LoadAndCheck();
        string json = File.ReadAllText(SidecarPath).Replace("\"prompts\": {", "\"prompts\": {\n    \"plan.removed\": \"" + new string('a', 64) + "\",", StringComparison.Ordinal);
        File.WriteAllText(SidecarPath, json);
        Assert.Contains("plan.removed", File.ReadAllText(SidecarPath));

        var report = LoadAndCheck();

        Assert.Null(report.SidecarWarning);
        Assert.DoesNotContain("plan.removed", SidecarPrompts().Keys);
        Assert.Equal(PromptDefinitions.All.Count, SidecarPrompts().Count);
        Assert.False(File.Exists(SidecarPath + ".tmp"));
    }

    [Fact]
    public void A_file_with_a_problem_is_skipped_and_never_rewritten()
    {
        LoadAndCheck();
        ChangeShipped(RoleOld, RoleNew);
        EditUser("[----- plan.retry -----]", "[----- plan.role -----]\nDuplicate.\n\n[----- plan.retry -----]");
        byte[] before = File.ReadAllBytes(PlanPath);
        var catalog = Catalog();

        var result = catalog.LoadFromUserFolder();
        Assert.True(result.HasProblems);
        catalog.ApplyWithDefaultsForProblems(result);
        var report = catalog.CheckVersions(result);
        var update = catalog.UpdateUnedited();

        Assert.False(report.HasChanges);
        Assert.Equal(0, update.WrittenCount);
        Assert.Null(update.BackupPath);
        Assert.Equal(before, File.ReadAllBytes(PlanPath));
    }

    // --- Update / Keep ---

    [Fact]
    public void Update_preserves_an_unrecorded_prompt_when_adding_a_missing_prompt_in_the_same_file()
    {
        CopyDefaultsToUser();
        EditUser(RoleOld, "My planning role.");
        RemoveUserSection(PromptIds.PlanRetry);
        var catalog = Catalog();
        var report = LoadAndCheck(catalog);
        Assert.Equal(1, report.UpdatableCount);
        Assert.Equal([PromptIds.PlanRole], report.Unrecorded);

        var update = catalog.UpdateUnedited();
        var reloaded = Catalog();
        var after = LoadAndCheck(reloaded);

        Assert.Equal(0, update.ReplacedCount);
        Assert.Equal(1, update.AddedCount);
        Assert.Empty(after.Added);
        Assert.Equal([PromptIds.PlanRole], after.Unrecorded);
        Assert.Equal("My planning role.", reloaded.Get(PromptIds.PlanRole));
        Assert.False(SidecarPrompts().ContainsKey(PromptIds.PlanRole));
    }

    [Fact]
    public void Update_rewrites_only_outdated_bodies_inserts_added_prompts_and_keeps_the_rest_byte_identical()
    {
        CopyDefaultsToUser();
        RemoveUserSection(PromptIds.PlanRevisionIntro);
        RemoveUserSection(PromptIds.PlanRetry);
        Assert.Equal([PromptIds.PlanRevisionIntro, PromptIds.PlanRetry], LoadAndCheck().Added);

        EditUser("WonderBuild prompts: Plan mode", "My plan prompts");
        EditUser(QuickOld, "MODE: QUICK, my way.");
        EditUser(RulesOld, "My rules.");
        ChangeShipped(RoleOld, RoleNew);
        ChangeShipped(RulesOld, "Shipped rules, changed.");
        string crlf = File.ReadAllText(PlanPath).Replace("\r\n", "\n").Replace("\n", "\r\n");
        File.WriteAllText(PlanPath, crlf, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        byte[] original = File.ReadAllBytes(PlanPath);

        var catalog = Catalog();
        var report = LoadAndCheck(catalog);
        Assert.Equal([PromptIds.PlanRole], report.Outdated);
        Assert.Equal([PromptIds.PlanRules], report.Conflicts);
        Assert.Equal(3, report.UpdatableCount);

        var update = catalog.UpdateUnedited();

        Assert.Equal(1, update.ReplacedCount);
        Assert.Equal(2, update.AddedCount);
        string backup = Path.Combine(_root, "prompts.bak-20261118-100000");
        Assert.Equal(backup, update.BackupPath);
        Assert.Equal(original, File.ReadAllBytes(Path.Combine(backup, PromptDefinitions.PlanFile)));

        byte[] bytes = File.ReadAllBytes(PlanPath);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        string after = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        string before = Encoding.UTF8.GetString(original, 3, original.Length - 3);
        Assert.DoesNotMatch(new Regex("(?<!\r)\n"), after);
        Assert.StartsWith(before[..before.IndexOf("[----- plan.role", StringComparison.Ordinal)], after); // header
        int quick = before.IndexOf("[----- plan.quick", StringComparison.Ordinal);
        string editedAndConflict = before[quick..before.IndexOf("[----- plan.revision.pinned", StringComparison.Ordinal)];
        Assert.Contains(editedAndConflict, after);
        Assert.Contains("[----- plan.role -----]\r\n" + RoleNew + "\r\n\r\n[----- plan.quick -----]", after);
        Assert.Contains("\r\n\r\n[----- plan.revision.intro -----]\r\n", after);
        Assert.Contains("[----- plan.revision.intro -----]", after[..after.IndexOf("[----- plan.revision.pinned", StringComparison.Ordinal)]);
        Assert.EndsWith("[----- plan.retry -----]\r\n" + ShippedText(_defaults, PromptIds.PlanRetry).Replace("\n", "\r\n") + "\r\n", after);

        var reloaded = Catalog();
        var next = LoadAndCheck(reloaded);
        Assert.Empty(next.Outdated);
        Assert.Empty(next.Added);
        Assert.Equal([PromptIds.PlanRules], next.Conflicts);
        Assert.Equal(RoleNew, reloaded.Get(PromptIds.PlanRole));
        Assert.Equal(ShippedText(_defaults, PromptIds.PlanRevisionIntro), reloaded.Get(PromptIds.PlanRevisionIntro));
        Assert.Equal("My rules.", reloaded.Get(PromptIds.PlanRules).Split('\n')[0]);
    }

    [Theory]
    [InlineData("utf-16le")]
    [InlineData("utf-16be")]
    [InlineData("utf-32le")]
    public void Update_of_a_file_saved_in_another_encoding_keeps_its_encoding_and_the_users_other_prompts(string encodingName)
    {
        LoadAndCheck();
        EditUser(QuickOld, "MODE: QUICK, my way.");
        ChangeShipped(RoleOld, RoleNew);
        var encoding = Encoding.GetEncoding(encodingName);
        File.WriteAllText(PlanPath, File.ReadAllText(PlanPath), encoding); // with its BOM
        byte[] bom = encoding.GetPreamble();
        var catalog = Catalog();
        Assert.Equal([PromptIds.PlanRole], LoadAndCheck(catalog).Outdated);

        var update = catalog.UpdateUnedited();

        Assert.Equal(1, update.ReplacedCount);
        Assert.Equal(bom, File.ReadAllBytes(PlanPath)[..bom.Length]);
        var reloaded = Catalog();
        var next = LoadAndCheck(reloaded);
        Assert.False(next.HasChanges);
        Assert.Equal(RoleNew, reloaded.Get(PromptIds.PlanRole));
        Assert.StartsWith("MODE: QUICK, my way.", reloaded.Get(PromptIds.PlanQuick));
    }

    [Fact]
    public void Update_of_a_file_that_is_not_valid_utf8_is_refused_and_leaves_it_as_it_was()
    {
        LoadAndCheck();
        ChangeShipped(RoleOld, RoleNew);
        // A Latin-1 'é' (0xE9) in a prompt the update does not touch: not UTF-8.
        string text = File.ReadAllText(PlanPath).Replace(QuickOld, "MODE: QUICK, caf\u00e9.");
        File.WriteAllBytes(PlanPath, Encoding.Latin1.GetBytes(text));
        byte[] before = File.ReadAllBytes(PlanPath);

        var error = Assert.Throws<IOException>(() => Catalog().UpdateUnedited());

        Assert.Contains("not valid", error.Message);
        Assert.Equal(before, File.ReadAllBytes(PlanPath));
    }

    [Fact]
    public void A_rewrite_that_changes_the_header_or_a_line_that_looks_like_a_separator_is_refused()
    {
        const string before = "My header\n\n[----- plan.role -----]\nOld role.\n[--- not a separator\n";
        var role = new HashSet<string>([PromptIds.PlanRole], StringComparer.Ordinal);
        var none = new HashSet<string>(StringComparer.Ordinal);

        PromptFileUpdater.RequireOthersUnchanged("plan.txt", before, before.Replace("Old role.", "New role."), role, none);
        Assert.Throws<IOException>(() =>
            PromptFileUpdater.RequireOthersUnchanged("plan.txt", before, before.Replace("My header", "Other header"), role, none));
    }

    [Fact]
    public void A_rewrite_that_would_change_a_prompt_it_should_leave_alone_is_refused()
    {
        const string before = "[----- plan.role -----]\nOld role.\n\n[----- plan.quick -----]\nMy quick.\n";
        var role = new HashSet<string>([PromptIds.PlanRole], StringComparer.Ordinal);
        var none = new HashSet<string>(StringComparer.Ordinal);

        PromptFileUpdater.RequireOthersUnchanged("plan.txt", before, before.Replace("Old role.", "New role."), role, none);
        Assert.Throws<IOException>(() =>
            PromptFileUpdater.RequireOthersUnchanged("plan.txt", before, before.Replace("My quick.", "Shipped quick."), role, none));
        Assert.Throws<IOException>(() =>
            PromptFileUpdater.RequireOthersUnchanged("plan.txt", before, "[----- plan.quick -----]\nMy quick.\n", role, none));
    }

    [Fact]
    public void After_an_update_without_edits_the_reload_reports_nothing()
    {
        LoadAndCheck();
        ChangeShipped(RoleOld, RoleNew);
        var catalog = Catalog();
        Assert.True(LoadAndCheck(catalog).HasChanges);

        var update = catalog.UpdateUnedited();

        Assert.Equal(1, update.ReplacedCount);
        Assert.Equal(File.ReadAllText(Path.Combine(_defaults, PromptDefinitions.PlanFile)), File.ReadAllText(PlanPath));
        Assert.False(LoadAndCheck().HasChanges);
    }

    [Fact]
    public void Update_with_nothing_to_write_makes_no_backup()
    {
        LoadAndCheck();

        var update = Catalog().UpdateUnedited();

        Assert.Equal(0, update.WrittenCount);
        Assert.Null(update.BackupPath);
        Assert.Equal(["prompts"], Directory.GetDirectories(_root).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void Keep_clears_the_notice_without_touching_the_files()
    {
        LoadAndCheck();
        EditUser(QuickOld, "MODE: QUICK, my way.");
        ChangeShipped(QuickOld, "MODE: QUICK, shipped anew.");
        ChangeShipped(RoleOld, RoleNew);
        Assert.Equal(2, LoadAndCheck().ChangedCount);
        byte[] before = File.ReadAllBytes(PlanPath);

        var kept = Catalog().KeepCurrent();

        Assert.False(kept.HasChanges);
        Assert.False(LoadAndCheck().HasChanges);
        Assert.Equal(before, File.ReadAllBytes(PlanPath));
        Assert.Equal(["defaults", "prompts"], Directory.GetDirectories(_root).Select(Path.GetFileName).Order());
    }
}
