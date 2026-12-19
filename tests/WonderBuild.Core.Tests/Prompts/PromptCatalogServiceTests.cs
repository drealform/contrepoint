using WonderBuild.Core.Prompts;

namespace WonderBuild.Core.Tests.Prompts;

public sealed class PromptCatalogServiceTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 17, 9, 30, 0);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "wb-prompts-" + Guid.NewGuid().ToString("N"));
    private readonly string _userFolder;

    public PromptCatalogServiceTests()
    {
        _userFolder = Path.Combine(_root, "prompts");
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private PromptCatalogService Catalog() => new(PromptCatalogService.BinDefaultsFolder, _userFolder, () => Now);

    private void CopyDefaults()
    {
        Directory.CreateDirectory(_userFolder);
        foreach (string file in PromptDefinitions.FileNames)
        {
            File.Copy(Path.Combine(PromptCatalogService.BinDefaultsFolder, file), Path.Combine(_userFolder, file));
        }
    }

    private void Edit(string fileName, string oldText, string newText)
    {
        string path = Path.Combine(_userFolder, fileName);
        string text = File.ReadAllText(path);
        Assert.Contains(oldText, text);
        File.WriteAllText(path, text.Replace(oldText, newText, StringComparison.Ordinal));
    }

    private static readonly IPromptCatalog ShippedCatalog = PromptCatalogService.LoadDefaults(userFolder: Path.GetTempPath());

    private static string Default(string id) => ShippedCatalog.Get(id);

    // --- Defaults ---

    [Fact]
    public void The_shipped_defaults_load_with_no_problems_and_cover_every_definition()
    {
        var result = PromptCatalogService.ReadFolder(PromptCatalogService.BinDefaultsFolder);

        Assert.Empty(result.Problems);
        Assert.Equal(PromptDefinitions.All.Select(d => d.Id).OrderBy(i => i), result.Texts.Keys.OrderBy(i => i));
    }

    [Fact]
    public void LoadDefaults_applies_the_bin_defaults()
    {
        var catalog = PromptCatalogService.LoadDefaults(userFolder: _userFolder);

        Assert.True(catalog.IsLoaded);
        Assert.StartsWith("Expert, pragmatic software engineer.", catalog.Get(PromptIds.SystemInstruction));
        Assert.False(Directory.Exists(_userFolder)); // the user folder is not touched
    }

    [Fact]
    public void Invalid_defaults_are_a_build_defect()
    {
        string defaults = Path.Combine(_root, "defaults");
        Directory.CreateDirectory(defaults);

        Assert.Throws<InvalidOperationException>(() => PromptCatalogService.LoadDefaults(defaults, _userFolder));
    }

    // --- Get / Format ---

    [Fact]
    public void Get_before_anything_is_loaded_throws()
    {
        Assert.Throws<InvalidOperationException>(() => Catalog().Get(PromptIds.SystemInstruction));
    }

    [Fact]
    public void Get_of_an_undefined_id_throws()
    {
        Assert.Throws<KeyNotFoundException>(() => PromptCatalogService.LoadDefaults(userFolder: _userFolder).Get("system.nope"));
    }

    [Fact]
    public void Format_fills_declared_placeholders_and_keeps_other_braces_literal()
    {
        CopyDefaults();
        Edit(PromptDefinitions.SystemFile,
            "OUTPUT: Submit your result by calling the `{tool_name}` tool. Do not answer in plain text.",
            "Call `{tool_name}`; code like { return {value}; } stays, {tool_name} twice.");
        var catalog = Catalog();
        Assert.False(catalog.LoadFromUserFolder().HasProblems);

        string text = catalog.Format(PromptIds.SystemOutputTool, ("tool_name", "submit_{x}"));

        Assert.Equal("Call `submit_{x}`; code like { return {value}; } stays, submit_{x} twice.", text);
    }

    [Fact]
    public void Format_needs_every_declared_placeholder_and_nothing_else()
    {
        var catalog = PromptCatalogService.LoadDefaults(userFolder: _userFolder);

        Assert.Throws<ArgumentException>(() => catalog.Format(PromptIds.PlanRules, ("max_tasks", "8")));
        Assert.Throws<ArgumentException>(() => catalog.Format(PromptIds.SystemOutputTool, ("tool_name", "t"), ("other", "x")));
        Assert.Throws<ArgumentException>(() => catalog.Format(PromptIds.SystemInstruction, ("tool_name", "t")));
    }

    // --- First run ---

    [Fact]
    public void First_run_copies_the_defaults_then_loads_them()
    {
        var catalog = Catalog();
        int reloads = 0;
        catalog.Reloaded += (_, _) => reloads++;

        var result = catalog.LoadFromUserFolder();

        Assert.False(result.HasProblems);
        Assert.True(catalog.IsLoaded);
        Assert.Equal(1, reloads);
        Assert.All(PromptDefinitions.FileNames, f => Assert.True(File.Exists(Path.Combine(_userFolder, f)), f));
    }

    [Fact]
    public void An_empty_user_folder_counts_as_a_first_run()
    {
        Directory.CreateDirectory(_userFolder);

        Assert.False(Catalog().LoadFromUserFolder().HasProblems);
        Assert.True(File.Exists(Path.Combine(_userFolder, PromptDefinitions.PlanFile)));
    }

    [Fact]
    public void The_users_edits_are_loaded()
    {
        CopyDefaults();
        Edit(PromptDefinitions.AskFile, "MODE: Bug Diagnostic Consultation.", "MODE: Bug hunt.");
        var catalog = Catalog();

        catalog.LoadFromUserFolder();

        Assert.StartsWith("MODE: Bug hunt.\n", catalog.Get(PromptIds.AskConsultBug));
    }

    // --- Problems ---

    [Fact]
    public void A_missing_id_uses_the_shipped_text_and_is_a_warning()
    {
        CopyDefaults();
        Edit(PromptDefinitions.PlanFile, "[----- plan.retry -----]", "[----- plan.retry.old -----]");
        Edit(PromptDefinitions.AskFile, "MODE: Bug Diagnostic Consultation.", "MODE: Bug hunt.");
        var catalog = Catalog();

        var result = catalog.LoadFromUserFolder();

        Assert.False(result.HasProblems);
        Assert.Contains(result.Warnings, p => p.Id == PromptIds.PlanRetry && p.FileName == PromptDefinitions.PlanFile && p.Message.Contains("shipped text"));
        Assert.Contains(result.Warnings, p => p.Id == "plan.retry.old" && p.Message.Contains("not used"));
        Assert.True(catalog.IsLoaded);
        Assert.Equal(Default(PromptIds.PlanRetry), catalog.Get(PromptIds.PlanRetry));
        Assert.StartsWith("MODE: Bug hunt.", catalog.Get(PromptIds.AskConsultBug));
    }

    [Fact]
    public void A_prompt_a_release_added_to_an_existing_file_loads_with_no_problems()
    {
        CopyDefaults();
        string path = Path.Combine(_userFolder, PromptDefinitions.AskFile);
        string text = File.ReadAllText(path);
        int start = text.IndexOf("[----- ask.discovery.scope -----]", StringComparison.Ordinal);
        Assert.True(start >= 0);
        int next = text.IndexOf("[-----", start + 1, StringComparison.Ordinal);
        File.WriteAllText(path, next < 0 ? text[..start] : text[..start] + text[next..]);

        var catalog = Catalog();
        var result = catalog.LoadFromUserFolder();

        Assert.False(result.HasProblems);
        Assert.Contains(result.Warnings, p => p.Id == PromptIds.AskDiscoveryScope);
        Assert.Equal(Default(PromptIds.AskDiscoveryScope), catalog.Get(PromptIds.AskDiscoveryScope));
    }

    [Fact]
    public void A_plan_file_from_before_the_task_prompt_choice_loads_with_the_shipped_rules_and_scope()
    {
        CopyDefaults();
        string path = Path.Combine(_userFolder, PromptDefinitions.PlanFile);
        string text = File.ReadAllText(path);
        foreach (string id in new[] { PromptIds.PlanRulesDirection, PromptIds.PlanRulesExact, PromptIds.PlanDiscoveryScope })
        {
            int start = text.IndexOf($"[----- {id} -----]", StringComparison.Ordinal);
            Assert.True(start >= 0, id);
            int next = text.IndexOf("[-----", start + 1, StringComparison.Ordinal);
            text = next < 0 ? text[..start] : text[..start] + text[next..];
        }
        File.WriteAllText(path, text);

        var catalog = Catalog();
        var result = catalog.LoadFromUserFolder();

        Assert.False(result.HasProblems);
        Assert.Equal(
            new[] { PromptIds.PlanDiscoveryScope, PromptIds.PlanRulesDirection, PromptIds.PlanRulesExact },
            result.Warnings.Select(w => w.Id).Where(id => id.StartsWith("plan.", StringComparison.Ordinal)).OrderBy(id => id, StringComparer.Ordinal));
        Assert.Equal(Default(PromptIds.PlanRulesDirection), catalog.Get(PromptIds.PlanRulesDirection));
        Assert.StartsWith("5. DESIGN, NOT IMPLEMENTATION:", catalog.Get(PromptIds.PlanRulesDirection));
        Assert.StartsWith("5. SELF-CONTAINED PROMPTS:", catalog.Get(PromptIds.PlanRulesExact));
        Assert.Contains("never more than 4", catalog.Get(PromptIds.PlanDiscoveryScope));
    }

    [Fact]
    public void An_id_the_app_no_longer_uses_is_a_warning_and_the_prompts_still_load()
    {
        CopyDefaults();
        Edit(PromptDefinitions.PlanFile, "[----- plan.retry -----]", "[----- plan.removed.in.a.release -----]\nOld text.\n\n[----- plan.retry -----]");
        var catalog = Catalog();

        var result = catalog.LoadFromUserFolder();

        Assert.False(result.HasProblems);
        Assert.Contains(result.Warnings, p => p.Id == "plan.removed.in.a.release" && p.FileName == PromptDefinitions.PlanFile);
        Assert.True(catalog.IsLoaded);
    }

    [Fact]
    public void A_duplicate_id_is_reported()
    {
        CopyDefaults();
        File.AppendAllText(Path.Combine(_userFolder, PromptDefinitions.AskFile), "\n[----- ask.consult.quick -----]\nAgain.\n");

        var problem = Assert.Single(Catalog().LoadFromUserFolder().Problems);

        Assert.Equal(PromptIds.AskConsultQuick, problem.Id);
        Assert.Contains("2 times", problem.Message);
    }

    [Fact]
    public void An_id_in_the_wrong_file_is_reported()
    {
        CopyDefaults();
        File.AppendAllText(Path.Combine(_userFolder, PromptDefinitions.AskFile), "\n[----- plan.role -----]\nROLE: x.\n");

        var problem = Assert.Single(Catalog().LoadFromUserFolder().Problems);

        Assert.Equal(PromptIds.PlanRole, problem.Id);
        Assert.Equal(PromptDefinitions.AskFile, problem.FileName);
        Assert.Contains("belongs in plan.md", problem.Message);
    }

    [Fact]
    public void A_missing_file_is_copied_from_the_defaults_and_the_other_files_keep_their_edits()
    {
        CopyDefaults();
        Edit(PromptDefinitions.AskFile, "MODE: Bug Diagnostic Consultation.", "MODE: Bug hunt.");
        File.Delete(Path.Combine(_userFolder, PromptDefinitions.SchemaFile));
        var catalog = Catalog();

        var result = catalog.LoadFromUserFolder();

        Assert.False(result.HasProblems);
        Assert.Equal(new[] { PromptDefinitions.SchemaFile }, result.AddedFiles);
        Assert.True(File.Exists(Path.Combine(_userFolder, PromptDefinitions.SchemaFile)));
        Assert.StartsWith("MODE: Bug hunt.", catalog.Get(PromptIds.AskConsultBug));
    }

    [Fact]
    public void An_existing_file_is_never_overwritten_even_when_it_lacks_a_prompt()
    {
        CopyDefaults();
        Edit(PromptDefinitions.PlanFile, "[----- plan.retry -----]", "[----- plan.retry.old -----]");
        string before = File.ReadAllText(Path.Combine(_userFolder, PromptDefinitions.PlanFile));

        var result = Catalog().LoadFromUserFolder();

        Assert.Empty(result.AddedFiles);
        Assert.Contains(result.Warnings, p => p.Id == PromptIds.PlanRetry);
        Assert.Equal(before, File.ReadAllText(Path.Combine(_userFolder, PromptDefinitions.PlanFile)));
    }

    [Fact]
    public void An_empty_prompt_is_reported()
    {
        CopyDefaults();
        Edit(PromptDefinitions.SystemFile, "OUTPUT: Respond with only the JSON object matching this JSON Schema, no other text.", "   ");

        var problem = Assert.Single(Catalog().LoadFromUserFolder().Problems);

        Assert.Equal(PromptIds.SystemOutputJson, problem.Id);
        Assert.Contains("empty", problem.Message);
    }

    [Fact]
    public void A_prompt_without_its_placeholder_is_reported()
    {
        CopyDefaults();
        Edit(PromptDefinitions.PlanFile, "at most {max_files_per_task}; split", "at most five; split");

        var problem = Assert.Single(Catalog().LoadFromUserFolder().Problems);

        Assert.Equal(PromptIds.PlanRules, problem.Id);
        Assert.Contains("{max_files_per_task}", problem.Message);
    }

    // --- Apply with defaults for problems ---

    [Fact]
    public void ApplyWithDefaultsForProblems_keeps_valid_edits_and_uses_defaults_for_the_rest()
    {
        CopyDefaults();
        Edit(PromptDefinitions.AskFile, "MODE: Bug Diagnostic Consultation.", "MODE: Bug hunt.");
        Edit(PromptDefinitions.PlanFile, "at most {max_files_per_task}; split", "at most five; split");
        Edit(PromptDefinitions.SystemFile, "OUTPUT: Respond with only the JSON object matching this JSON Schema, no other text.", "   ");
        var catalog = Catalog();
        var result = catalog.LoadFromUserFolder();
        Assert.Equal(2, result.Problems.Count);
        int reloads = 0;
        catalog.Reloaded += (_, _) => reloads++;

        catalog.ApplyWithDefaultsForProblems(result);

        Assert.Equal(1, reloads);
        Assert.StartsWith("MODE: Bug hunt.", catalog.Get(PromptIds.AskConsultBug));
        Assert.Equal(Default(PromptIds.PlanRules), catalog.Get(PromptIds.PlanRules));
        Assert.Equal(Default(PromptIds.SystemOutputJson), catalog.Get(PromptIds.SystemOutputJson));
    }

    // --- Reset ---

    [Fact]
    public void ResetToDefaults_backs_up_the_folder_and_restores_the_defaults()
    {
        CopyDefaults();
        Edit(PromptDefinitions.AskFile, "MODE: Bug Diagnostic Consultation.", "MODE: Bug hunt.");
        var catalog = Catalog();

        string? backup = catalog.ResetToDefaults();

        Assert.NotNull(backup);
        Assert.Equal(Path.Combine(_root, "prompts.bak-20261117-093000"), backup);
        Assert.Contains("MODE: Bug hunt.", File.ReadAllText(Path.Combine(backup, PromptDefinitions.AskFile)));
        Assert.Equal(
            File.ReadAllText(Path.Combine(PromptCatalogService.BinDefaultsFolder, PromptDefinitions.AskFile)),
            File.ReadAllText(Path.Combine(_userFolder, PromptDefinitions.AskFile)));
        Assert.False(catalog.IsLoaded); // reset does not load
    }

    [Fact]
    public void ResetToDefaults_adds_a_counter_when_the_backup_name_is_taken()
    {
        CopyDefaults();
        var catalog = Catalog();

        string? first = catalog.ResetToDefaults();
        string? second = catalog.ResetToDefaults();
        string? third = catalog.ResetToDefaults();

        Assert.Equal(Path.Combine(_root, "prompts.bak-20261117-093000"), first);
        Assert.Equal(Path.Combine(_root, "prompts.bak-20261117-093000-2"), second);
        Assert.Equal(Path.Combine(_root, "prompts.bak-20261117-093000-3"), third);
    }

    [Fact]
    public void ResetToDefaults_without_a_user_folder_copies_the_defaults_and_backs_up_nothing()
    {
        var catalog = Catalog();

        string? backup = catalog.ResetToDefaults();

        Assert.Null(backup);
        Assert.Equal(new[] { "prompts" }, Directory.GetFileSystemEntries(_root).Select(Path.GetFileName));
        foreach (string file in PromptDefinitions.FileNames)
        {
            Assert.Equal(
                File.ReadAllText(Path.Combine(PromptCatalogService.BinDefaultsFolder, file)),
                File.ReadAllText(Path.Combine(_userFolder, file)));
        }
        Assert.False(catalog.IsLoaded);
    }

    [Fact]
    public void ResetToDefaults_copies_the_folder_so_an_open_handle_inside_it_does_not_block_the_reset()
    {
        CopyDefaults();
        Directory.CreateDirectory(Path.Combine(_userFolder, "notes"));
        string note = Path.Combine(_userFolder, "notes", "mine.txt");
        File.WriteAllText(note, "keep me");
        var catalog = Catalog();

        string? backup;
        // An open handle without delete sharing makes Directory.Move fail on Windows (as Explorer or an editor can).
        using (new FileStream(note, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            backup = catalog.ResetToDefaults();
        }

        Assert.NotNull(backup);
        Assert.Equal("keep me", File.ReadAllText(Path.Combine(backup, "notes", "mine.txt")));
        Assert.True(File.Exists(note));
        foreach (string file in PromptDefinitions.FileNames)
        {
            Assert.True(File.Exists(Path.Combine(backup, file)));
            Assert.Equal(
                File.ReadAllText(Path.Combine(PromptCatalogService.BinDefaultsFolder, file)),
                File.ReadAllText(Path.Combine(_userFolder, file)));
        }
    }
}
