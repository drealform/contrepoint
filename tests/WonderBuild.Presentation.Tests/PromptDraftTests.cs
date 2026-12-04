using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

/// <summary>The unsent prompt survives a restart (UserSettings.PromptDraft).</summary>
public sealed class PromptDraftTests
{
    // --- The prompt bar ---

    private static (PromptExecutionViewModel Prompt, InMemoryPromptDraftStore Store) Create(string? savedDraft = null)
    {
        var store = new InMemoryPromptDraftStore { Draft = savedDraft };
        var services = PresentationHost.Create(s => s.AddSingleton<IPromptDraftStore>(store));
        return (services.GetRequiredService<PromptExecutionViewModel>(), store);
    }

    [Fact]
    public void Typed_text_is_kept_as_the_draft()
    {
        var (prompt, store) = Create();

        prompt.UserPrompt = "Refactor the parser";

        Assert.Equal("Refactor the parser", store.Draft);
    }

    [Fact]
    public void The_saved_draft_is_shown_at_start_and_the_restored_task_prompt_does_not_replace_it()
    {
        var (prompt, store) = Create("Half-written prompt");

        Assert.Equal("Half-written prompt", prompt.UserPrompt);
        Assert.True(prompt.IsPromptDirty);
        Assert.Equal(0, store.SaveCount); // showing it is not a new draft

        prompt.SetUserPromptFromHistory("The latest task's prompt");

        Assert.Equal("Half-written prompt", prompt.UserPrompt);
        Assert.Equal("Half-written prompt", store.Draft);
    }

    [Fact]
    public void A_task_prompt_shown_from_history_is_not_a_draft()
    {
        var (prompt, store) = Create();

        prompt.SetUserPromptFromHistory("The latest task's prompt");

        Assert.Null(store.Draft);
    }

    [Fact]
    public void Clearing_the_text_clears_the_draft()
    {
        var (prompt, store) = Create("Half-written prompt");

        prompt.UserPrompt = "   ";

        Assert.Null(store.Draft);
    }

    // --- The settings store ---

    private static string TempFolder() => Path.Combine(Path.GetTempPath(), "wb_test_" + Guid.NewGuid().ToString("N"));

    private static void Delete(string folder)
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public async Task The_settings_store_writes_the_last_draft_after_the_pause_and_reads_it_back()
    {
        var folder = TempFolder();
        try
        {
            using (var store = new SettingsPromptDraftStore(new UserSettingsManager(folder), TimeSpan.FromMilliseconds(20)))
            {
                store.Save("a");
                store.Save("ab");
                store.Save("abc");
                await Eventually.WaitAsync(() => new UserSettingsManager(folder).Current.PromptDraft == "abc");
            }

            using var reopened = new SettingsPromptDraftStore(new UserSettingsManager(folder));
            Assert.Equal("abc", reopened.Load());
        }
        finally
        {
            Delete(folder);
        }
    }

    [Fact]
    public async Task The_settings_store_keeps_no_blank_draft()
    {
        var folder = TempFolder();
        try
        {
            using var store = new SettingsPromptDraftStore(new UserSettingsManager(folder), TimeSpan.FromHours(1));
            store.Save("abc");
            await store.FlushAsync();
            store.Save("  \n ");
            await store.FlushAsync();

            Assert.Null(new UserSettingsManager(folder).Current.PromptDraft);
        }
        finally
        {
            Delete(folder);
        }
    }

    [Fact]
    public void Disposing_the_settings_store_writes_the_pending_draft()
    {
        var folder = TempFolder();
        try
        {
            var store = new SettingsPromptDraftStore(new UserSettingsManager(folder), TimeSpan.FromHours(1));
            store.Save("Typed just before closing");

            store.Dispose();

            Assert.Equal("Typed just before closing", new UserSettingsManager(folder).Current.PromptDraft);
        }
        finally
        {
            Delete(folder);
        }
    }

    [Fact]
    public async Task Disposing_writes_the_draft_again_when_another_save_of_the_settings_replaced_it()
    {
        var folder = TempFolder();
        try
        {
            var settings = new UserSettingsManager(folder);
            var store = new SettingsPromptDraftStore(settings, TimeSpan.FromHours(1));
            store.Save("The draft");
            await store.FlushAsync();

            // Another owner saves a copy of the settings made before the draft was written.
            await settings.SaveAsync(new UserSettings(), notify: false);

            store.Dispose();

            Assert.Equal("The draft", new UserSettingsManager(folder).Current.PromptDraft);
        }
        finally
        {
            Delete(folder);
        }
    }
}
