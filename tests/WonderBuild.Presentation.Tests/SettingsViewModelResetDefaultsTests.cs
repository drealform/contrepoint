using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Prompts;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels;
using WonderBuild.Presentation.ViewModels.Settings;
using Xunit;

namespace WonderBuild.Presentation.Tests;

/// <summary>Reset to defaults asks first, resets every section except the LLM profiles, and changes only what is shown.</summary>
public sealed class SettingsViewModelResetDefaultsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wb-settings-reset-" + Guid.NewGuid().ToString("N"));
    private readonly Dialogs _dialogs = new();
    private readonly PromptsSettingsSectionViewModel _prompts;
    private readonly PipelineSettingsSectionViewModel _pipeline = new();
    private readonly AgentProfilesSettingsSectionViewModel _profiles;

    public SettingsViewModelResetDefaultsTests()
    {
        Directory.CreateDirectory(_root);
        var manager = new UserSettingsManager(Path.Combine(_root, "profile"), TestSecretStore.ForThisPlatform());
        var shell = new Shell();
        var catalog = new PromptCatalogService(PromptCatalogService.BinDefaultsFolder, Path.Combine(_root, "prompts"));
        _prompts = new PromptsSettingsSectionViewModel(new PromptLoadCoordinator(catalog, _dialogs, shell), _dialogs, shell, new DummyHostDockingService());
        _profiles = new AgentProfilesSettingsSectionViewModel(manager);
        Manager = manager;
    }

    private UserSettingsManager Manager { get; }

    public void Dispose()
    {
        _prompts.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private SettingsViewModel Build(IUserConfirmationService? confirmation)
    {
        var vm = new SettingsViewModel(new LlmServiceFactory(Manager), new ISettingsSectionViewModel[] { _pipeline, _prompts, _profiles }, Manager, confirmation);
        _profiles.LoadFrom(new UserSettings
        {
            ActiveProfileName = "Mine",
            AgentProfiles = { new ModelProviderConfig { ProfileName = "Mine", ProviderId = "openai", ModelName = "m" } },
        });
        _profiles.Profiles[0].ApiKey = "typed-key";
        _pipeline.LimitDirectApply = !new UserSettings().LimitDirectApply;
        return vm;
    }

    [Fact]
    public async Task Save_stays_open_and_names_every_part_that_was_not_saved()
    {
        var failing = new FailingSections();
        var vm = new SettingsViewModel(new LlmServiceFactory(Manager), new ISettingsSectionViewModel[] { failing.Workspace, failing.Key, _pipeline, _prompts, _profiles }, Manager);
        int closed = 0;
        vm.RequestClose += _ => closed++;

        await ((AsyncRelayCommand)vm.SaveCommand).ExecuteAsync();
        Assert.Equal(0, closed);
        Assert.Contains("the scopes were not", vm.SaveError);
        Assert.Contains("no keyring", vm.SaveError);

        failing.Workspace.Error = failing.Key.Error = null;
        await ((AsyncRelayCommand)vm.SaveCommand).ExecuteAsync();
        Assert.Equal(1, closed);
        Assert.False(vm.HasSaveError);
    }

    private sealed class FailingSections
    {
        public Section Workspace { get; } = new() { Error = new SettingsSaveException("the scopes were not: disk full", new IOException()) };
        public Section Key { get; } = new() { Error = new WonderBuild.Core.Configuration.Secrets.SecretStoreException("no keyring") };

        public sealed class Section : AutoSettingsSectionViewModel
        {
            public Exception? Error { get; set; }
            public override string SectionTitle => "Failing";
            public override void LoadFrom(UserSettings settings) { }
            public override void SaveTo(UserSettings settings) { }
            public override Task SaveSecretsOrSideEffectsAsync() => Error == null ? Task.CompletedTask : Task.FromException(Error);
        }
    }

    [Fact]
    public async Task Declined_changes_nothing_and_asks_once_with_the_title()
    {
        _dialogs.ConfirmAnswer = false;
        var vm = Build(_dialogs);
        var changed = _pipeline.LimitDirectApply;

        await ((AsyncRelayCommand)vm.ResetDefaultsCommand).ExecuteAsync();

        Assert.Equal(changed, _pipeline.LimitDirectApply);
        Assert.Equal(1, _dialogs.ConfirmCount);
        Assert.Equal(SettingsViewModel.ResetDefaultsTitle, _dialogs.LastTitle);
        Assert.Equal("Mine", _profiles.Profiles[0].ProfileName);
    }

    [Fact]
    public async Task Accepted_resets_the_other_sections_and_keeps_the_profiles()
    {
        _dialogs.ConfirmAnswer = true;
        var vm = Build(_dialogs);

        await ((AsyncRelayCommand)vm.ResetDefaultsCommand).ExecuteAsync();

        Assert.Equal(new UserSettings().LimitDirectApply, _pipeline.LimitDirectApply);
        Assert.Single(_profiles.Profiles);
        Assert.Equal("Mine", _profiles.Profiles[0].ProfileName);
        Assert.Equal("typed-key", _profiles.Profiles[0].ApiKey);
    }

    [Fact]
    public async Task Without_a_confirmation_service_the_reset_runs()
    {
        var vm = Build(null);

        await ((AsyncRelayCommand)vm.ResetDefaultsCommand).ExecuteAsync();

        Assert.Equal(new UserSettings().LimitDirectApply, _pipeline.LimitDirectApply);
        Assert.Equal("Mine", _profiles.Profiles[0].ProfileName);
        Assert.Equal("typed-key", _profiles.Profiles[0].ApiKey);
    }

    private sealed class Dialogs : IUserConfirmationService
    {
        public bool ConfirmAnswer { get; set; }
        public int ConfirmCount { get; private set; }
        public string? LastTitle { get; private set; }

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default)
        {
            ConfirmCount++;
            LastTitle = title;
            return Task.FromResult(ConfirmAnswer);
        }

        public Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> choices, CancellationToken ct = default) =>
            throw new InvalidOperationException("Unexpected dialog");
    }

    private sealed class Shell : IExternalBrowserService
    {
        public void OpenUrl(string url) => throw new NotSupportedException();
        public void OpenDocument(string path) => throw new NotSupportedException();
        public void OpenFolder(string path) => throw new NotSupportedException();
    }
}
