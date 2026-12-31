using WonderBuild.Core.Audio;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.Tests.Configuration;

public sealed class UserSettingsManagerTests : IDisposable
{
    private readonly string _testRoot;
    private readonly UserSettingsManager _manager;

    public UserSettingsManagerTests()
    {
        _testRoot = Path.Combine(Path.GetTempPath(), "WonderBuildTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testRoot);
        _manager = new UserSettingsManager(_testRoot, TestSecretStore.ForThisPlatform());
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_testRoot))
            {
                TestFolders.Delete(_testRoot);
            }
        }
        catch
        {
            // Suppress cleanup errors on test directories
        }
    }

    [Fact]
    public async Task Current_FirstAccessFromManyThreads_CreatesTheFileOnceAndSharesOneObject()
    {
        // First run (no settings file yet): startup reaches Current from several threads at once.
        var start = new TaskCompletionSource();
        var readers = Enumerable.Range(0, 16)
            .Select(_ => Task.Run(async () => { await start.Task; return _manager.Current; }))
            .ToArray();

        start.SetResult();
        var results = await Task.WhenAll(readers);

        Assert.All(results, settings => Assert.Same(results[0], settings));
        Assert.True(File.Exists(Path.Combine(_testRoot, "Contrepoint", "settings.json")));
    }

    [Fact]
    public async Task LoadAsync_WithDamagedFile_KeepsACopyFailsAndRefusesToOverwriteIt()
    {
        string settingsPath = Path.Combine(_testRoot, "Contrepoint", "settings.json");
        const string damaged = "{ \"HistoryMaxSessions\": 500, ";
        await File.WriteAllTextAsync(settingsPath, damaged);

        var load = await Assert.ThrowsAsync<InvalidDataException>(() => _manager.LoadAsync());
        Assert.Contains("settings.corrupt-", load.Message);
        Assert.Single(Directory.GetFiles(Path.Combine(_testRoot, "Contrepoint"), "settings.corrupt-*.json"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => _manager.SaveAsync(new UserSettings()));
        Assert.Equal(damaged, await File.ReadAllTextAsync(settingsPath));
    }

    [Fact]
    public async Task LoadAsync_AfterTheFileIsFixed_LoadsAndSavesAgain()
    {
        string settingsPath = Path.Combine(_testRoot, "Contrepoint", "settings.json");
        await File.WriteAllTextAsync(settingsPath, "not json");
        await Assert.ThrowsAsync<InvalidDataException>(() => _manager.LoadAsync());

        await File.WriteAllTextAsync(settingsPath, "{ \"HistoryMaxSessions\": 500 }");
        var settings = await _manager.LoadAsync();
        await _manager.SaveAsync(settings);

        Assert.Equal(500, settings.HistoryMaxSessions);
    }

    [Fact]
    public void GetProfileApiKey_ReadsTheEnvironmentVariableSettingsNames()
    {
        string profile = "Env Key-Test " + Guid.NewGuid().ToString("N")[..8];
        string variable = ProfileApiKeyNames.Stored(profile);
        Environment.SetEnvironmentVariable(variable, "env-key");
        try
        {
            Assert.Equal(variable, UserSettingsManager.FindSecretEnvironmentVariable(variable));
            Assert.Equal("env-key", _manager.GetProfileApiKey(profile));
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
    }

    [Fact]
    public void ProfileApiKeyNames_ReplaceEveryOtherCharacterAndUseCapitals()
    {
        Assert.Equal(new[] { "CLAUDE_OPUS_4_5_API_KEY", "Claude Opus-4.5_API_KEY" }, ProfileApiKeyNames.For("Claude Opus-4.5"));
    }

    [Fact]
    public async Task SaveAsync_NeverWritesAnApiKeyAndLoadAsyncNeverReadsOne()
    {
        var settings = new UserSettings();
        settings.AgentProfiles.Add(new WonderBuild.Core.Llm.ModelProviderConfig { ProfileName = "P", ApiKey = "sk-should-not-be-saved" });

        await _manager.SaveAsync(settings);

        string path = Path.Combine(_manager.AppFolder, "settings.json");
        string json = await File.ReadAllTextAsync(path);
        Assert.DoesNotContain("sk-should-not-be-saved", json);

        await File.WriteAllTextAsync(path, json.Replace("\"ProfileName\": \"P\"", "\"ProfileName\": \"P\", \"ApiKey\": \"sk-from-an-old-file\""));
        var loaded = await _manager.LoadAsync();
        Assert.Equal(string.Empty, Assert.Single(loaded.AgentProfiles, p => p.ProfileName == "P").ApiKey);
    }

    [Fact]
    public async Task LoadAsync_FileWithTheRemovedPanelWidth_StillLoads()
    {
        // PanelWidth was the docked window's width; docking is gone, but settings files written before still carry it.
        string settingsPath = Path.Combine(_testRoot, "Contrepoint", "settings.json");
        await File.WriteAllTextAsync(settingsPath, "{ \"PanelWidth\": 990, \"HistoryMaxSessions\": 42 }");

        var settings = await _manager.LoadAsync();

        Assert.Equal(42, settings.HistoryMaxSessions);
    }

    [Fact]
    public async Task SaveAsyncAndUpdateAsync_PersistSettingsToFile()
    {
        Assert.NotNull(await _manager.LoadAsync()); // first run: no file yet

        var settings = new UserSettings
        {
            ActiveProfileName = "CustomProfile",
            HistoryMaxSessions = 60,
            CodexZoomScale = 1.30,
            SelectedWorkspaceTabIndex = 1
        };

        await _manager.SaveAsync(settings);

        var reloaded = await _manager.LoadAsync();
        Assert.Equal("CustomProfile", reloaded.ActiveProfileName);
        Assert.Equal(60, reloaded.HistoryMaxSessions);
        Assert.Equal(1.30, reloaded.CodexZoomScale);
        Assert.Equal(1, reloaded.SelectedWorkspaceTabIndex);

        await _manager.UpdateAsync(s => s.HistoryMaxSessions = 52);
        Assert.Equal(52, _manager.Current.HistoryMaxSessions);
        Assert.Equal(52, (await new UserSettingsManager(_testRoot).LoadAsync()).HistoryMaxSessions);
    }

    [Fact]
    public async Task Updates_of_different_fields_made_together_all_land()
    {
        var settings = await _manager.LoadAsync();
        var updates = Enumerable.Range(1, 20).SelectMany(i => new[]
        {
            Task.Run(() => _manager.UpdateAsync(s => s.HistoryMaxSessions = 100 + i)),
            Task.Run(() => _manager.UpdateIfChangedAsync(s => { s.PromptDraft = $"draft {i}"; return true; }, notify: false)),
        });
        var lastTab = Task.Run(() => _manager.UpdateAsync(s => s.SelectedWorkspaceTabIndex = 3));
        await Task.WhenAll(updates.Append(lastTab));

        Assert.Same(settings, _manager.Current); // updated in place: holders of the settings object see the changes
        var reloaded = await new UserSettingsManager(_testRoot).LoadAsync();
        Assert.Equal(_manager.Current.HistoryMaxSessions, reloaded.HistoryMaxSessions);
        Assert.Equal(_manager.Current.PromptDraft, reloaded.PromptDraft);
        Assert.Equal(3, reloaded.SelectedWorkspaceTabIndex);
    }

    [Fact]
    public async Task An_update_that_changes_nothing_writes_nothing()
    {
        await _manager.LoadAsync();
        string settingsPath = Path.Combine(_testRoot, "Contrepoint", "settings.json");
        var writtenAt = File.GetLastWriteTimeUtc(settingsPath);
        bool notified = false;
        _manager.SettingsChanged += _ => notified = true;

        bool written = await _manager.UpdateIfChangedAsync(_ => false, notify: true);

        Assert.False(written);
        Assert.False(notified);
        Assert.Equal(writtenAt, File.GetLastWriteTimeUtc(settingsPath));
    }

    [Fact]
    public async Task Save_ReplacesTheFileWhole_AndWaitsOutAReaderHoldingIt()
    {
        string settingsPath = Path.Combine(_testRoot, "Contrepoint", "settings.json");
        FileStream? reader = null;
        int refused = 0;
        var manager = new UserSettingsManager(_testRoot)
        {
            ReplaceRefused = () => { refused++; reader?.Dispose(); } // the other reader is done once the save met it
        };
        var settings = await manager.LoadAsync();
        settings.HistoryMaxSessions = 77;

        using (reader = new FileStream(settingsPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await manager.SaveAsync(settings);
        }

        if (OperatingSystem.IsWindows()) Assert.True(refused > 0); // elsewhere an open file can be replaced
        Assert.Equal(77, (await new UserSettingsManager(_testRoot).LoadAsync()).HistoryMaxSessions);
        Assert.False(File.Exists(settingsPath + ".tmp"));
    }

    [Fact]
    public async Task KeepProxyChats_IsOffByDefault_AndOnSurvivesASaveAndReload()
    {
        string settingsPath = Path.Combine(_testRoot, "Contrepoint", "settings.json");
        await File.WriteAllTextAsync(settingsPath, """{ "AgentProfiles": [ { "ProfileName": "Older" } ] }""");
        Assert.False(Assert.Single((await _manager.LoadAsync()).AgentProfiles).KeepProxyChats);

        await _manager.SaveAsync(new UserSettings
        {
            AgentProfiles = new List<WonderBuild.Core.Llm.ModelProviderConfig> { new() { ProfileName = "Gateway", KeepProxyChats = true } }
        });

        Assert.Contains("\"KeepProxyChats\": true", await File.ReadAllTextAsync(settingsPath));
        var reloaded = await new UserSettingsManager(_testRoot).LoadAsync();
        Assert.True(Assert.Single(reloaded.AgentProfiles).KeepProxyChats);
    }

    [Fact]
    public async Task LimitFileInventoryToScope_And_StartPlanTasksBeforeApply_AreOnByDefault_AndOffSurvivesASaveAndReload()
    {
        var defaults = await _manager.LoadAsync();
        Assert.True(defaults.LimitFileInventoryToScope);
        Assert.True(defaults.StartPlanTasksBeforeApply);

        await _manager.SaveAsync(new UserSettings { LimitFileInventoryToScope = false, StartPlanTasksBeforeApply = false });

        var reloaded = await new UserSettingsManager(_testRoot).LoadAsync();
        Assert.False(reloaded.LimitFileInventoryToScope);
        Assert.False(reloaded.StartPlanTasksBeforeApply);
    }

    [Fact]
    public async Task FirstRunDefaults_MatchConfiguredPipelineAndNarratorDefaults()
    {
        var defaults = await _manager.LoadAsync();

        Assert.Equal(AttachmentPhases.Planning, defaults.DefaultAttachmentPhases);
        Assert.Equal(MutationSynthesisMode.Batch, defaults.MutationSynthesisMode);
        Assert.True(defaults.LimitDirectApply);
        Assert.Equal(NarratorType.Disabled, defaults.SelectedNarrator);
    }

    [Fact]
    public async Task LegacyGlobalProfileSettings_MoveOntoProfilesOnLoad_AndLeaveTheFileOnSave()
    {
        string settingsPath = Path.Combine(_testRoot, "Contrepoint", "settings.json");
        await File.WriteAllTextAsync(settingsPath, """
            { "ParallelSynthesisBatches": false, "Phase2LatencyDangerSeconds": 45, "AgentProfiles": [ { "ProfileName": "Older" } ] }
            """);

        var loaded = await _manager.LoadAsync();
        var profile = Assert.Single(loaded.AgentProfiles);
        Assert.Equal(1, profile.MaxConcurrentRequests);
        Assert.Equal(45.0, profile.Phase2LatencyDangerSeconds);
        Assert.Equal(0, profile.StallTimeoutSeconds);

        await _manager.SaveAsync(loaded);

        string saved = await File.ReadAllTextAsync(settingsPath);
        Assert.DoesNotContain("ParallelSynthesisBatches", saved);
        Assert.Contains("\"MaxConcurrentRequests\": 1", saved);
        var reloaded = Assert.Single((await new UserSettingsManager(_testRoot).LoadAsync()).AgentProfiles);
        Assert.Equal(45.0, reloaded.Phase2LatencyDangerSeconds);
    }

    [Fact]
    public async Task A_profile_key_missing_from_the_file_loads_as_its_default_not_zero()
    {
        // A file written before a profile setting existed: every key it lacks must read as the in-code default.
        string settingsPath = Path.Combine(_testRoot, "Contrepoint", "settings.json");
        await File.WriteAllTextAsync(settingsPath, """{ "AgentProfiles": [ { "ProfileName": "Older" } ] }""");

        var profile = Assert.Single((await _manager.LoadAsync()).AgentProfiles);

        Assert.Equal(new WonderBuild.Core.Llm.ModelProviderConfig { ProfileName = "Older" }, profile);
        Assert.Equal(WonderBuild.Core.Llm.ModelProviderConfig.DefaultMaxConcurrentRequests, profile.MaxConcurrentRequests);
    }

    [Fact]
    public async Task A_profile_saved_with_zero_concurrent_requests_is_repaired_and_one_is_kept()
    {
        string settingsPath = Path.Combine(_testRoot, "Contrepoint", "settings.json");
        await File.WriteAllTextAsync(settingsPath, """
            { "AgentProfiles": [ { "ProfileName": "Zero", "MaxConcurrentRequests": 0 }, { "ProfileName": "One", "MaxConcurrentRequests": 1 } ] }
            """);

        var profiles = (await _manager.LoadAsync()).AgentProfiles;

        Assert.Equal(new[] { WonderBuild.Core.Llm.ModelProviderConfig.DefaultMaxConcurrentRequests, 1 }, profiles.Select(p => p.MaxConcurrentRequests));
    }

    [Fact]
    public void SetSecret_StoresAndReturnsTheSecret_AndAnEmptyValueDeletesIt()
    {
        const string key = "TEST_API_KEY";
        const string secretVal = "sk-test-secret-value-12345";

        _manager.SetSecret(key, secretVal);
        Assert.Equal(secretVal, _manager.GetSecret(key));

        _manager.SetSecret(key, "");
        Assert.Null(_manager.GetSecret(key));
    }

    [Fact]
    public void SetSecret_NullOrWhitespaceKey_ThrowsArgumentException()
    {
        Assert.ThrowsAny<ArgumentException>(() => _manager.SetSecret("   ", "val"));
        Assert.ThrowsAny<ArgumentException>(() => _manager.GetSecret("   "));
    }

    [Fact]
    public void GetSecret_MissingFromVault_FallsBackToEnvironmentVariable()
    {
        const string envKey = "WB_TEST_ENV_VAR";
        const string envVal = "env-secret-val-987";
        Environment.SetEnvironmentVariable(envKey, envVal);

        try
        {
            var result = _manager.GetSecret(envKey);
            Assert.Equal(envVal, result);
        }
        finally
        {
            Environment.SetEnvironmentVariable(envKey, null);
        }
    }
}
