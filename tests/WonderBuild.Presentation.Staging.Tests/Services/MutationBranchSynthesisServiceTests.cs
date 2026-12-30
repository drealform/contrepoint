using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Staging.Abstractions;
using WonderBuild.Presentation.Staging.Services;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using WonderBuild.Presentation.Tests;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Presentation.Staging.Tests.Services;

/// <summary>
/// Drives <see cref="MutationBranchSynthesisService"/> through the real synthesis phase (parallel mode) with a fake
/// <see cref="ILlmClient"/> at the transport boundary and a recording <see cref="IStagingSynthesisTarget"/>.
/// </summary>
public sealed class MutationBranchSynthesisServiceTests
{
    private const string MainProfile = "Main";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private readonly UserSettingsManager _settings = TestSettings.NewManager();
    private readonly LlmServiceFactory _factory;
    private readonly FakeLlmClient _client = new();
    private readonly FakeEditorPeripheral _peripheral = new();
    private readonly TestDiagnosticsLogSink _log = new();
    private readonly RecordingSynthesisTarget _target = new();
    private readonly FakeProfileProvider _profiles = new() { Profile = new ModelProviderConfig { ProfileName = MainProfile, ModelName = "m" } };

    public MutationBranchSynthesisServiceTests()
    {
        // The service passes its settings' synthesis mode to the phase.
        _settings.Current.MutationSynthesisMode = MutationSynthesisMode.Parallel;
        _factory = new LlmServiceFactory(_settings);
        SeedClient(_factory, MainProfile, _client);
    }

    private MutationBranchSynthesisService CreateService(PromptCacheLedger? ledger = null) =>
        new(_factory, TestPrompts.Catalog, _peripheral, _settings, _log, ledger);

    // ================= RETRY =================

    [Fact]
    public async Task Retry_of_an_unknown_mutation_logs_and_touches_nothing()
    {
        await CreateService().RetryMutationSynthesisAsync(ScopedMutationId.Direct("ghost"), _target, _profiles);

        Assert.Contains(_log.Messages, m => m.Contains("[RETRY ERROR]") && m.Contains("ghost"));
        Assert.Empty(_target.Results);
        Assert.Empty(_target.Errors);
        Assert.Equal(0, _client.CallCount);
    }

    [Theory]
    [InlineData(MutationAction.DeleteSymbol)]
    [InlineData(MutationAction.DeleteFile)]
    public async Task Retry_of_a_delete_that_needs_no_code_is_made_ready_without_a_model_call(MutationAction action)
    {
        var vertex = _target.Add(new MutationVertex { Id = "m1", ScopeId = "alt1", Action = action, SearchAnchor = "anchor1", FilePath = "A.cs" });

        await CreateService().RetryMutationSynthesisAsync(vertex.ScopedId, _target, _profiles);

        var result = Assert.Single(_target.Results);
        Assert.Equal("alt1:m1", result.TargetId);
        Assert.Equal(string.Empty, result.ReplacementCode);
        Assert.Equal("anchor1", result.SearchAnchor);
        Assert.True(result.Succeeded);
        Assert.Equal(0, _client.CallCount);
    }

    [Fact]
    public async Task Retry_without_an_active_profile_marks_the_mutation_failed()
    {
        var vertex = _target.Add(NewVertex("m1"));
        _profiles.Profile = null;

        await CreateService().RetryMutationSynthesisAsync(vertex.ScopedId, _target, _profiles);

        var error = Assert.Single(_target.Errors);
        Assert.Equal(vertex.ScopedId, error.Id);
        Assert.Equal("No active agent profile configured.", error.Message);
        Assert.Equal(0, _client.CallCount);
    }

    [Fact]
    public async Task Retry_synthesizes_the_code_and_hands_it_to_the_target()
    {
        var vertex = _target.Add(NewVertex("m1", scopeId: "alt1"));
        vertex.ErrorMessage = "previous failure";
        bool synthesizingDuringCall = false;
        _client.Respond = (id, _) =>
        {
            synthesizingDuringCall = vertex.IsSynthesizing;
            return Task.FromResult(CodeJson(id, "int Answer() => 42;"));
        };

        await CreateService().RetryMutationSynthesisAsync(vertex.ScopedId, _target, _profiles);

        Assert.True(synthesizingDuringCall);
        Assert.Null(vertex.ErrorMessage);
        var result = Assert.Single(_target.Results);
        Assert.Equal("m1", result.TargetId);
        Assert.True(result.Succeeded);
        Assert.Equal("int Answer() => 42;", result.ReplacementCode);
        Assert.True(vertex.IsLoaded);
        Assert.Empty(_target.Errors);
        Assert.Contains("Request: Targeted mutation retry", Assert.Single(_client.Prompts));
        Assert.Contains(_log.Messages, m => m.Contains("Retrying synthesis for 'SymbolM1' (m1)"));
    }

    // A retried Craft change was generated with the method implemented: the retry lacked the Craft synthesis rules.
    [Theory]
    [InlineData("CRAFTSMAN STUB: Filter.Evaluate. Contract: ...", true)]
    [InlineData("Change m1", false)]
    public async Task Retry_of_a_craft_change_keeps_the_craft_synthesis_rules(string description, bool craft)
    {
        var vertex = NewVertex("m1");
        vertex.Description = description;
        _target.Add(vertex);
        _client.Respond = (id, _) => Task.FromResult(CodeJson(id, "int Answer() => 42;"));

        await CreateService().RetryMutationSynthesisAsync(vertex.ScopedId, _target, _profiles);

        string prompt = Assert.Single(_client.Prompts);
        Assert.Equal(craft, prompt.Contains("MODE: CRAFTSMAN'S STUB"));
    }

    [Fact]
    public async Task Retry_records_the_model_output_under_the_mutation_scope()
    {
        var vertex = _target.Add(NewVertex("m1", scopeId: "alt1"));
        _client.Respond = (id, _) => Task.FromResult(CodeJson(id, "int X() => 1;"));

        await CreateService().RetryMutationSynthesisAsync(vertex.ScopedId, _target, _profiles);

        Assert.NotEmpty(_target.ModelOutputs);
        Assert.All(_target.ModelOutputs, o => Assert.Equal("alt1", o.ScopeId));
    }

    [Theory]
    [InlineData(true, "empty")]               // the model answered, but with no code
    [InlineData(false, "provider down")]      // the provider call failed
    public async Task Retry_that_leaves_the_mutation_without_code_keeps_the_reason_the_result_carried(bool answers, string reason)
    {
        var vertex = _target.Add(NewVertex("m1"));
        _client.Respond = answers
            ? (id, _) => Task.FromResult(CodeJson(id, ""))
            : (_, _) => throw new InvalidOperationException("provider down");

        await CreateService().RetryMutationSynthesisAsync(vertex.ScopedId, _target, _profiles);

        Assert.False(Assert.Single(_target.Results).Succeeded);
        // The failed result already put its own reason on the mutation; the generic text must not replace it.
        Assert.Empty(_target.Errors);
        Assert.Contains(reason, vertex.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Retry_marks_the_mutation_failed_when_the_client_cannot_be_created()
    {
        var vertex = _target.Add(NewVertex("m1"));
        _profiles.Profile = new ModelProviderConfig { ProfileName = "Broken", ProviderId = "ollama", BaseUrl = "not a url", ModelName = "m" };

        await CreateService().RetryMutationSynthesisAsync(vertex.ScopedId, _target, _profiles);

        var error = Assert.Single(_target.Errors);
        Assert.Equal(vertex.ScopedId, error.Id);
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
        Assert.Empty(_target.Results);
        Assert.Equal(0, _client.CallCount);
    }

    [Fact]
    public async Task Retry_reads_the_file_through_the_editor_and_keeps_that_text_as_the_changes_own_baseline()
    {
        using var file = new TempFile("// DISK-MARKER");
        var vertex = _target.Add(NewVertex("m1", scopeId: "alt1", filePath: file.Path));
        _peripheral.ReadFilesBatchHandler = (paths, _) => Task.FromResult<IReadOnlyList<(string FilePath, string Content)>>(
            paths.Select(p => (p, "// EDITOR-TEXT with unsaved edits")).ToList());
        _client.Respond = (id, _) => Task.FromResult(CodeJson(id, "int X() => 1;"));

        await CreateService().RetryMutationSynthesisAsync(vertex.ScopedId, _target, _profiles);

        string prompt = Assert.Single(_client.Prompts);
        Assert.Contains("EDITOR-TEXT", prompt);
        Assert.DoesNotContain("DISK-MARKER", prompt);
        Assert.Equal(new FileBaseline(file.Path, "// EDITOR-TEXT with unsaved edits", "alt1:m1"), Assert.Single(_target.StoredBaselines));
    }

    [Fact]
    public async Task Retry_reads_the_file_from_disk_only_while_the_editor_is_not_connected()
    {
        using var file = new TempFile("// DISK-TEXT");
        var vertex = _target.Add(NewVertex("m1", filePath: file.Path));
        _peripheral.IsConnected = false;
        _peripheral.ReadFilesBatchHandler = (_, _) => throw new InvalidOperationException("The editor must not be asked.");
        _client.Respond = (id, _) => Task.FromResult(CodeJson(id, "int X() => 1;"));

        await CreateService().RetryMutationSynthesisAsync(vertex.ScopedId, _target, _profiles);

        Assert.Equal("// DISK-TEXT", Assert.Single(_target.StoredBaselines).Text);
    }

    [Theory]
    [InlineData(true)]   // generated from the cached run context: the file-level baseline still holds
    [InlineData(false)]  // generation failed: the change keeps the baseline it had
    public async Task Retry_keeps_no_own_baseline_when_the_code_was_not_generated_from_the_text_read(bool cachedRun)
    {
        using var file = new TempFile("on disk");
        var vertex = _target.Add(NewVertex("m1", filePath: file.Path));
        _peripheral.ReadFilesBatchHandler = (paths, _) => Task.FromResult<IReadOnlyList<(string FilePath, string Content)>>(
            paths.Select(p => (p, "// EDITOR-TEXT")).ToList());
        _client.Respond = cachedRun ? (id, _) => Task.FromResult(CodeJson(id, "int X() => 1;")) : (_, _) => throw new InvalidOperationException("provider down");
        PromptCacheLedger? ledger = null;
        if (cachedRun)
        {
            ledger = new PromptCacheLedger();
            // The planning run of this change: its context holds the change's file.
            ledger.StoreActiveRunContext(new LedgerSnapshot("system", string.Empty), new RunSegment($"[File: {file.Path}]\n// CACHED-RUN-MARKER"));
        }

        await CreateService(ledger).RetryMutationSynthesisAsync(vertex.ScopedId, _target, _profiles);

        Assert.Single(_target.Results);
        Assert.Empty(_target.StoredBaselines);
    }

    [Fact]
    public async Task A_change_in_conflict_is_regenerated_from_the_file_read_again_even_while_the_run_is_cached()
    {
        using var file = new TempFile("on disk");
        var vertex = _target.Add(NewVertex("m1", filePath: file.Path));
        _peripheral.ReadFilesBatchHandler = (paths, _) => Task.FromResult<IReadOnlyList<(string FilePath, string Content)>>(
            paths.Select(p => (p, "// EDITOR-TEXT edited since")).ToList());
        _client.Respond = (id, _) => Task.FromResult(CodeJson(id, "int X() => 1;"));
        var ledger = new PromptCacheLedger();
        // The planning run of this change still holds the file as it was then.
        ledger.StoreActiveRunContext(new LedgerSnapshot("system", string.Empty), new RunSegment($"[File: {file.Path}]\n// CACHED-RUN-MARKER"));

        await CreateService(ledger).RetryMutationSynthesisAsync(vertex.ScopedId, _target, _profiles, readFilesAgain: true);

        string prompt = Assert.Single(_client.Prompts);
        Assert.Contains("EDITOR-TEXT edited since", prompt);
        Assert.DoesNotContain("CACHED-RUN-MARKER", prompt);
        // The new code was made from the text read: that text is its baseline, so applying it checks against today's file.
        Assert.Equal("// EDITOR-TEXT edited since", Assert.Single(_target.StoredBaselines).Text);
    }

    [Theory]
    [InlineData("retry")]                   // the change's file is known, but the run is not in memory (after a restart)
    [InlineData("retry, no file")]
    [InlineData("from the current code")]   // the run is in memory; its files are read again
    [InlineData("alternative")]
    [InlineData("batch")]
    [InlineData("batch, no file")]
    public async Task Code_made_without_the_runs_context_still_follows_the_workspace_knowledge(string how)
    {
        using var file = new TempFile("// WIDGET-TEXT");
        _peripheral.GetWorkspaceKnowledgeHandler = _ => Task.FromResult<IReadOnlyList<WorkspaceKnowledgeFile>>([new("agents.md", "KNOWLEDGE-RULE: no var")]);
        _peripheral.ReadFilesBatchHandler = (paths, _) => Task.FromResult<IReadOnlyList<(string FilePath, string Content)>>(
            paths.Where(File.Exists).Select(p => (p, File.ReadAllText(p))).ToList());
        var ledger = new PromptCacheLedger();
        if (how == "from the current code") ledger.StoreActiveRunContext(new LedgerSnapshot("system", string.Empty), new RunSegment($"[File: {file.Path}]"));
        var service = CreateService(ledger);
        var change = _target.Add(how.EndsWith("no file", StringComparison.Ordinal) ? NewVertex("m1") : NewVertex("m1", filePath: file.Path));

        if (how.StartsWith("batch", StringComparison.Ordinal)) await service.SynthesizeMutationsBatchAsync([change], "Task", _target, _profiles);
        else if (how == "alternative") await service.SynthesizeAlternativeBranchAsync(Alternative("alt1", "m1"), _target, _profiles);
        else await service.RetryMutationSynthesisAsync(change.ScopedId, _target, _profiles, readFilesAgain: how == "from the current code");

        var request = Assert.Single(_client.Requests);
        Assert.Contains("KNOWLEDGE-RULE: no var", string.Join("\n", request.Messages.Select(m => m.Content)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the change edits the document itself: sent whole, as a file like any other
    public async Task Regenerated_code_gets_the_documents_the_run_read_as_rules(bool editsTheDocument)
    {
        using var folder = new TempFile("unused");
        string docs = Directory.CreateDirectory(folder.Path + "-ws/docs").FullName;
        string document = Path.Combine(docs, "billing.md");
        string text = new string('b', KnowledgeDocuments.MaxChars) + "TAIL";
        await File.WriteAllTextAsync(document, text);
        _peripheral.GetWorkspaceKnowledgeHandler = _ => Task.FromResult<IReadOnlyList<WorkspaceKnowledgeFile>>([new("CONTREPOINT.md", "docs/billing.md — read for invoice rules")]);
        _peripheral.ReadFilesBatchHandler = (paths, _) => Task.FromResult<IReadOnlyList<(string FilePath, string Content)>>(paths.Select(p => (p, text)).ToList());
        var change = NewVertex("m1", filePath: editsTheDocument ? document : folder.Path);

        await CreateService().SynthesizeMutationsBatchAsync([change], "Task", _target, _profiles, contextFiles: [document]);

        string prompt = Assert.Single(_client.Prompts);
        Assert.Equal(!editsTheDocument, prompt.Contains(KnowledgeDocuments.FollowNote));
        Assert.Equal(!editsTheDocument, prompt.Contains("docs/billing.md (first 16000 characters)]"));
        Directory.Delete(folder.Path + "-ws", recursive: true);
    }

    [Fact]
    public async Task A_file_the_run_names_by_its_full_path_and_the_change_by_its_workspace_path_is_sent_once()
    {
        using var file = new TempFile("// ONLY-ONCE");
        string workspaceName = Path.GetFileName(file.Path);
        _peripheral.GetWorkspaceInfoHandler = _ => Task.FromResult<WorkspaceInfoPayload?>(new WorkspaceInfoPayload(true, Path.GetDirectoryName(file.Path), "ws"));
        _peripheral.ReadFilesBatchHandler = (paths, _) => Task.FromResult<IReadOnlyList<(string FilePath, string Content)>>(
            paths.Select(p => (p, "// ONLY-ONCE")).ToList());
        var change = NewVertex("m1", filePath: workspaceName);

        await CreateService().SynthesizeMutationsBatchAsync([change], "Task", _target, _profiles, contextFiles: [file.Path.Replace('\\', '/')]);

        string prompt = Assert.Single(_client.Prompts);
        Assert.Equal(2, prompt.Split("// ONLY-ONCE").Length);
        Assert.Contains($"[File: {workspaceName}]", prompt);
    }

    private sealed class TempFile : IDisposable
    {
        public TempFile(string content)
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"wb-retry-{Guid.NewGuid():N}.cs");
            File.WriteAllText(Path, content);
        }

        public string Path { get; }

        public void Dispose() => File.Delete(Path);
    }

    [Fact]
    public async Task Retry_falls_back_to_the_active_editor_when_the_file_is_not_on_disk()
    {
        var vertex = _target.Add(NewVertex("m1", filePath: Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.cs")));
        _peripheral.GetActiveEditorContextHandler = _ => Task.FromResult<ActiveFileData?>(Editor("// EDITOR-MARKER"));

        await CreateService().RetryMutationSynthesisAsync(vertex.ScopedId, _target, _profiles);

        Assert.Contains("// EDITOR-MARKER", Assert.Single(_client.Prompts));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_Manual_change_without_a_file_does_not_take_the_text_of_the_open_editor(bool isBatch)
    {
        var vertex = _target.Add(new MutationVertex { Id = "h1", TargetSymbol = "Docker", Description = "Start it", Action = MutationAction.Manual });
        int editorReads = 0;
        _peripheral.GetActiveEditorContextHandler = _ =>
        {
            editorReads++;
            return Task.FromResult<ActiveFileData?>(Editor("// EDITOR-MARKER"));
        };

        if (isBatch) await CreateService().SynthesizeMutationsBatchAsync(new[] { vertex }, "By hand", _target, _profiles);
        else await CreateService().RetryMutationSynthesisAsync(vertex.ScopedId, _target, _profiles);

        Assert.Equal(0, editorReads);
    }

    [Fact]
    public async Task Retry_that_fails_while_it_reads_its_file_says_so_and_can_be_tried_again()
    {
        var vertex = _target.Add(NewVertex("m1"));
        _peripheral.GetActiveEditorContextHandler = _ => throw new IOException("the editor went away");

        await CreateService().RetryMutationSynthesisAsync(vertex.ScopedId, _target, _profiles);

        Assert.Contains("the editor went away", Assert.Single(_target.Errors).Message);
        Assert.False(vertex.IsSynthesizing);

        _peripheral.GetActiveEditorContextHandler = _ => Task.FromResult<ActiveFileData?>(Editor("// EDITOR-MARKER"));
        await CreateService().RetryMutationSynthesisAsync(vertex.ScopedId, _target, _profiles);
        Assert.Equal(1, _client.CallCount);
    }

    [Fact]
    public async Task Retry_cancelled_mid_call_marks_the_mutation_failed_and_does_not_throw()
    {
        var vertex = _target.Add(NewVertex("m1"));
        var called = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _client.Respond = async (_, ct) =>
        {
            called.TrySetResult();
            await Task.Delay(System.Threading.Timeout.Infinite, ct);
            return string.Empty;
        };
        using var cts = new CancellationTokenSource();
        var service = CreateService();

        var run = service.RetryMutationSynthesisAsync(vertex.ScopedId, _target, _profiles, cts.Token);
        await called.Task.WaitAsync(Wait);
        cts.Cancel();
        await run.WaitAsync(Wait);

        Assert.Equal(vertex.ScopedId, Assert.Single(_target.Errors).Id);
        Assert.False(vertex.IsLoaded);
        Assert.False(service.IsBusy);
    }

    // ================= CONTEXT AND PROFILE (shared by all three entry points) =================

    [Fact]
    public async Task The_cached_planning_run_context_is_reused_instead_of_the_editor()
    {
        var ledger = new PromptCacheLedger();
        ledger.StoreActiveRunContext(new LedgerSnapshot("system", string.Empty), new RunSegment("// CACHED-RUN-MARKER"));
        _peripheral.GetActiveEditorContextHandler = _ => Task.FromResult<ActiveFileData?>(Editor("// EDITOR-MARKER"));

        await CreateService(ledger).SynthesizeMutationsBatchAsync(new[] { NewVertex("m1") }, "Task", _target, _profiles);

        string prompt = Assert.Single(_client.Prompts);
        Assert.Contains("// CACHED-RUN-MARKER", prompt);
        Assert.DoesNotContain("// EDITOR-MARKER", prompt);
    }

    [Fact]
    public async Task A_ledger_without_a_stored_run_falls_back_to_the_editor_context()
    {
        var ledger = new PromptCacheLedger();
        _peripheral.GetActiveEditorContextHandler = _ => Task.FromResult<ActiveFileData?>(Editor("// EDITOR-MARKER"));

        await CreateService(ledger).SynthesizeMutationsBatchAsync(new[] { NewVertex("m1") }, "Task", _target, _profiles);

        string prompt = Assert.Single(_client.Prompts);
        Assert.Contains("// EDITOR-MARKER", prompt);
        Assert.DoesNotContain("// CACHED-RUN-MARKER", prompt);
    }

    [Theory]
    [InlineData(null, "low", "low")]
    [InlineData("[None]", "low", "low")]
    [InlineData("high", "low", "high")]
    public async Task The_synthesis_thinking_level_overrides_the_selected_one_when_configured(
        string? synthesisEffort, string selected, string expected)
    {
        _profiles.Profile = _profiles.Profile! with { SynthesisReasoningEffort = synthesisEffort };
        _profiles.SelectedReasoningLevel = selected;

        await CreateService().SynthesizeMutationsBatchAsync(new[] { NewVertex("m1") }, "Task", _target, _profiles);

        Assert.Equal(expected, Assert.Single(_client.Requests).ReasoningEffort);
    }

    [Fact]
    public async Task A_configured_synthesis_profile_runs_on_its_own_client()
    {
        var synthClient = new FakeLlmClient();
        SeedClient(_factory, "Synth", synthClient);
        _settings.Current.AgentProfiles = new List<ModelProviderConfig>
        {
            new() { ProfileName = "Synth", ModelName = "synth-model" }
        };
        _profiles.Profile = _profiles.Profile! with { SynthesisProfileName = "Synth" };

        await CreateService().SynthesizeMutationsBatchAsync(new[] { NewVertex("m1") }, "Task", _target, _profiles);

        Assert.Equal(1, synthClient.CallCount);
        Assert.Equal("synth-model", Assert.Single(synthClient.Requests).ModelOverride);
        Assert.Equal(0, _client.CallCount);
    }

    // ================= ALTERNATIVE BRANCH =================

    [Fact]
    public async Task An_alternative_without_targets_makes_no_model_call()
    {
        var option = new PlanAlternative("alt1", "Empty", "desc", false, Array.Empty<MutationTarget>());

        await CreateService().SynthesizeAlternativeBranchAsync(option, _target, _profiles);

        Assert.Equal(0, _client.CallCount);
        Assert.Empty(_target.Results);
        Assert.Empty(_target.Errors);
    }

    [Fact]
    public async Task An_alternative_without_an_active_profile_logs_and_makes_no_model_call()
    {
        _profiles.Profile = null;

        await CreateService().SynthesizeAlternativeBranchAsync(Alternative("alt1", "m1"), _target, _profiles);

        Assert.Contains(_log.Messages, m => m.Contains("[ERROR]") && m.Contains("No active profile configured"));
        Assert.Equal(0, _client.CallCount);
        Assert.Empty(_target.Errors);
    }

    [Fact]
    public async Task An_alternative_synthesizes_every_target_and_records_output_under_its_id()
    {
        _client.Respond = (id, _) => Task.FromResult(CodeJson(id, $"int {id}() => 1;"));

        await CreateService().SynthesizeAlternativeBranchAsync(Alternative("alt1", "m1", "m2"), _target, _profiles);

        Assert.Equal(new[] { "m1", "m2" }, _target.Results.Select(r => r.TargetId).OrderBy(x => x));
        Assert.All(_target.Results, r => Assert.True(r.Succeeded));
        Assert.Equal("int m2() => 1;", _target.Results.Single(r => r.TargetId == "m2").ReplacementCode);
        Assert.NotEmpty(_target.ModelOutputs);
        Assert.All(_target.ModelOutputs, o => Assert.Equal("alt1", o.ScopeId));
        Assert.All(_client.Prompts, p => Assert.Contains("Request: Synthesize alternative branch: Approach alt1", p));
        Assert.Contains(_log.Messages, m => m.Contains("Synthesizing 2 mutation(s) for alternative 'Approach alt1'"));
        Assert.Contains(_log.Messages, m => m.Contains("[MUTATION DONE]"));
        Assert.Empty(_target.Errors);
    }

    [Fact]
    public async Task An_interrupted_alternative_marks_only_the_targets_still_without_code()
    {
        var (run, cts, service) = StartWithM2Hanging((s, ct) => s.SynthesizeAlternativeBranchAsync(Alternative("alt1", "m1", "m2"), _target, _profiles, ct));

        await _target.ResultArrived("m1").WaitAsync(Wait);
        cts.Cancel();
        await run.WaitAsync(Wait);

        Assert.Equal("m2", Assert.Single(_target.Errors).Id.MutationId);
        Assert.Contains(_log.Messages, m => m.Contains("Failed to synthesize alternative branch 'Approach alt1'"));
        Assert.False(service.IsBusy);
    }

    // ================= BATCH OF UNLOADED MUTATIONS =================

    [Fact]
    public async Task An_empty_batch_does_nothing_and_never_reports_busy()
    {
        var service = CreateService();
        int busyChanges = 0;
        service.BusyChanged += () => busyChanges++;

        await service.SynthesizeMutationsBatchAsync(Array.Empty<MutationVertex>(), "Task", _target, _profiles);

        Assert.Equal(0, busyChanges);
        Assert.Equal(0, _client.CallCount);
    }

    [Fact]
    public async Task A_batch_without_an_active_profile_logs_and_makes_no_model_call()
    {
        _profiles.Profile = null;

        await CreateService().SynthesizeMutationsBatchAsync(new[] { NewVertex("m1") }, "Task", _target, _profiles);

        Assert.Contains(_log.Messages, m => m.Contains("[ERROR]") && m.Contains("No active profile configured"));
        Assert.Equal(0, _client.CallCount);
    }

    [Fact]
    public async Task A_batch_synthesizes_every_mutation_with_the_task_title_as_request()
    {
        _client.Respond = (id, _) => Task.FromResult(CodeJson(id, $"int {id}() => 2;"));
        var mutations = new[] { NewVertex("m1"), NewVertex("m2"), NewVertex("m3") };

        await CreateService().SynthesizeMutationsBatchAsync(mutations, "Add caching", _target, _profiles);

        Assert.Equal(new[] { "m1", "m2", "m3" }, _target.Results.Select(r => r.TargetId).OrderBy(x => x));
        Assert.All(_target.Results, r => Assert.True(r.Succeeded));
        Assert.Equal(3, _client.CallCount);
        Assert.All(_client.Prompts, p => Assert.Contains("Request: Synthesize mutations: Add caching", p));
        Assert.Contains(_log.Messages, m => m.Contains("Synthesizing 3 mutation(s) for 'Add caching'"));
    }

    [Fact]
    public async Task A_batch_after_a_restart_reads_the_change_sets_files_again_instead_of_another_runs_context()
    {
        // The cache holds the latest run only: here another task's. The change set read helper.cs and edits widget.cs.
        using var helper = new TempFile("// HELPER-TEXT");
        using var widget = new TempFile("// WIDGET-TEXT");
        var ledger = new PromptCacheLedger();
        ledger.StoreActiveRunContext(new LedgerSnapshot("system", string.Empty), new RunSegment("// OTHER-RUN-MARKER"));
        _peripheral.ReadFilesBatchHandler = (paths, _) => Task.FromResult<IReadOnlyList<(string FilePath, string Content)>>(
            paths.Select(p => (p, File.ReadAllText(p))).ToList());
        _client.Respond = (id, _) => Task.FromResult(CodeJson(id, "int X() => 1;"));
        var change = NewVertex("m1", filePath: widget.Path);

        await CreateService(ledger).SynthesizeMutationsBatchAsync(new[] { change }, "Task", _target, _profiles, contextFiles: new[] { helper.Path });

        string prompt = Assert.Single(_client.Prompts);
        Assert.Contains("// HELPER-TEXT", prompt);
        Assert.Contains("// WIDGET-TEXT", prompt);
        Assert.DoesNotContain("// OTHER-RUN-MARKER", prompt);
        // The change was generated from the text read: that text is its baseline.
        Assert.Equal(new FileBaseline(widget.Path, "// WIDGET-TEXT", FileBaselineStore.Key(change.ScopedId)), Assert.Single(_target.StoredBaselines));
    }

    [Fact]
    public async Task A_batch_reuses_the_planning_runs_context_while_it_holds_every_file_of_the_change_set()
    {
        var ledger = new PromptCacheLedger();
        ledger.StoreActiveRunContext(new LedgerSnapshot("system", string.Empty),
            new RunSegment("[File: Src/Helper.cs]\n[File: Src/Widget.cs]\n// CACHED-RUN-MARKER"));
        _peripheral.ReadFilesBatchHandler = (_, _) => throw new InvalidOperationException("The files must not be read again.");
        _client.Respond = (id, _) => Task.FromResult(CodeJson(id, "int X() => 1;"));

        await CreateService(ledger).SynthesizeMutationsBatchAsync(new[] { NewVertex("m1") }, "Task", _target, _profiles, contextFiles: new[] { @"Src\Helper.cs" });

        Assert.Contains("// CACHED-RUN-MARKER", Assert.Single(_client.Prompts));
        Assert.Empty(_target.StoredBaselines);
    }

    [Theory]
    [InlineData("alt1", "alt1", "alt1")]
    [InlineData("direct", "direct", "direct")]
    [InlineData("alt1", "alt2", null)]
    public async Task A_batch_records_model_output_under_the_scope_its_mutations_share(string scope1, string scope2, string? expected)
    {
        _client.Respond = (id, _) => Task.FromResult(CodeJson(id, "int X() => 3;"));
        var mutations = new[] { NewVertex("m1", scopeId: scope1), NewVertex("m2", scopeId: scope2) };

        await CreateService().SynthesizeMutationsBatchAsync(mutations, "Task", _target, _profiles);

        Assert.NotEmpty(_target.ModelOutputs);
        Assert.All(_target.ModelOutputs, o => Assert.Equal(expected, o.ScopeId));
    }

    [Fact]
    public async Task An_interrupted_batch_marks_only_the_mutations_still_without_code()
    {
        var m1 = NewVertex("m1", scopeId: "alt1");
        var m2 = NewVertex("m2", scopeId: "alt1");
        var (run, cts, service) = StartWithM2Hanging((s, ct) => s.SynthesizeMutationsBatchAsync(new[] { m1, m2 }, "Task", _target, _profiles, ct));

        await _target.ResultArrived("m1").WaitAsync(Wait);
        cts.Cancel();
        await run.WaitAsync(Wait);

        Assert.Equal(m2.ScopedId, Assert.Single(_target.Errors).Id);
        Assert.Contains(_log.Messages, m => m.Contains("Failed to synthesize unloaded mutations"));
        Assert.False(service.IsBusy);
    }

    // ================= BUSY =================

    [Fact]
    public async Task Busy_is_raised_once_for_overlapping_runs_and_cleared_when_the_last_ends()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bothCalled = new CountdownEvent(2);
        _client.Respond = async (id, _) =>
        {
            bothCalled.Signal();
            await release.Task;
            return CodeJson(id, "int X() => 4;");
        };
        var service = CreateService();
        var busyStates = new List<bool>();
        service.BusyChanged += () => { lock (busyStates) busyStates.Add(service.IsBusy); };

        var first = service.SynthesizeMutationsBatchAsync(new[] { NewVertex("m1") }, "A", _target, _profiles);
        var second = service.SynthesizeAlternativeBranchAsync(Alternative("alt1", "m2"), _target, _profiles);
        Assert.True(bothCalled.Wait(Wait));
        Assert.True(service.IsBusy);

        release.SetResult();
        await Task.WhenAll(first, second).WaitAsync(Wait);

        Assert.False(service.IsBusy);
        lock (busyStates) Assert.Equal(new[] { true, false }, busyStates);
    }

    // ================= HELPERS =================

    /// <summary>Starts a run whose m1 answers at once and whose m2 hangs until the run is cancelled.</summary>
    private (Task Run, CancellationTokenSource Cts, MutationBranchSynthesisService Service) StartWithM2Hanging(
        Func<MutationBranchSynthesisService, CancellationToken, Task> start)
    {
        _client.Respond = async (id, ct) =>
        {
            if (id == "m2") await Task.Delay(System.Threading.Timeout.Infinite, ct);
            return CodeJson(id, $"int {id}() => 5;");
        };
        var cts = new CancellationTokenSource();
        var service = CreateService();
        return (start(service, cts.Token), cts, service);
    }

    private static MutationVertex NewVertex(string id, string scopeId = ScopedMutationId.DirectScope, string filePath = "Src/Widget.cs") => new()
    {
        Id = id,
        ScopeId = scopeId,
        FilePath = filePath,
        TargetSymbol = $"Symbol{id.ToUpperInvariant()}",
        Description = $"Change {id}",
        Action = MutationAction.ReplaceBlock,
        SearchAnchor = $"anchor {id}"
    };

    private static PlanAlternative Alternative(string id, params string[] targetIds) =>
        new(id, $"Approach {id}", $"Desc {id}", false,
            targetIds.Select(t => new MutationTarget(t, "Src/Widget.cs", $"Change {t}", $"Symbol{t}", MutationAction.ReplaceBlock, $"anchor {t}")).ToArray());

    private static ActiveFileData Editor(string content) => new("Src/Active.cs", 1, 0, 0, string.Empty, 1, content);

    private static string CodeJson(string targetId, string code) =>
        JsonSerializer.Serialize(new Dictionary<string, string> { ["target_id"] = targetId, ["code"] = code, ["anchor"] = $"anchor {targetId}" });

    /// <summary>
    /// LlmServiceFactory builds real provider clients and has no injection seam; its client cache is the only way to
    /// put a fake transport behind CreateClientForProfile.
    /// </summary>
    private static void SeedClient(LlmServiceFactory factory, string profileName, ILlmClient client)
    {
        var field = typeof(LlmServiceFactory).GetField("_clients", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new InvalidOperationException("LlmServiceFactory._clients not found; the test seam moved.");
        ((ConcurrentDictionary<string, ILlmClient>)field.GetValue(factory)!)[profileName] = client;
    }

    // ================= FAKES =================

    private sealed class FakeProfileProvider : IAgentProfileProvider
    {
        public ModelProviderConfig? Profile { get; set; }
        public string SelectedReasoningLevel { get; set; } = "medium";
        public ModelProviderConfig? GetActiveProfileConfig() => Profile;
    }

    /// <summary>Answers each synthesis request for the target named in its prompt; default is a valid code result.</summary>
    private sealed class FakeLlmClient : ILlmClient
    {
        private static readonly Regex TargetHeader = new(@"--- Target (?<id>\S+) ---", RegexOptions.CultureInvariant);
        private readonly ConcurrentQueue<LlmRequest> _requests = new();
        private int _callCount;

        public string ProviderId => "fake";
        public string DefaultModel => "fake-model";
        public int CallCount => Volatile.Read(ref _callCount);
        public IReadOnlyList<LlmRequest> Requests => _requests.ToArray();
        public IReadOnlyList<string> Prompts => Requests.Select(r => string.Join("\n", r.Messages.Select(m => m.Content))).ToArray();

        public Func<string, CancellationToken, Task<string>> Respond { get; set; } =
            (id, _) => Task.FromResult(CodeJson(id, "int Default() => 0;"));

        public async Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default) =>
            new(await Answer(request, ct), DefaultModel);

        public async IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            yield return await Answer(request, ct);
        }

        private Task<string> Answer(LlmRequest request, CancellationToken ct)
        {
            Interlocked.Increment(ref _callCount);
            _requests.Enqueue(request);
            string prompt = string.Join("\n", request.Messages.Select(m => m.Content));
            var match = TargetHeader.Match(prompt);
            return Respond(match.Success ? match.Groups["id"].Value : string.Empty, ct);
        }
    }

    /// <summary>
    /// Records what the service reports and, like the real session, loads a successful result's code into the vertex
    /// it names (scoped id, or bare id across scopes).
    /// </summary>
    private sealed class RecordingSynthesisTarget : IStagingSynthesisTarget
    {
        private readonly object _lock = new();
        private readonly List<MutationVertex> _vertices = new();
        private readonly List<MutationCodeResult> _results = new();
        private readonly List<(ScopedMutationId Id, string Message)> _errors = new();
        private readonly List<(ModelOutputEvent Event, string? ScopeId)> _outputs = new();
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _arrivals = new(StringComparer.OrdinalIgnoreCase);

        public IMutationQueueStore QueueStore { get; } = new MutationQueueStore();

        public IReadOnlyList<MutationCodeResult> Results { get { lock (_lock) return _results.ToArray(); } }
        public IReadOnlyList<(ScopedMutationId Id, string Message)> Errors { get { lock (_lock) return _errors.ToArray(); } }
        public IReadOnlyList<(ModelOutputEvent Event, string? ScopeId)> ModelOutputs { get { lock (_lock) return _outputs.ToArray(); } }

        private readonly List<FileBaseline> _baselines = new();
        public IReadOnlyList<FileBaseline> StoredBaselines { get { lock (_lock) return _baselines.ToArray(); } }

        public void StoreChangeBaseline(ScopedMutationId scopedId, string filePath, string text)
        {
            lock (_lock) _baselines.Add(new FileBaseline(filePath, text, FileBaselineStore.Key(scopedId)));
        }

        public MutationVertex Add(MutationVertex vertex)
        {
            lock (_lock) _vertices.Add(vertex);
            QueueStore.Register(vertex);
            return vertex;
        }

        public Task ResultArrived(string targetId) => Arrival(targetId).Task;

        public void UpdateMutationResult(MutationCodeResult result)
        {
            lock (_lock)
            {
                _results.Add(result);
                var scoped = ScopedMutationId.Parse(result.TargetId);
                var vertex = _vertices.FirstOrDefault(v => v.ScopedId.Equals(scoped))
                             ?? _vertices.FirstOrDefault(v => string.Equals(v.Id, result.TargetId, StringComparison.OrdinalIgnoreCase));
                if (vertex != null && result.Succeeded && !string.IsNullOrWhiteSpace(result.ReplacementCode))
                {
                    vertex.ReplacementCode = result.ReplacementCode;
                }
                else if (vertex != null && (!result.Succeeded || !vertex.IsDeleteAction))
                {
                    // Like SynthesisResults.Apply: a failed or empty result leaves its own reason on the vertex.
                    vertex.ErrorMessage = result.Succeeded ? "Synthesis returned empty replacement code." : result.ErrorMessage ?? "Synthesis failed.";
                }
            }
            Arrival(result.TargetId).TrySetResult();
        }

        public void MarkMutationError(ScopedMutationId scopedId, string errorMessage)
        {
            lock (_lock)
            {
                _errors.Add((scopedId, errorMessage));
                var vertex = _vertices.FirstOrDefault(v => v.ScopedId.Equals(scopedId));
                if (vertex == null) return;
                vertex.ErrorMessage = errorMessage;
                vertex.IsSynthesizing = false; // as SynthesisResults.Fail does
            }
        }

        public void RecordModelOutput(ModelOutputEvent modelEvent, string? scopeId = null)
        {
            lock (_lock) _outputs.Add((modelEvent, scopeId));
        }

        private TaskCompletionSource Arrival(string targetId) =>
            _arrivals.GetOrAdd(targetId, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
    }
}
