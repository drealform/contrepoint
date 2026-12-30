using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.ViewModels.Components;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Presentation.Tests.Services;

/// <summary>Quick Ask (docs/quick-ask.md, step QA.1): the context, the prompt, the thread, and that nothing is kept.</summary>
public sealed class QuickAskTests
{
    private static ChangeSet StagedPlan() => new(
        ChallengeLevel: "Moderate",
        ArchitecturalNotes: "Add a cache in front of the store.",
        HasIncompleteContext: false,
        MissingFilesSummary: string.Empty,
        Challenges: new[] { new PlanChallenge("Risk", "The cache is not thread-safe.", "Major") },
        Alternatives: Array.Empty<PlanAlternative>(),
        DirectTargets: new[]
        {
            new MutationTarget("m1", "src/Cache.cs", "Wrap the store with a cache", "Get", MutationAction.ReplaceSymbol, "public string Get(",
                Provides: new[] { "CacheEntry" }),
            new MutationTarget("m2", "src/Store.cs", "Expose the cache size", "Size", MutationAction.InsertBefore, "}", DependsOn: new[] { "m1" })
        })
    { HydratedFiles = new[] { "src/Cache.cs", "src/Store.cs" } };

    private sealed class Host
    {
        public FakeSources Sources { get; } = new();
        public FakeTransport Transport { get; } = new();
        public FakeWindow Window { get; } = new();
        public FakeCatalog Catalog { get; } = new();
        public IServiceProvider Services { get; }

        public Host(Action<IServiceCollection>? configure = null)
        {
            Services = PresentationHost.Create(s =>
            {
                configure?.Invoke(s);
                s.AddSingleton<IQuickAskSources>(Sources);
                s.AddSingleton<IQuickAskTransport>(Transport);
                s.AddSingleton<IModelProfileCatalog>(Catalog);
                s.AddSingleton<IQuickAskWindowService>(Window);
            });
        }

        public StagingAreaCoordinatorViewModel Staging => Services.GetRequiredService<StagingAreaCoordinatorViewModel>();
        public QuickAskContextBuilder Builder => Services.GetRequiredService<QuickAskContextBuilder>();
        public QuickAskViewModel QuickAsk => Services.GetRequiredService<QuickAskViewModel>();

        public void StagePlan()
        {
            Staging.BuildInitialGraph(StagedPlan());
            var code = Staging.OrderedMutationQueue.OfType<WonderBuild.Presentation.Staging.ViewModels.Graph.MutationVertex>().Single(m => m.Id == "m1");
            code.ReplacementCode = "public string Get(string key) => _cache.GetOrAdd(key, _store.Get);";
        }
    }

    // --- Context ---

    [Fact]
    public void Each_source_says_whether_it_can_be_sent_and_why_not()
    {
        var host = new Host();
        host.Sources.IsEditorConnected = false;

        var states = host.Builder.Describe(QuickAskSubject.Nothing).ToDictionary(s => s.Source);

        Assert.True(states[QuickAskSource.Journal].IsAvailable);
        Assert.False(states[QuickAskSource.Outline].IsAvailable);
        Assert.Contains("editor", states[QuickAskSource.Outline].UnavailableReason, StringComparison.OrdinalIgnoreCase);
        Assert.False(states[QuickAskSource.HydratedFiles].IsAvailable);
        Assert.False(states[QuickAskSource.Change].IsAvailable);
        Assert.False(states[QuickAskSource.ChangeSet].IsAvailable);
    }

    [Fact]
    public async Task A_Manual_change_is_described_by_its_steps_not_as_generated_code()
    {
        var host = new Host();
        host.Staging.BuildInitialGraph(StagedPlan() with
        {
            DirectTargets = new[] { new MutationTarget("h1", "", "Start the database", "Docker", MutationAction.Manual, "") }
        });
        host.Staging.OrderedMutationQueue.OfType<WonderBuild.Presentation.Staging.ViewModels.Graph.MutationVertex>().Single().ReplacementCode = "1. Run it.";
        var subject = QuickAskSubject.About(ScopedMutationId.Direct("h1"));

        string text = (await host.Builder.BuildAsync(QuickAskSource.Change, subject))!.Text;

        Assert.Contains("Change h1 (the user has not done it yet): Manual Docker", text);
        Assert.Contains("Steps for the user to do by hand:", text);
        Assert.DoesNotContain("Generated code", text);
        Assert.Equal("Quick Ask about change h1: Manual Docker", host.Builder.DescribeSubject(subject).Title);
    }

    [Fact]
    public async Task An_arch_node_window_ticks_only_the_node_and_journal_and_sends_the_nodes_own_outline()
    {
        var host = new Host();
        host.StagePlan();
        host.Sources.Files["src/Billing/Charge.cs"] = "class Charge { /* body */ }";
        var node = new ArchQuickAskContext(
            "sub:billing", "Billing", null, "Architecture Subsystem: Billing (sub:billing)",
            new[] { "src/Billing/Charge.cs" }, new[] { "src/Billing/Ledger.cs" }, "Outline of its other anchored files");
        var builder = new QuickAskContextBuilder(
            host.Sources, host.Staging, () => new[] { "src/**" }, id => id == "sub:billing" ? node : null);
        var subject = QuickAskSubject.AboutArchNode("sub:billing");

        var states = builder.Describe(subject).ToDictionary(s => s.Source);
        Assert.True(states[QuickAskSource.ArchNode].IsTickedByDefault);
        Assert.True(states[QuickAskSource.Journal].IsTickedByDefault);
        Assert.False(states[QuickAskSource.Outline].IsTickedByDefault);
        Assert.False(states[QuickAskSource.ChangeSet].IsTickedByDefault);
        Assert.False(new QuickAskSourceChoice(states[QuickAskSource.Outline]).IsChosen);
        Assert.True(new QuickAskSourceChoice(states[QuickAskSource.ArchNode]).IsChosen);
        // Opened on nothing, every available source is ticked as before.
        Assert.True(builder.Describe(QuickAskSubject.Nothing).Single(s => s.Source == QuickAskSource.Outline).IsTickedByDefault);

        var block = await builder.BuildAsync(QuickAskSource.ArchNode, subject);

        Assert.NotNull(block);
        Assert.Contains("/* body */", block!.Text);
        Assert.Contains("Outline of its other anchored files:", block.Text);
        Assert.Contains(FakeSources.Outline, block.Text);
        // The node's own files, not the prompt bar's scope.
        Assert.Equal(new[] { "src/Billing/Ledger.cs" }, host.Sources.OutlineRequests.Single());
    }

    private static (QuickAskContextBuilder Builder, QuickAskSubject Subject, Host Host) NodeWindow(string mapText)
    {
        var host = new Host();
        var node = new ArchQuickAskContext(
            "step:eval", "Arch ▸ Evaluate", null, "Architecture Step: Arch ▸ Evaluate (Decision)",
            Array.Empty<string>(), MapText: mapText);
        var builder = new QuickAskContextBuilder(host.Sources, host.Staging, () => null, id => id == "step:eval" ? node : null);
        return (builder, QuickAskSubject.AboutArchNode("step:eval"), host);
    }

    [Fact]
    public async Task A_small_map_goes_inside_the_node_block_and_no_flow_map_row_is_shown()
    {
        var (builder, subject, _) = NodeWindow("This step's flow out: none.");

        Assert.DoesNotContain(builder.Describe(subject), s => s.Source == QuickAskSource.ArchMap);
        var block = await builder.BuildAsync(QuickAskSource.ArchNode, subject);
        Assert.Contains("This step's flow out: none.", block!.Text);
    }

    [Fact]
    public async Task A_large_map_is_its_own_ticked_flow_map_row_and_leaves_the_node_block()
    {
        string big = "This step's flow out: none.\n" + string.Join("\n", Enumerable.Range(0, 400).Select(i => $"- Step {i} → Step {i + 1}"));
        Assert.True(TokenEstimator.EstimateTokens(big) > QuickAskContextBuilder.MapInlineMaxTokens);
        var (builder, subject, _) = NodeWindow(big);

        var row = builder.Describe(subject).Single(s => s.Source == QuickAskSource.ArchMap);
        Assert.Equal("Flow map", row.Title);
        Assert.True(new QuickAskSourceChoice(row).IsChosen);
        Assert.DoesNotContain("flow out", (await builder.BuildAsync(QuickAskSource.ArchNode, subject))!.Text);
        Assert.Contains("This step's flow out: none.", (await builder.BuildAsync(QuickAskSource.ArchMap, subject))!.Text);
    }

    [Fact]
    public async Task A_node_window_offers_find_files_unticked_and_discovery_is_told_which_node()
    {
        var (builder, subject, host) = NodeWindow("small map");

        var row = builder.Describe(subject).Single(s => s.Source == QuickAskSource.FoundFiles);
        Assert.True(row.IsAvailable);
        Assert.False(new QuickAskSourceChoice(row).IsChosen);

        await builder.FindFilesAsync("Why has it no outgoing edge?", new ModelProviderConfig { ProfileName = "Flash" }, null, CancellationToken.None, subject);

        string sent = host.Sources.FindCalls.Single().Question;
        Assert.StartsWith("The question is about this architecture node:\nArchitecture Step: Arch ▸ Evaluate (Decision)", sent);
        Assert.EndsWith("Question: Why has it no outgoing edge?", sent);
    }

    [Fact]
    public async Task This_change_gives_its_target_the_tasks_notes_its_code_and_the_files_current_text()
    {
        var host = new Host();
        host.StagePlan();
        host.Sources.Files["src/Cache.cs"] = "class Cache { /* current text */ }";

        var block = await host.Builder.BuildAsync(QuickAskSource.Change, QuickAskSubject.About(ScopedMutationId.Direct("m1")));

        Assert.NotNull(block);
        Assert.Contains("src/Cache.cs", block!.Text);
        Assert.Contains("Get", block.Text);
        Assert.Contains("Wrap the store with a cache", block.Text);
        Assert.Contains("CacheEntry", block.Text);
        Assert.Contains("Add a cache in front of the store.", block.Text);
        Assert.Contains("_cache.GetOrAdd", block.Text);
        Assert.Contains("/* current text */", block.Text);
        Assert.Contains(FakeSources.TaskPrompt, block.Text);
        Assert.True(block.Tokens > 0);
    }

    [Fact]
    public async Task This_change_set_lists_its_notes_challenges_and_changes_without_code()
    {
        var host = new Host();
        host.StagePlan();

        var block = await host.Builder.BuildAsync(QuickAskSource.ChangeSet, QuickAskSubject.WholeChangeSet);

        Assert.Contains(FakeSources.TaskPrompt, block!.Text);
        Assert.Contains("Add a cache in front of the store.", block.Text);
        Assert.Contains("The cache is not thread-safe.", block.Text);
        Assert.Contains("src/Cache.cs, src/Store.cs", block.Text); // the files it read
        Assert.Contains("m1", block.Text);
        Assert.Contains("Expose the cache size", block.Text);
        Assert.Contains("Needs: m1", block.Text);
        Assert.DoesNotContain("_cache.GetOrAdd", block.Text);
    }

    [Fact]
    public async Task Hydrated_files_and_the_outline_come_from_the_editor()
    {
        var host = new Host();
        host.StagePlan();
        host.Sources.Files["src/Cache.cs"] = "cache text";
        host.Sources.Files["src/Store.cs"] = "store text";

        var files = await host.Builder.BuildAsync(QuickAskSource.HydratedFiles, QuickAskSubject.Nothing);
        var outline = await host.Builder.BuildAsync(QuickAskSource.Outline, QuickAskSubject.Nothing);

        Assert.Contains("cache text", files!.Text);
        Assert.Contains("store text", files.Text);
        Assert.Equal(FakeSources.Outline, outline!.Text);
    }

    // --- Prompt ---

    [Fact]
    public void The_context_goes_with_the_first_question_and_the_thread_follows_as_turns()
    {
        var blocks = new[] { new QuickAskBlock(QuickAskSource.Journal, "Journal", "journal text", 3) };
        var turns = new[] { new QuickAskExchange("What does m1 do?", "It caches Get.") };

        var messages = QuickAskPrompt.Compose(TestPrompts.Catalog, blocks, turns, "Is it thread-safe?");

        Assert.Equal(new[] { LlmRole.System, LlmRole.User, LlmRole.Assistant, LlmRole.User }, messages.Select(m => m.Role));
        Assert.Contains("journal text", messages[1].Content);
        Assert.Contains("What does m1 do?", messages[1].Content);
        Assert.Equal("It caches Get.", messages[2].Content);
        Assert.Equal("Is it thread-safe?", messages[3].Content);
    }

    // --- The window's view model ---

    [Fact]
    public async Task Opening_ticks_every_available_source_with_its_size()
    {
        var host = new Host();
        host.StagePlan();
        host.Sources.Files["src/Cache.cs"] = "cache text";
        host.Sources.Files["src/Store.cs"] = "store text";
        var vm = host.QuickAsk;

        await vm.OpenAsync(QuickAskSubject.About(ScopedMutationId.Direct("m1")));

        Assert.Equal(5, vm.Sources.Count(s => s.IsAvailable));
        Assert.All(vm.Sources.Where(s => s.IsAvailable), s => Assert.True(s.IsChosen));
        Assert.All(vm.Sources.Where(s => s.IsAvailable), s => Assert.True(s.Tokens > 0, s.Title));
        Assert.Contains("m1", vm.SubjectText);
        Assert.Contains("Get", vm.SubjectText);
        Assert.Contains("Cache.cs", vm.SubjectText);
        Assert.Equal("Wrap the store with a cache", vm.SubjectDetail);
        Assert.All(vm.Sources, s => Assert.False(string.IsNullOrWhiteSpace(s.Hint)));
    }

    [Fact]
    public async Task A_new_window_starts_on_the_prompt_bars_model_and_keeps_its_own_until_it_closes()
    {
        var app = new FakeAppChoice();
        var host = new Host(s => s.AddSingleton<IModelChoice>(app));
        var vm = host.QuickAsk; // made before the app's settings load: no profile yet
        app.SelectedProfileName = "Pro";
        app.SelectedReasoningLevel = "High";

        await vm.OpenAsync(QuickAskSubject.Nothing);
        Assert.Equal("Pro", vm.Model.SelectedProfileName);
        Assert.Equal("High", vm.Model.SelectedReasoningLevel);

        vm.Model.SelectedProfileName = "Flash"; // chosen in Quick Ask: kept while the window stays open
        await vm.OpenAsync(QuickAskSubject.Nothing);
        Assert.Equal("Flash", vm.Model.SelectedProfileName);
        Assert.Equal("Pro", app.SelectedProfileName);

        vm.Forget(); // closed: the next window starts on the prompt bar's again
        await vm.OpenAsync(QuickAskSubject.Nothing);
        Assert.Equal("Pro", vm.Model.SelectedProfileName);
    }

    [Fact]
    public async Task A_question_is_not_sent_while_the_ticked_context_is_still_being_read()
    {
        var host = new Host();
        host.Sources.OutlineGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = host.QuickAsk;
        var opening = vm.OpenAsync(QuickAskSubject.Nothing);
        vm.Question = "What does the cache do?";

        Assert.True(vm.IsLoadingContext);
        Assert.False(vm.CanSend);
        Assert.False(vm.SendCommand.CanExecute(null));
        await vm.SendAsync();
        Assert.Empty(vm.Thread);
        Assert.Empty(host.Transport.Sent);

        host.Sources.OutlineGate.SetResult();
        await opening.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.False(vm.IsLoadingContext);
        Assert.True(vm.CanSend);
        await vm.SendAsync();
        Assert.Contains(Assert.Single(host.Transport.Sent), m => m.Content?.Contains(FakeSources.Outline) == true);
    }

    [Fact]
    public async Task A_context_read_overtaken_by_a_newer_one_never_replaces_what_the_newer_one_read()
    {
        var host = new Host();
        var older = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var newer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Sources.OutlineAnswers.Enqueue((older, "[outline] read before the subject changed"));
        host.Sources.OutlineAnswers.Enqueue((newer, "[outline] read for the subject shown"));
        var vm = host.QuickAsk;

        var opening = vm.OpenAsync(QuickAskSubject.Nothing);
        var refreshing = vm.RefreshContextAsync();
        newer.SetResult();
        await refreshing.WaitAsync(TimeSpan.FromSeconds(30));

        // The older read still runs, but what is sent is the newer one's: sending is not held back for it.
        vm.Question = "What does the cache do?";
        Assert.False(vm.IsLoadingContext);
        Assert.True(vm.CanSend);

        older.SetResult(); // the older read ends last
        await opening.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(vm.CanSend);
        await vm.SendAsync();
        var sent = Assert.Single(host.Transport.Sent);
        Assert.Contains(sent, m => m.Content?.Contains("read for the subject shown") == true);
        Assert.DoesNotContain(sent, m => m.Content?.Contains("read before the subject changed") == true);
    }

    [Fact]
    public async Task An_answer_streams_into_the_thread_and_a_follow_up_carries_it()
    {
        var host = new Host();
        var vm = host.QuickAsk;
        await vm.OpenAsync(QuickAskSubject.Nothing);
        host.Transport.Answer = new[] { "It ", "caches." };

        vm.Question = "What does m1 do?";
        await vm.SendAsync();

        var first = Assert.Single(vm.Thread);
        Assert.Equal("It caches.", first.Answer);
        Assert.False(first.IsStreaming);
        Assert.Equal(string.Empty, vm.Question);

        host.Transport.Answer = new[] { "No." };
        vm.Question = "Is it thread-safe?";
        await vm.SendAsync();

        var sent = host.Transport.Sent.Last();
        Assert.Contains(sent, m => m.Role == LlmRole.Assistant && m.Content == "It caches.");
        Assert.Equal(2, vm.Thread.Count);
    }

    [Fact]
    public async Task A_finished_answer_plays_the_design_hymn_and_a_stopped_one_does_not()
    {
        // The container's own settings: sounds are on by default.
        {
            var cues = new RecordingCueSounds();
            var host = new Host(s => s.AddSingleton<ICueSoundPlayer>(cues));
            var vm = host.QuickAsk;
            await vm.OpenAsync(QuickAskSubject.Nothing);

            vm.Question = "What does m1 do?";
            await vm.SendAsync();
            Assert.Equal([CueSound.DesignArrived], cues.Played);

            host.Transport.BlockAfterFirst = true;
            host.Transport.Answer = new[] { "Partial", " never" };
            vm.Question = "Long question";
            var sending = vm.SendAsync();
            await host.Transport.FirstChunkSent;
            vm.Stop();
            await sending;
            Assert.Equal([CueSound.DesignArrived], cues.Played);
        }
    }

    private sealed class RecordingCueSounds : ICueSoundPlayer
    {
        public List<CueSound> Played { get; } = [];

        public void Play(CueSound cue) => Played.Add(cue);

        public Task PlayAsync(CueSound cue, CancellationToken cancellationToken = default)
        {
            Play(cue);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task A_corrected_answer_replaces_the_streamed_text_in_the_turn()
    {
        var host = new Host();
        var vm = host.QuickAsk;
        await vm.OpenAsync(QuickAskSubject.Nothing);
        host.Transport.Answer = new[] { "Swap Beep for\n\n3. File" };
        host.Transport.Replacement = "Swap Beep for Asterisk, 3. File";

        vm.Question = "Which sound?";
        await vm.SendAsync();

        var turn = Assert.Single(vm.Thread);
        Assert.Equal("Swap Beep for Asterisk, 3. File", turn.Answer);
        Assert.Null(turn.Error);
    }

    [Fact]
    public async Task Stop_ends_the_answer_where_it_is()
    {
        var host = new Host();
        var vm = host.QuickAsk;
        await vm.OpenAsync(QuickAskSubject.Nothing);
        host.Transport.BlockAfterFirst = true;
        host.Transport.Answer = new[] { "Partial", " never" };

        vm.Question = "Long question";
        var sending = vm.SendAsync();
        await host.Transport.FirstChunkSent;
        vm.Stop();
        await sending;

        Assert.Equal("Partial", vm.Thread.Single().Answer);
        Assert.True(vm.Thread.Single().WasStopped);
        Assert.False(vm.IsAsking);
    }

    [Fact]
    public async Task Nothing_of_a_quick_ask_is_kept_and_the_app_is_untouched()
    {
        var host = new Host();
        var repository = (ISessionRepository)host.Services.GetRequiredService<ISessionRepository>();
        var ledger = host.Services.GetRequiredService<PromptCacheLedger>();
        var agent = host.Services.GetRequiredService<AgentConfigViewModel>();
        var pipeline = host.Services.GetRequiredService<PromptPipelineCoordinator>();
        bool taskStarted = false;
        pipeline.TaskStarting += _ => taskStarted = true;
        string? appProfile = agent.SelectedProfileName;
        var vm = host.QuickAsk;
        await vm.OpenAsync(QuickAskSubject.Nothing);

        vm.Model.SelectedProfileName = "Another profile";
        vm.Model.CycleReasoningLevelCommand.Execute(null);
        host.Transport.Answer = new[] { "Fine." };
        vm.Question = "Anything?";
        await vm.SendAsync();

        Assert.False(taskStarted);
        Assert.False(pipeline.IsGenerating);
        Assert.False(ledger.TryGetActiveRunContext(out _, out _));
        Assert.Empty(await repository.ListSessionsAsync());
        Assert.Equal(appProfile, agent.SelectedProfileName);
    }

    [Fact]
    public async Task Opening_on_another_subject_starts_a_new_thread_and_the_same_one_keeps_it()
    {
        var host = new Host();
        host.StagePlan();
        var vm = host.QuickAsk;
        await vm.OpenAsync(QuickAskSubject.About(ScopedMutationId.Direct("m1")));
        host.Transport.Answer = new[] { "Yes." };
        vm.Question = "Q";
        await vm.SendAsync();

        await vm.OpenAsync(QuickAskSubject.About(ScopedMutationId.Direct("m1")));
        Assert.Single(vm.Thread);

        await vm.OpenAsync(QuickAskSubject.WholeChangeSet);
        Assert.Empty(vm.Thread);
    }

    // --- Opening, closing, the rendered answer (QA.3) ---

    [Fact]
    public async Task Asking_about_a_change_opens_the_window_on_it()
    {
        var host = new Host();
        host.StagePlan();
        host.Services.GetRequiredService<QuickAskLauncher>();
        var vm = host.QuickAsk;

        host.Staging.RequestQuickAsk(ScopedMutationId.Direct("m1"));
        await Eventually.WaitAsync(() => vm.Sources.Count > 0);

        Assert.Same(vm, host.Window.Shown);
        Assert.Equal(ScopedMutationId.Direct("m1"), vm.Subject.Change);
        Assert.NotEmpty(vm.Sources);

        host.Staging.RequestQuickAsk(null); // the task root: the change set
        await Eventually.WaitAsync(() => vm.Subject.IsChangeSet);
        Assert.True(vm.Subject.IsChangeSet);
    }

    [Fact]
    public async Task Closing_the_window_forgets_the_thread()
    {
        var host = new Host();
        var vm = host.QuickAsk;
        await vm.OpenAsync(QuickAskSubject.Nothing);
        vm.Question = "Q";
        await vm.SendAsync();

        vm.Forget();

        Assert.Empty(vm.Thread);
        Assert.Equal(string.Empty, vm.Question);
    }

    [Fact]
    public async Task A_finished_answer_is_shown_as_prose_and_code_blocks()
    {
        var host = new Host();
        var vm = host.QuickAsk;
        await vm.OpenAsync(QuickAskSubject.Nothing);
        host.Transport.Answer = new[] { "Use a lock:\n", "```csharp\nlock (_gate) { }\n```\n", "That is all." };

        vm.Question = "How?";
        await vm.SendAsync();

        var turn = vm.Thread.Single();
        Assert.Contains(turn.Segments, s => s is ICodeResponseSegment);
        Assert.Contains(turn.Segments, s => s is ITextResponseSegment);
    }

    // --- Find files for this question (docs/ask-context-modes.md, step 2b) ---

    private static QuickAskSourceChoice? FindFilesRow(QuickAskViewModel vm) => vm.Sources.SingleOrDefault(s => s.Source == QuickAskSource.FoundFiles);

    [Fact]
    public async Task Finding_files_is_offered_unticked_only_on_nothing_and_a_thread_without_answers()
    {
        var host = new Host();
        host.StagePlan();
        var vm = host.QuickAsk;

        await vm.OpenAsync(QuickAskSubject.About(ScopedMutationId.Direct("m1")));
        Assert.Null(FindFilesRow(vm));
        await vm.OpenAsync(QuickAskSubject.WholeChangeSet);
        Assert.Null(FindFilesRow(vm));

        await vm.OpenAsync(QuickAskSubject.Nothing);
        var row = FindFilesRow(vm);
        Assert.NotNull(row);
        Assert.True(row!.IsAvailable);
        Assert.False(row.IsChosen);
        Assert.Equal("Find files for this question", row.Title);
        Assert.Equal("found when sent", row.SizeText);
        Assert.Contains("extra model call", row.Hint);

        vm.Question = "Q";
        await vm.SendAsync(); // answered without it: not offered on follow-ups
        Assert.Null(FindFilesRow(vm));
        Assert.Empty(host.Sources.FindCalls);

        vm.Clear();
        Assert.NotNull(FindFilesRow(vm));
    }

    [Fact]
    public async Task Finding_files_is_disabled_without_the_editor()
    {
        var host = new Host();
        host.Sources.IsEditorConnected = false;
        var vm = host.QuickAsk;

        await vm.OpenAsync(QuickAskSubject.Nothing);

        var row = FindFilesRow(vm)!;
        Assert.False(row.IsAvailable);
        Assert.False(row.IsChosen);
        Assert.Contains("editor", row.UnavailableReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_first_question_finds_the_files_once_and_follow_ups_send_them_again()
    {
        var host = new Host();
        var vm = host.QuickAsk;
        await vm.OpenAsync(QuickAskSubject.Nothing);
        vm.Model.SelectedReasoningLevel = "High";
        FindFilesRow(vm)!.IsChosen = true;
        Assert.Contains("without the found files", vm.ChosenTokensText);

        host.Transport.Answer = new[] { "It caches." };
        vm.Question = "What does the cache do?";
        await vm.SendAsync();

        var call = Assert.Single(host.Sources.FindCalls);
        Assert.Equal("What does the cache do?", call.Question);
        Assert.Equal(vm.Model.Profile!.ProfileName, call.ProfileName);
        Assert.Equal("High", call.Level);
        var first = Assert.Single(host.Transport.Sent);
        Assert.Contains("=== FILES FOUND FOR THIS QUESTION ===", first[1].Content);
        Assert.Contains(FakeSources.FoundText, first[1].Content);
        var turn = vm.Thread.Single();
        Assert.Equal("Read 2 files: Cache.cs, Store.cs", turn.FilesLine);
        Assert.False(turn.IsFindingFiles);
        Assert.Equal("It caches.", turn.Answer);

        var row = FindFilesRow(vm)!;
        Assert.StartsWith("2 files found", row.SizeText);
        Assert.True(row.IsChosen);
        Assert.Equal(row.Tokens, vm.ChosenTokens - vm.Sources.Where(s => s.IsChosen && s != row).Sum(s => s.Tokens));
        Assert.DoesNotContain("without", vm.ChosenTokensText);

        await vm.RefreshContextAsync(); // a refresh keeps them, no new call
        Assert.StartsWith("2 files found", FindFilesRow(vm)!.SizeText);

        vm.Question = "Is it thread-safe?";
        await vm.SendAsync();

        Assert.Single(host.Sources.FindCalls);
        Assert.Contains(FakeSources.FoundText, host.Transport.Sent[1][1].Content);
        Assert.Null(vm.Thread[1].FilesLine);
    }

    [Fact]
    public async Task Clear_forgets_the_found_files()
    {
        var host = new Host();
        var vm = host.QuickAsk;
        await vm.OpenAsync(QuickAskSubject.Nothing);
        FindFilesRow(vm)!.IsChosen = true;
        vm.Question = "Q1";
        await vm.SendAsync();

        vm.Clear();

        Assert.Equal("found when sent", FindFilesRow(vm)!.SizeText);
        vm.Question = "Q2";
        await vm.SendAsync();
        Assert.Equal(2, host.Sources.FindCalls.Count);
    }

    [Fact]
    public async Task A_failed_search_fails_the_turn_with_its_reason_and_asks_nothing()
    {
        var host = new Host();
        host.Sources.Found = QuickAskFoundFiles.Failed("The model gave no file list.");
        var vm = host.QuickAsk;
        await vm.OpenAsync(QuickAskSubject.Nothing);
        FindFilesRow(vm)!.IsChosen = true;

        vm.Question = "Q";
        await vm.SendAsync();

        var turn = vm.Thread.Single();
        Assert.Contains("The model gave no file list.", turn.Error);
        Assert.Equal(string.Empty, turn.Answer);
        Assert.Empty(host.Transport.Sent);
        Assert.False(vm.IsAsking);
        Assert.Equal("found when sent", FindFilesRow(vm)!.SizeText); // still offered: the thread has no answer
    }

    [Fact]
    public async Task Stop_cancels_the_search_and_asks_nothing()
    {
        var host = new Host();
        host.Sources.BlockFind = true;
        var vm = host.QuickAsk;
        await vm.OpenAsync(QuickAskSubject.Nothing);
        FindFilesRow(vm)!.IsChosen = true;

        vm.Question = "Q";
        var sending = vm.SendAsync();
        await host.Sources.FindStarted;
        Assert.True(vm.Thread.Single().IsFindingFiles);
        vm.Stop();
        await sending;

        var turn = vm.Thread.Single();
        Assert.True(turn.WasStopped);
        Assert.False(turn.IsFindingFiles);
        Assert.Empty(host.Transport.Sent);
        Assert.False(vm.IsAsking);
        Assert.Equal("found when sent", FindFilesRow(vm)!.SizeText);
    }

    [Fact]
    public async Task Finding_files_keeps_nothing_and_leaves_the_app_untouched()
    {
        var host = new Host();
        var repository = host.Services.GetRequiredService<ISessionRepository>();
        var ledger = host.Services.GetRequiredService<PromptCacheLedger>();
        var pipeline = host.Services.GetRequiredService<PromptPipelineCoordinator>();
        bool taskStarted = false;
        pipeline.TaskStarting += _ => taskStarted = true;
        var vm = host.QuickAsk;
        await vm.OpenAsync(QuickAskSubject.Nothing);
        FindFilesRow(vm)!.IsChosen = true;

        vm.Question = "Anything?";
        await vm.SendAsync();

        Assert.Single(host.Sources.FindCalls);
        Assert.False(taskStarted);
        Assert.False(pipeline.IsGenerating);
        Assert.False(ledger.TryGetActiveRunContext(out _, out _));
        Assert.Empty(await repository.ListSessionsAsync());
    }

    [Fact]
    public async Task The_real_sources_find_files_as_a_quick_ask_call_and_store_nothing()
    {
        const string root = "C:/Workspace";
        const string beta = root + "/Src/BetaRepository.cs";
        var profile = new ModelProviderConfig
        {
            ProfileName = $"QuickAskFind-{Guid.NewGuid():N}",
            ProviderId = "scripted",
            ModelName = "scripted-model",
            MaxErrorRetriesBeforeFallback = 1,
            SupportsForcedToolChoice = false,
        };
        var peripheral = new FakeEditorPeripheral
        {
            IsConnected = true,
            GetWorkspaceSymbolMapHandler = (_, _) => Task.FromResult<WonderBuild.Core.Ipc.WorkspaceSymbolMapPayload?>(new(
                new List<WonderBuild.Core.Ipc.FileSymbolOutline>
                {
                    new(beta, new List<WonderBuild.Core.Ipc.OutlineSymbol> { new("BetaRepository", "Class", 1, 3) })
                },
                root)),
            ReadFilesBatchHandler = (paths, _) => Task.FromResult<IReadOnlyList<(string FilePath, string Content)>>(
                paths.Where(p => p == beta).Select(p => (p, "class BetaRepository { /* beta body */ }")).ToList()),
        };
        var client = new RequisitionClient("{\"intent\":\"explain\",\"required_files\":[\"" + beta + "\"]}");
        var host = new Host();
        var ledger = host.Services.GetRequiredService<PromptCacheLedger>();
        var astSource = new WonderBuild.Core.Orchestration.PromptCache.Sources.WorkspaceSymbolContextSource(peripheral);
        var sources = new QuickAskSources(
            host.Services.GetRequiredService<ConversationJournalCoordinator>(),
            astSource,
            peripheral,
            host.Services.GetRequiredService<IStagedRunSource>(),
            host.Services.GetRequiredService<ISessionRepository>(),
            new WonderBuild.Core.Orchestration.QuestionContextDiscovery(FactoryWith(profile, client), TestPrompts.Catalog, peripheral, astSource),
            TestPrompts.Catalog,
            TestSettings.NewManager());
        var phases = new System.Collections.Concurrent.ConcurrentQueue<string>();
        void OnDispatch(WonderBuild.Core.Telemetry.LlmDispatchTelemetry t)
        {
            if (t.ProfileName == profile.ProfileName) phases.Enqueue(t.PhaseName);
        }

        WonderBuild.Core.Telemetry.SystemHealthTelemetryStore.Instance.LlmDispatchRecorded += OnDispatch;
        try
        {
            var found = await sources.FindFilesAsync("What does BetaRepository store?", profile, null, null, CancellationToken.None);

            Assert.True(found.Succeeded, found.FailureReason);
            Assert.Equal(new[] { beta }, found.Files);
            Assert.Contains("/* beta body */", found.Context);
            Assert.Equal(WonderBuild.Core.Telemetry.LlmDispatchPhases.QuickAsk, Assert.Single(phases));
            Assert.False(ledger.TryGetActiveRunContext(out _, out _));
        }
        finally
        {
            WonderBuild.Core.Telemetry.SystemHealthTelemetryStore.Instance.LlmDispatchRecorded -= OnDispatch;
        }
    }

    [Fact]
    public async Task The_real_sources_read_the_editor_off_the_ui_thread()
    {
        const string root = "C:/Workspace";
        const string beta = root + "/Src/BetaRepository.cs";
        var editorThreads = new System.Collections.Concurrent.ConcurrentBag<int>();
        var peripheral = new FakeEditorPeripheral
        {
            IsConnected = true,
            GetWorkspaceSymbolMapHandler = (_, _) =>
            {
                editorThreads.Add(Environment.CurrentManagedThreadId);
                return Task.FromResult<WonderBuild.Core.Ipc.WorkspaceSymbolMapPayload?>(new(
                    new List<WonderBuild.Core.Ipc.FileSymbolOutline>
                    {
                        new(beta, new List<WonderBuild.Core.Ipc.OutlineSymbol> { new("BetaRepository", "Class", 1, 3) })
                    },
                    root));
            },
            ReadFilesBatchHandler = (paths, _) =>
            {
                editorThreads.Add(Environment.CurrentManagedThreadId);
                return Task.FromResult<IReadOnlyList<(string FilePath, string Content)>>(
                    paths.Select(p => (p, "class BetaRepository { }")).ToList());
            },
        };
        var host = new Host();
        var astSource = new WonderBuild.Core.Orchestration.PromptCache.Sources.WorkspaceSymbolContextSource(peripheral);
        var sources = new QuickAskSources(
            host.Services.GetRequiredService<ConversationJournalCoordinator>(),
            astSource,
            peripheral,
            host.Services.GetRequiredService<IStagedRunSource>(),
            host.Services.GetRequiredService<ISessionRepository>(),
            new WonderBuild.Core.Orchestration.QuestionContextDiscovery(FactoryWith(new ModelProviderConfig(), new RequisitionClient("{}")), TestPrompts.Catalog, peripheral, astSource),
            TestPrompts.Catalog,
            TestSettings.NewManager());
        using var ui = new UiThreadContext();

        // As the Quick Ask view model calls them: from a UI event handler.
        string outline = await ui.RunAsync(() => sources.GetOutlineAsync(null, CancellationToken.None));
        string files = await ui.RunAsync(() => sources.ReadFilesAsync(new[] { beta }, CancellationToken.None));

        Assert.Contains("BetaRepository", outline);
        Assert.Contains("class BetaRepository", files);
        Assert.NotEmpty(editorThreads);
        Assert.DoesNotContain(ui.ThreadId, editorThreads);
    }

    // --- Continue the task's chat (docs/ask-context-modes.md, step 4) ---

    private static readonly KeptChatHandle DesignChat = new("wbchat-planning01", "Gemini", "Phase 1", null);
    private static readonly KeptChatHandle M1Chat = new("wbchat-changem1", "Gemini", "Phase 2", "m1");

    private static QuickAskSourceChoice ChatRow(QuickAskViewModel vm) => vm.Sources.Single(s => s.Source == QuickAskSource.ContinueChat);

    /// <summary>A staged plan whose run kept a planning chat and m1's Phase 2 chat, on the gateway profile "Gemini".</summary>
    private static async Task<(Host Host, QuickAskViewModel Vm)> OpenOnChatsAsync(QuickAskSubject subject)
    {
        var host = new Host();
        host.Catalog.Keeping.Add("Gemini");
        host.Staging.BuildInitialGraph(StagedPlan() with { KeptChats = new[] { DesignChat, M1Chat } });
        var vm = host.QuickAsk;
        await vm.OpenAsync(subject);
        vm.Model.SelectedProfileName = "Gemini";
        return (host, vm);
    }

    [Fact]
    public void The_chat_continued_is_the_changes_phase_2_chat_else_the_planning_chat()
    {
        var host = new Host();
        Assert.Null(host.Builder.ChatFor(QuickAskSubject.Nothing)); // no change set
        host.Staging.BuildInitialGraph(StagedPlan() with { KeptChats = new[] { DesignChat, M1Chat } });

        Assert.Equal(M1Chat, host.Builder.ChatFor(QuickAskSubject.About(ScopedMutationId.Direct("m1"))));
        Assert.Equal(DesignChat, host.Builder.ChatFor(QuickAskSubject.About(ScopedMutationId.Direct("m2")))); // m2 kept none
        Assert.Equal(DesignChat, host.Builder.ChatFor(QuickAskSubject.WholeChangeSet));
        Assert.Equal(DesignChat, host.Builder.ChatFor(QuickAskSubject.Nothing));
    }

    [Fact]
    public void Chats_are_resolved_by_alternative_and_an_ambiguous_legacy_chat_falls_back()
    {
        var host = new Host();
        var original = StagedPlan();
        var target = original.DirectTargets[0];
        var chat = M1Chat with { ChangeScopeId = "first" };
        var plan = original with
        {
            DirectTargets = [],
            Alternatives = [new("first", "First", "", true, [target]), new("second", "Second", "", false, [target])],
            KeptChats = [DesignChat, M1Chat, chat]
        };
        var saved = TaskSnapshotSerializer.Serialize(new TaskGraphSnapshot { ChangeSet = plan });
        host.Staging.BuildInitialGraph(TaskSnapshotSerializer.Deserialize(saved)!.ChangeSet);

        Assert.Equal(chat, host.Builder.ChatFor(QuickAskSubject.About(new ScopedMutationId("first", "m1"))));
        Assert.Equal(DesignChat, host.Builder.ChatFor(QuickAskSubject.About(new ScopedMutationId("second", "m1"))));
    }

    [Fact]
    public async Task Continuing_the_chat_is_offered_unticked_and_disabled_with_the_reason_when_it_cannot_run()
    {
        var (host, vm) = await OpenOnChatsAsync(QuickAskSubject.Nothing);

        var row = ChatRow(vm);
        Assert.True(row.IsAvailable);
        Assert.False(row.IsChosen);
        Assert.Equal("Continue the task's chat", row.Title);
        Assert.Equal("Sends only the question into the task's proxy chat; the chat already holds its context.", row.Description);

        vm.Model.SelectedProfileName = "Flash"; // another profile: the chat is Gemini's
        Assert.False(ChatRow(vm).IsAvailable);
        Assert.Equal("The chat belongs to profile Gemini; choose it to continue the chat.", ChatRow(vm).UnavailableReason);

        host.Catalog.Keeping.Remove("Gemini"); // the chat's profile no longer keeps chats
        vm.Model.SelectedProfileName = "Gemini";
        Assert.Equal("Profile Gemini does not keep proxy chats.", ChatRow(vm).UnavailableReason);

        var empty = new Host();
        empty.StagePlan();
        await empty.QuickAsk.OpenAsync(QuickAskSubject.Nothing);
        Assert.Equal(QuickAskContextBuilder.NoKeptChat, ChatRow(empty.QuickAsk).UnavailableReason);
    }

    [Fact]
    public async Task Ticking_the_chat_unticks_and_disables_the_other_sources_and_unticking_restores_them()
    {
        var (_, vm) = await OpenOnChatsAsync(QuickAskSubject.Nothing);
        var ticked = vm.Sources.Where(s => s.IsChosen).Select(s => s.Source).ToList();
        Assert.NotEmpty(ticked);

        ChatRow(vm).IsChosen = true;

        Assert.All(vm.Sources.Where(s => s.Source != QuickAskSource.ContinueChat), s =>
        {
            Assert.False(s.IsChosen);
            Assert.False(s.CanTick);
            if (s.IsAvailable) Assert.Contains(QuickAskSourceChoice.ExcludedNote, s.Hint);
        });
        Assert.Equal("only the question is sent", vm.ChosenTokensText);

        ChatRow(vm).IsChosen = false;

        Assert.Equal(ticked, vm.Sources.Where(s => s.IsChosen).Select(s => s.Source).ToList());
        Assert.All(vm.Sources.Where(s => s.IsAvailable), s => Assert.True(s.CanTick));
    }

    [Fact]
    public async Task Sending_puts_only_the_question_into_the_changes_chat_and_follow_ups_continue_the_returned_one()
    {
        var (host, vm) = await OpenOnChatsAsync(QuickAskSubject.About(ScopedMutationId.Direct("m1")));
        ChatRow(vm).IsChosen = true;
        host.Transport.Answer = new[] { "It ", "caches." };

        vm.Question = "Why a cache?";
        await vm.SendAsync();

        var call = Assert.Single(host.Transport.Continued);
        Assert.Equal(M1Chat, call.Chat);
        Assert.Equal("Gemini", call.ProfileName);
        Assert.Equal(WonderBuild.Core.Telemetry.LlmDispatchPhases.QuickAsk, call.PhaseName);
        var message = Assert.Single(call.Messages);
        Assert.Equal(LlmRole.User, message.Role);
        var prompts = host.Services.GetRequiredService<WonderBuild.Core.Prompts.IPromptCatalog>();
        Assert.Equal(
            prompts.Get(WonderBuild.Core.Prompts.PromptIds.AskContinueChat) + "\n\n" +
            prompts.Get(WonderBuild.Core.Prompts.PromptIds.AskQuickInstruction) + "\n\nWhy a cache?",
            message.Content);
        Assert.Empty(host.Transport.Sent); // no ordinary call, no context blocks
        Assert.Equal("It caches.", vm.Thread.Single().Answer);
        Assert.Null(vm.Thread.Single().Error);

        host.Transport.NextHandle = "wbchat-next000002";
        vm.Question = "Is it thread-safe?";
        await vm.SendAsync();

        Assert.Equal("wbchat-next000001", host.Transport.Continued[1].Chat.Handle);
        Assert.Single(host.Transport.Continued[1].Messages); // no thread history: the chat holds it
        Assert.Equal(new[] { DesignChat, M1Chat }, host.Staging.CurrentChangeSet!.KeptChats); // never written back

        vm.Clear(); // forgets the thread's chat: the change's own chat again
        vm.Question = "Again?";
        await vm.SendAsync();
        Assert.Equal(M1Chat, host.Transport.Continued[2].Chat);
    }

    private static readonly KeptChatHandle OtherTasksChat = new("wbchat-planning02", "Gemini", "Phase 1", null);

    /// <summary>Another task takes the staging area, as a task opened from history does.</summary>
    private static void ShowTask(Host host, Guid run, params KeptChatHandle[] chats)
    {
        host.Staging.BeginRun(run, null, inOwnSession: false);
        host.Staging.BuildInitialGraph(StagedPlan() with { KeptChats = chats });
    }

    private static async Task<(Host Host, QuickAskViewModel Vm)> OpenOnTaskAsync(Guid run, QuickAskSubject subject, params KeptChatHandle[] chats)
    {
        var host = new Host();
        host.Catalog.Keeping.Add("Gemini");
        ShowTask(host, run, chats);
        await host.QuickAsk.OpenAsync(subject);
        host.QuickAsk.Model.SelectedProfileName = "Gemini";
        return (host, host.QuickAsk);
    }

    public static TheoryData<QuickAskSubject> TaskSubjects => new()
    {
        QuickAskSubject.Nothing, QuickAskSubject.WholeChangeSet, QuickAskSubject.About(ScopedMutationId.Direct("m2"))
    };

    [Theory]
    [MemberData(nameof(TaskSubjects))]
    public async Task The_chat_of_the_task_the_window_was_opened_for_is_continued_when_another_task_is_shown(QuickAskSubject subject)
    {
        var (host, vm) = await OpenOnTaskAsync(Guid.NewGuid(), subject, DesignChat);
        ChatRow(vm).IsChosen = true;

        ShowTask(host, Guid.NewGuid(), OtherTasksChat);
        vm.Question = "Why a cache?";
        await vm.SendAsync();
        Assert.Equal(DesignChat, Assert.Single(host.Transport.Continued).Chat);

        vm.Clear(); // the window stays on its task
        vm.Question = "Again?";
        await vm.SendAsync();
        Assert.Equal(DesignChat, host.Transport.Continued[1].Chat);
    }

    [Fact]
    public async Task A_window_opened_before_its_task_kept_a_chat_takes_that_tasks_chat_and_never_anothers()
    {
        var task = Guid.NewGuid();
        var (host, vm) = await OpenOnTaskAsync(task, QuickAskSubject.WholeChangeSet);
        Assert.False(ChatRow(vm).IsAvailable);

        ShowTask(host, Guid.NewGuid(), OtherTasksChat);
        await vm.RefreshContextAsync();
        Assert.False(ChatRow(vm).IsAvailable);
        Assert.Equal(QuickAskContextBuilder.NoKeptChat, ChatRow(vm).UnavailableReason);

        ShowTask(host, task, DesignChat);
        await vm.RefreshContextAsync();
        ChatRow(vm).IsChosen = true;
        vm.Question = "Why a cache?";
        await vm.SendAsync();
        Assert.Equal(DesignChat, Assert.Single(host.Transport.Continued).Chat);
    }

    [Fact]
    public async Task Opening_on_another_tasks_change_set_starts_a_new_thread_with_that_tasks_chat()
    {
        var first = Guid.NewGuid();
        var (host, vm) = await OpenOnTaskAsync(first, QuickAskSubject.WholeChangeSet, DesignChat);
        ChatRow(vm).IsChosen = true;
        vm.Question = "Why a cache?";
        await vm.SendAsync();
        await vm.OpenAsync(QuickAskSubject.WholeChangeSet);
        Assert.Single(vm.Thread); // the same task keeps it

        ShowTask(host, Guid.NewGuid(), OtherTasksChat);
        await vm.OpenAsync(QuickAskSubject.WholeChangeSet);
        Assert.Empty(vm.Thread);
        vm.Question = "And here?";
        await vm.SendAsync();
        Assert.Equal(OtherTasksChat, host.Transport.Continued[1].Chat);
    }

    [Fact]
    public async Task A_window_opened_on_nothing_keeps_its_thread_when_it_is_opened_again_on_another_task()
    {
        var (host, vm) = await OpenOnTaskAsync(Guid.NewGuid(), QuickAskSubject.Nothing, DesignChat);
        host.Transport.Answer = new[] { "Yes." };
        vm.Question = "A general question";
        await vm.SendAsync();

        ShowTask(host, Guid.NewGuid(), OtherTasksChat);
        await vm.OpenAsync(QuickAskSubject.Nothing);

        Assert.Single(vm.Thread);
        ChatRow(vm).IsChosen = true;
        vm.Question = "And this task?";
        await vm.SendAsync();
        Assert.Equal(OtherTasksChat, Assert.Single(host.Transport.Continued).Chat); // opened again here: this task's chat
    }

    [Fact]
    public async Task A_failed_continue_fails_the_turn_with_the_reason()
    {
        var (host, vm) = await OpenOnChatsAsync(QuickAskSubject.Nothing);
        ChatRow(vm).IsChosen = true;
        host.Transport.FailWith = "The proxy chat is no longer available. (Chat x is no longer available)";

        vm.Question = "Still there?";
        await vm.SendAsync();

        var turn = vm.Thread.Single();
        Assert.Equal("The proxy chat is no longer available. (Chat x is no longer available)", turn.Error);
        Assert.Equal(string.Empty, turn.Answer);
        Assert.False(vm.IsAsking);

        host.Transport.FailWith = null;
        vm.Question = "Retry";
        await vm.SendAsync();
        Assert.Equal(DesignChat, host.Transport.Continued[1].Chat); // nothing was kept from the failed turn
    }

    [Fact]
    public async Task Continuing_the_chat_keeps_nothing_and_leaves_the_app_untouched()
    {
        var (host, vm) = await OpenOnChatsAsync(QuickAskSubject.Nothing);
        var repository = host.Services.GetRequiredService<ISessionRepository>();
        var ledger = host.Services.GetRequiredService<PromptCacheLedger>();
        var pipeline = host.Services.GetRequiredService<PromptPipelineCoordinator>();
        bool taskStarted = false;
        pipeline.TaskStarting += _ => taskStarted = true;
        ChatRow(vm).IsChosen = true;

        vm.Question = "Anything?";
        await vm.SendAsync();

        Assert.Single(host.Transport.Continued);
        Assert.False(taskStarted);
        Assert.False(pipeline.IsGenerating);
        Assert.False(ledger.TryGetActiveRunContext(out _, out _));
        Assert.Empty(await repository.ListSessionsAsync());
    }

    [Fact]
    public async Task The_real_transport_continues_the_chat_as_a_quick_ask_call()
    {
        var profile = new ModelProviderConfig
        {
            ProfileName = $"QuickAskChat-{Guid.NewGuid():N}",
            ProviderId = "scripted",
            ModelName = "scripted-model",
            KeepProxyChats = true,
        };
        var transport = new LlmQuickAskTransport(FactoryWith(profile, new RequisitionClient("The chat answers.")));
        var phases = new System.Collections.Concurrent.ConcurrentQueue<string>();
        void OnDispatch(WonderBuild.Core.Telemetry.LlmDispatchTelemetry t)
        {
            if (t.ProfileName == profile.ProfileName) phases.Enqueue(t.PhaseName);
        }

        WonderBuild.Core.Telemetry.SystemHealthTelemetryStore.Instance.LlmDispatchRecorded += OnDispatch;
        try
        {
            var items = new List<PromptExecutionProgress>();
            await foreach (var item in transport.ContinueChatAsync(
                new KeptChatHandle("wbchat-planning01", profile.ProfileName, "Phase 1", null), profile, null,
                new[] { new LlmChatMessage(LlmRole.User, "Q") }, WonderBuild.Core.Telemetry.LlmDispatchPhases.QuickAsk, CancellationToken.None))
            {
                items.Add(item);
            }

            Assert.Equal("The chat answers.", items[^1].ContentSnapshot);
            Assert.Null(items[^1].StatusMessage);
            Assert.Equal(WonderBuild.Core.Telemetry.LlmDispatchPhases.QuickAsk, Assert.Single(phases));
        }
        finally
        {
            WonderBuild.Core.Telemetry.SystemHealthTelemetryStore.Instance.LlmDispatchRecorded -= OnDispatch;
        }
    }

    [Fact]
    public async Task An_answer_cut_at_the_output_limit_is_marked_cut_off_and_keeps_its_text()
    {
        var host = new Host();
        var vm = host.QuickAsk;
        await vm.OpenAsync(QuickAskSubject.Nothing);
        host.Transport.Answer = new[] { "It ", "cach" };
        host.Transport.CutAtOutputLimit = true;

        vm.Question = "What does m1 do?";
        await vm.SendAsync();

        var cut = Assert.Single(vm.Thread);
        Assert.Equal("It cach", cut.Answer);
        Assert.True(cut.WasCutOff);
        Assert.False(cut.WasStopped);
        Assert.Null(cut.Error);

        host.Transport.Answer = new[] { "It caches." };
        host.Transport.CutAtOutputLimit = false;
        vm.Question = "Again?";
        await vm.SendAsync();

        Assert.False(vm.Thread[^1].WasCutOff);
        Assert.Equal("It caches.", vm.Thread[^1].Answer);
    }

    [Fact]
    public async Task A_continued_chat_answer_cut_at_the_output_limit_is_marked_cut_off()
    {
        var (host, vm) = await OpenOnChatsAsync(QuickAskSubject.About(ScopedMutationId.Direct("m1")));
        ChatRow(vm).IsChosen = true;
        host.Transport.Answer = new[] { "It ", "cach" };
        host.Transport.CutAtOutputLimit = true;

        vm.Question = "Why a cache?";
        await vm.SendAsync();

        Assert.Single(host.Transport.Continued);
        var cut = Assert.Single(vm.Thread);
        Assert.Equal("It cach", cut.Answer);
        Assert.True(cut.WasCutOff);
        Assert.Null(cut.Error);
    }

    [Fact]
    public async Task The_real_transport_says_when_the_model_stopped_at_its_output_limit()
    {
        var profile = new ModelProviderConfig
        {
            ProfileName = $"QuickAskCut-{Guid.NewGuid():N}",
            ProviderId = "scripted",
            ModelName = "scripted-model",
            KeepProxyChats = true,
        };
        var transport = new LlmQuickAskTransport(FactoryWith(profile, new CutClient("Half an ", "ans", stopReason: "max_tokens")));
        var question = new[] { new LlmChatMessage(LlmRole.User, "Q") };

        var chunks = new List<QuickAskChunk>();
        await foreach (var chunk in transport.StreamAsync(profile, null, question, CancellationToken.None)) chunks.Add(chunk);

        var items = new List<PromptExecutionProgress>();
        await foreach (var item in transport.ContinueChatAsync(
            new KeptChatHandle("wbchat-planning01", profile.ProfileName, "Phase 1", null), profile, null, question,
            WonderBuild.Core.Telemetry.LlmDispatchPhases.QuickAsk, CancellationToken.None))
        {
            items.Add(item);
        }

        Assert.Equal("Half an ans", string.Concat(chunks.Where(c => !c.CutAtOutputLimit).Select(c => c.Text)));
        Assert.Same(chunks[^1], Assert.Single(chunks, c => c.CutAtOutputLimit));
        Assert.Equal(string.Empty, chunks[^1].Text);
        Assert.Contains(items, i => i.CutAtOutputLimit);

        // A complete answer carries no such chunk.
        var whole = new LlmQuickAskTransport(FactoryWith(profile, new CutClient("The whole ", "answer.", stopReason: null)));
        var wholeChunks = new List<QuickAskChunk>();
        await foreach (var chunk in whole.StreamAsync(profile, null, question, CancellationToken.None)) wholeChunks.Add(chunk);
        Assert.DoesNotContain(wholeChunks, c => c.CutAtOutputLimit);
    }

    /// <summary>Streams two chunks; with a stop reason, ends as a provider client does when the model was cut off.</summary>
    private sealed class CutClient(string first, string second, string? stopReason) : ILlmClient
    {
        public string ProviderId => "scripted";
        public string DefaultModel => "scripted";

        public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Quick Ask streams.");

        public IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("The transport reads the usage stream.");

        public async IAsyncEnumerable<LlmStreamChunk> GenerateStreamWithUsageAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.Yield();
            yield return new LlmStreamChunk(first);
            yield return new LlmStreamChunk(second, ChatHandle: request.ContinueChat);
            if (stopReason != null) yield return new LlmStreamChunk(null, LogMessage: "[OUTPUT LIMIT] cut", StopReason: stopReason);
        }
    }

    [Fact]
    public async Task The_real_transport_hands_on_a_corrected_answer_on_both_paths()
    {
        var profile = new ModelProviderConfig
        {
            ProfileName = $"QuickAskReplace-{Guid.NewGuid():N}",
            ProviderId = "scripted",
            ModelName = "scripted-model",
            KeepProxyChats = true,
        };
        var client = new ReplacingClient("Swap Beep for\n\n", "3. File", "Swap Beep for Asterisk, 3. File");
        var transport = new LlmQuickAskTransport(FactoryWith(profile, client));
        var question = new[] { new LlmChatMessage(LlmRole.User, "Q") };

        string answer = string.Empty;
        await foreach (var chunk in transport.StreamAsync(profile, null, question, CancellationToken.None))
        {
            answer = chunk.ReplacesAnswer ? chunk.Text : answer + chunk.Text;
        }

        var items = new List<PromptExecutionProgress>();
        await foreach (var item in transport.ContinueChatAsync(
            new KeptChatHandle("wbchat-planning01", profile.ProfileName, "Phase 1", null), profile, null, question,
            WonderBuild.Core.Telemetry.LlmDispatchPhases.QuickAsk, CancellationToken.None))
        {
            items.Add(item);
        }

        Assert.Equal("Swap Beep for Asterisk, 3. File", answer);
        Assert.True(client.Requests.All(r => r.ReplaceOk));
        Assert.Contains(items, i => i.ReplacesContent && i.ContentSnapshot == "Swap Beep for Asterisk, 3. File");
        Assert.Equal("Swap Beep for Asterisk, 3. File", items[^1].ContentSnapshot);
        Assert.Null(items[^1].StatusMessage);
    }

    /// <summary>Streams the given chunks, then replaces them with the final answer, as the gateway does after a rewrite.</summary>
    private sealed class ReplacingClient : ILlmClient
    {
        private readonly string[] _streamed;
        private readonly string _final;

        public ReplacingClient(string first, string second, string final)
        {
            _streamed = new[] { first, second };
            _final = final;
        }

        public List<LlmRequest> Requests { get; } = new();
        public string ProviderId => "scripted";
        public string DefaultModel => "scripted";

        public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Quick Ask streams.");

        public IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("The transport reads the usage stream.");

        public async IAsyncEnumerable<LlmStreamChunk> GenerateStreamWithUsageAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            Requests.Add(request);
            await Task.Yield();
            foreach (string text in _streamed) yield return new LlmStreamChunk(text);
            yield return new LlmStreamChunk(null, ReplacementContent: _final, ChatHandle: request.ContinueChat);
        }
    }

    // LlmServiceFactory caches clients by profile name in a private dictionary; seeding it keeps the call off the network.
    private static LlmServiceFactory FactoryWith(ModelProviderConfig profile, ILlmClient client)
    {
        var factory = new LlmServiceFactory(TestSettings.NewManager());
        var field = typeof(LlmServiceFactory).GetField("_clients", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("LlmServiceFactory._clients was renamed; update this test seam.");
        ((System.Collections.Concurrent.ConcurrentDictionary<string, ILlmClient>)field.GetValue(factory)!)[profile.ProfileName] = client;
        return factory;
    }

    /// <summary>Answers the discovery call with the given requisition.</summary>
    private sealed class RequisitionClient : ILlmClient
    {
        private readonly string _requisition;

        public RequisitionClient(string requisition) => _requisition = requisition;

        public string ProviderId => "scripted";
        public string DefaultModel => "scripted";

        public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Discovery streams.");

        public async IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.Yield();
            yield return _requisition;
        }
    }

    // --- Fakes ---

    private sealed class FakeWindow : IQuickAskWindowService
    {
        public QuickAskViewModel? Shown { get; private set; }
        public void Show(QuickAskViewModel quickAsk) => Shown = quickAsk;
    }

    private sealed class FakeSources : IQuickAskSources
    {
        public const string Outline = "[outline] class Cache { Get }";

        public bool IsEditorConnected { get; set; } = true;
        public Dictionary<string, string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<string> GetJournalAsync(CancellationToken ct) => Task.FromResult("Turn 1: added the store.");
        public List<IReadOnlyList<string>?> OutlineRequests { get; } = new();

        /// <summary>When set, the outline is not returned until it completes.</summary>
        public TaskCompletionSource? OutlineGate { get; set; }

        /// <summary>When it holds answers, each outline read takes the next one: its text once its gate completes.</summary>
        public Queue<(TaskCompletionSource Gate, string Text)> OutlineAnswers { get; } = new();

        public async Task<string> GetOutlineAsync(IReadOnlyList<string>? scopePatterns, CancellationToken ct)
        {
            OutlineRequests.Add(scopePatterns);
            if (OutlineAnswers.TryDequeue(out var answer))
            {
                await answer.Gate.Task;
                return answer.Text;
            }
            if (OutlineGate is { } gate) await gate.Task;
            return Outline;
        }

        public Task<string> ReadFilesAsync(IReadOnlyList<string> files, CancellationToken ct) =>
            Task.FromResult(string.Join("\n", files.Where(Files.ContainsKey).Select(f => $"[File: {f}]\n{Files[f]}")));

        public Task<string?> GetStagedTaskPromptAsync(CancellationToken ct) => Task.FromResult<string?>(TaskPrompt);

        public const string TaskPrompt = "Put a cache in front of the store, sized by config.";
        public const string FoundText = "[found] class Cache { /* found body */ }";

        private readonly TaskCompletionSource _findStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public QuickAskFoundFiles Found { get; set; } = new(FoundText, new[] { "src/Cache.cs", "src\\Store.cs" });
        public bool BlockFind { get; set; }
        public List<(string Question, string ProfileName, string? Level)> FindCalls { get; } = new();
        public Task FindStarted => _findStarted.Task;

        public async Task<QuickAskFoundFiles> FindFilesAsync(
            string question, ModelProviderConfig profile, string? reasoningLevel, IReadOnlyList<string>? scopePatterns, CancellationToken ct)
        {
            FindCalls.Add((question, profile.ProfileName, reasoningLevel));
            _findStarted.TrySetResult();
            if (BlockFind) await Task.Delay(Timeout.Infinite, ct);
            return Found;
        }
    }

    private sealed class FakeAppChoice : IModelChoice
    {
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
        public System.Collections.ObjectModel.ObservableCollection<string> AvailableProfiles { get; } = new() { "Flash", "Pro" };
        public string? SelectedProfileName { get; set; }
        public System.Collections.ObjectModel.ObservableCollection<string> AvailableReasoningLevels { get; } = new() { "None", "Low", "Medium", "High" };
        public string SelectedReasoningLevel { get; set; } = "None";
        public int ReasoningSliderMaximum => AvailableReasoningLevels.Count - 1;
        public int ReasoningSliderIndex { get; set; }
        public System.Windows.Input.ICommand CycleReasoningLevelCommand { get; } = new WonderBuild.Presentation.Common.RelayCommand(() => { });
    }

    private sealed class FakeCatalog : IModelProfileCatalog
    {
        /// <summary>The profiles that keep proxy chats (a local proxy).</summary>
        public HashSet<string> Keeping { get; } = new(StringComparer.OrdinalIgnoreCase);

        public ModelProviderConfig? Find(string? profileName)
        {
            string name = string.IsNullOrWhiteSpace(profileName) ? "Default" : profileName;
            return new() { ProfileName = name, ModelName = "fake-model", KeepProxyChats = Keeping.Contains(name) };
        }
    }

    private sealed class FakeTransport : IQuickAskTransport
    {
        private readonly TaskCompletionSource _firstChunk = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IReadOnlyList<string> Answer { get; set; } = new[] { "ok" };

        /// <summary>When set, the answer ends with this whole answer replacing the streamed chunks.</summary>
        public string? Replacement { get; set; }

        /// <summary>When set, the model stopped at its output limit after the last chunk.</summary>
        public bool CutAtOutputLimit { get; set; }
        public bool BlockAfterFirst { get; set; }
        public List<IReadOnlyList<LlmChatMessage>> Sent { get; } = new();
        public Task FirstChunkSent => _firstChunk.Task;

        public async IAsyncEnumerable<QuickAskChunk> StreamAsync(
            ModelProviderConfig profile, string? reasoningEffort, IReadOnlyList<LlmChatMessage> messages, [EnumeratorCancellation] CancellationToken ct)
        {
            Sent.Add(messages);
            for (int i = 0; i < Answer.Count; i++)
            {
                yield return new QuickAskChunk(Answer[i]);
                _firstChunk.TrySetResult();
                if (BlockAfterFirst) await Task.Delay(Timeout.Infinite, ct);
            }

            if (Replacement != null) yield return new QuickAskChunk(Replacement, ReplacesAnswer: true);
            if (CutAtOutputLimit) yield return new QuickAskChunk(string.Empty, CutAtOutputLimit: true);
        }

        public List<(KeptChatHandle Chat, string ProfileName, IReadOnlyList<LlmChatMessage> Messages, string PhaseName)> Continued { get; } = new();

        /// <summary>The chat id the gateway answers a continued chat with; null for an answer without a handle.</summary>
        public string? NextHandle { get; set; } = "wbchat-next000001";

        /// <summary>When set, the call fails with this reason as an <c>Error:</c> status instead of answering.</summary>
        public string? FailWith { get; set; }

        public async IAsyncEnumerable<PromptExecutionProgress> ContinueChatAsync(
            KeptChatHandle chat, ModelProviderConfig profile, string? reasoningEffort, IReadOnlyList<LlmChatMessage> messages, string phaseName,
            [EnumeratorCancellation] CancellationToken ct)
        {
            Continued.Add((chat, profile.ProfileName, messages, phaseName));
            await Task.Yield();
            if (FailWith != null)
            {
                yield return new PromptExecutionProgress(string.Empty, StatusMessage: "Error: " + FailWith);
                yield break;
            }

            var answer = new System.Text.StringBuilder();
            foreach (string chunk in Answer)
            {
                answer.Append(chunk);
                yield return new PromptExecutionProgress(answer.ToString(), Chunk: chunk);
            }

            if (CutAtOutputLimit) yield return new PromptExecutionProgress(answer.ToString(), CutAtOutputLimit: true);

            yield return new PromptExecutionProgress(answer.ToString(),
                KeptChat: NextHandle == null ? null : new KeptChatHandle(NextHandle, profile.ProfileName, phaseName, null));
        }
    }
}
