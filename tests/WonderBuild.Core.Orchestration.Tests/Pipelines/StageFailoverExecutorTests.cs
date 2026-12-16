using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Telemetry;

namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

// UserSettingsTests: the class clears the telemetry singleton.
// Every profile uses MaxErrorRetriesBeforeFallback <= 1 unless the attempt is cancelled: the executor waits a fixed real
// 1.5 s between primary attempts (Task.Delay(1500 * attempt)), which these tests do not sit through.
[Collection("UserSettingsTests")]
public sealed class StageFailoverExecutorTests : IDisposable
{
    private const string Stage = "Planning";
    private readonly string _suffix = Guid.NewGuid().ToString("N")[..8];

    public StageFailoverExecutorTests() => SystemHealthTelemetryStore.Instance.Clear();

    public void Dispose() => SystemHealthTelemetryStore.Instance.Clear();

    [Fact]
    public void Constructor_RejectsMissingFactoryOrProfile()
    {
        Assert.Throws<ArgumentNullException>(() => new StageFailoverExecutor(null!, Profile("P"), []));
        Assert.Throws<ArgumentNullException>(() => new StageFailoverExecutor(new LlmServiceFactory(TestSettings.NewManager()), null!, []));
        Assert.Throws<ArgumentNullException>(() => new StageFailoverExecutor(new LlmServiceFactory(TestSettings.NewManager()), Profile("P"), null!));
    }

    [Fact]
    public async Task PrimarySucceedsFirstTry_ReturnsPackageOnPrimary_WithoutRetryOrFailover()
    {
        var primary = Profile("Primary", fallback: "Backup");
        var backup = Profile("Backup");
        var primaryClient = new ScriptedClient(Ok("plan-json"));
        var backupClient = new ScriptedClient(Ok("unused"));
        int failoversBefore = SystemHealthTelemetryStore.Instance.StageFailovers;

        var progress = await RunAsync(
            new StageFailoverExecutor(FactoryWith((primary, primaryClient), (backup, backupClient)), primary, new[] { primary, backup }),
            systemPrompt: "SYS", userPayload: "USER");

        var package = SinglePackage(progress);
        Assert.Same(primaryClient, package.Client);
        Assert.Equal(primary, package.Profile);
        Assert.False(package.IsFallback);
        Assert.Equal("plan-json", package.Result.Content);
        Assert.Contains(progress, p => p.Chunk == "plan-json"); // the attempt's stream reaches the caller
        Assert.Equal(new[] { "SYS", "USER" }, primaryClient.Requests.Single().Messages.Select(m => m.Content));
        Assert.Equal(0, backupClient.Calls);
        Assert.Empty(RetriesFor(primary, backup));
        Assert.Equal(failoversBefore, SystemHealthTelemetryStore.Instance.StageFailovers);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-3)]
    public async Task PrimaryAttempts_AreAtLeastOne_WhateverMaxErrorRetriesSays(int maxRetries)
    {
        var primary = Profile("Primary", maxRetries: maxRetries);
        var client = new ScriptedClient(Fail("boom"), Ok("never reached"));

        var progress = await RunAsync(new StageFailoverExecutor(FactoryWith((primary, client)), primary, new[] { primary }));

        Assert.Equal(1, client.Calls);
        Assert.Contains(progress, p => p.StatusMessage == $"{Stage}: Contacting {primary.ProfileName} (1/1)...");
        var retry = Assert.Single(RetriesFor(primary));
        Assert.Equal("1/1", retry.AttemptDisplay);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("[None]")]
    [InlineData("NotAConfiguredProfile")]
    public async Task PrimaryFails_WithoutUsableFallback_ReportsErrorWithoutPackage(string? fallbackName)
    {
        var primary = Profile("Primary") with { FallbackProfileName = fallbackName };
        var other = Profile("Other");
        var primaryClient = new ScriptedClient(Fail("boom"));
        var otherClient = new ScriptedClient(Ok("unused"));
        int failoversBefore = SystemHealthTelemetryStore.Instance.StageFailovers;

        var progress = await RunAsync(
            new StageFailoverExecutor(FactoryWith((primary, primaryClient), (other, otherClient)), primary, new[] { primary, other }));

        Assert.DoesNotContain(progress, p => p.StructuredPayload is StageAttemptPackage);
        Assert.Equal($"Error: {Stage} failed: boom", progress[^1].StatusMessage);
        Assert.Contains(progress, p => p.StatusMessage == "Attempt 1 failed: boom");
        Assert.Equal(0, otherClient.Calls);
        Assert.Equal(failoversBefore, SystemHealthTelemetryStore.Instance.StageFailovers);

        var retry = Assert.Single(RetriesFor(primary, other));
        Assert.Equal(primary.ProfileName, retry.ProfileName);
        Assert.Equal(primary.ModelName, retry.ModelName);
        Assert.Equal(Stage, retry.PhaseName);
        Assert.Equal("1/1", retry.AttemptDisplay);
        Assert.Equal("boom", retry.ErrorMessage);
    }

    [Theory]
    [InlineData(false)] // the provider call throws
    [InlineData(true)]  // the stream ends without any content, which the transport turns into an error
    public async Task PrimaryFails_FallbackSucceeds_ReturnsFallbackPackage(bool emptyStream)
    {
        var backup = Profile("Backup");
        // The fallback name is looked up case-insensitively.
        var primary = Profile("Primary", fallback: backup.ProfileName.ToUpperInvariant());
        var primaryClient = new ScriptedClient(emptyStream ? Empty() : Fail("primary down"));
        var backupClient = new ScriptedClient(Ok("from-backup"));
        int failoversBefore = SystemHealthTelemetryStore.Instance.StageFailovers;

        var progress = await RunAsync(
            new StageFailoverExecutor(FactoryWith((primary, primaryClient), (backup, backupClient)), primary, new[] { primary, backup }));

        var package = SinglePackage(progress);
        Assert.Same(backupClient, package.Client);
        Assert.Equal(backup, package.Profile);
        Assert.True(package.IsFallback);
        Assert.Equal("from-backup", package.Result.Content);
        Assert.Equal(1, primaryClient.Calls);
        Assert.Equal(1, backupClient.Calls);
        Assert.Contains(progress, p => p.IsFallback && p.ActiveProfile == backup.ProfileName
                                       && p.StatusMessage == $"Primary exhausted. Switching to fallback '{backup.ProfileName}'...");
        Assert.Equal(failoversBefore + 1, SystemHealthTelemetryStore.Instance.StageFailovers);

        var retry = Assert.Single(RetriesFor(primary, backup)); // only the primary's failure; the fallback succeeded
        Assert.Equal(primary.ProfileName, retry.ProfileName);
        Assert.Equal(Stage, retry.PhaseName);
    }

    [Fact]
    public async Task PrimaryAndFallbackFail_ReportsFallbackError_AndRecordsBothFailures()
    {
        var backup = Profile("Backup");
        var primary = Profile("Primary", fallback: backup.ProfileName);
        var primaryClient = new ScriptedClient(Fail("primary down"));
        var backupClient = new ScriptedClient(Fail("backup down"));

        var progress = await RunAsync(
            new StageFailoverExecutor(FactoryWith((primary, primaryClient), (backup, backupClient)), primary, new[] { primary, backup }));

        Assert.DoesNotContain(progress, p => p.StructuredPayload is StageAttemptPackage);
        Assert.Equal($"Error: {Stage} failed: backup down", progress[^1].StatusMessage);

        var retries = RetriesFor(primary, backup);
        Assert.Equal(2, retries.Count);
        var primaryRetry = Assert.Single(retries, r => r.ProfileName == primary.ProfileName);
        Assert.Equal(Stage, primaryRetry.PhaseName);
        Assert.Equal("primary down", primaryRetry.ErrorMessage);
        var backupRetry = Assert.Single(retries, r => r.ProfileName == backup.ProfileName);
        Assert.Equal($"{Stage} (Fallback)", backupRetry.PhaseName);
        Assert.Equal("1/1", backupRetry.AttemptDisplay);
        Assert.Equal("backup down", backupRetry.ErrorMessage);
    }

    [Fact]
    public async Task FallbackGetsOneAttempt_AndItsOwnFallbackIsNotFollowed()
    {
        var third = Profile("Third");
        var backup = Profile("Backup", fallback: third.ProfileName, maxRetries: 3);
        var primary = Profile("Primary", fallback: backup.ProfileName);
        var backupClient = new ScriptedClient(Fail("backup down"), Ok("never reached"));
        var thirdClient = new ScriptedClient(Ok("unused"));

        var progress = await RunAsync(new StageFailoverExecutor(
            FactoryWith((primary, new ScriptedClient(Fail("primary down"))), (backup, backupClient), (third, thirdClient)),
            primary,
            new[] { primary, backup, third }));

        Assert.DoesNotContain(progress, p => p.StructuredPayload is StageAttemptPackage);
        Assert.Equal(1, backupClient.Calls);
        Assert.Equal(0, thirdClient.Calls);
    }

    [Fact]
    public async Task AFallbackMissingFromTheRunProfiles_IsNotTried()
    {
        var backup = Profile("Backup");
        var primary = Profile("Primary", fallback: backup.ProfileName);
        var backupClient = new ScriptedClient(Ok("unused"));

        // The run captured its profiles before the fallback existed; it is looked up only there.
        var progress = await RunAsync(new StageFailoverExecutor(
            FactoryWith((primary, new ScriptedClient(Fail("primary down"))), (backup, backupClient)),
            primary,
            new[] { primary }));

        Assert.DoesNotContain(progress, p => p.StructuredPayload is StageAttemptPackage);
        Assert.Equal(0, backupClient.Calls);
    }

    [Fact]
    public async Task AlreadyCancelled_Throws_WithoutCallingAnyProfile()
    {
        var backup = Profile("Backup");
        var primary = Profile("Primary", fallback: backup.ProfileName);
        var primaryClient = new ScriptedClient(Ok("unused"));
        var backupClient = new ScriptedClient(Ok("unused"));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var executor = new StageFailoverExecutor(FactoryWith((primary, primaryClient), (backup, backupClient)), primary, new[] { primary, backup });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(executor, ct: cts.Token));
        Assert.Equal(0, primaryClient.Calls);
        Assert.Equal(0, backupClient.Calls);
    }

    [Fact]
    public async Task CancelledDuringAttempt_Throws_WithoutRetryFallbackOrRetryTelemetry()
    {
        var backup = Profile("Backup");
        // Two attempts allowed: a cancelled attempt must neither be retried nor fail over.
        var primary = Profile("Primary", fallback: backup.ProfileName, maxRetries: 2);
        using var cts = new CancellationTokenSource();
        var primaryClient = new ScriptedClient(ct =>
        {
            cts.Cancel();
            ct.ThrowIfCancellationRequested();
            return "unreachable";
        }, Ok("never reached"));
        var backupClient = new ScriptedClient(Ok("unused"));
        int failoversBefore = SystemHealthTelemetryStore.Instance.StageFailovers;

        var executor = new StageFailoverExecutor(FactoryWith((primary, primaryClient), (backup, backupClient)), primary, new[] { primary, backup });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(executor, ct: cts.Token));
        Assert.Equal(1, primaryClient.Calls);
        Assert.Equal(0, backupClient.Calls);
        Assert.Empty(RetriesFor(primary, backup));
        Assert.Equal(failoversBefore, SystemHealthTelemetryStore.Instance.StageFailovers);
    }

    [Fact]
    public async Task PrimaryStalls_SwitchesToFallback_WithoutRetryingThePrimary()
    {
        var backup = Profile("Backup");
        // Two attempts allowed: a stall must not spend the second on the same profile.
        var primary = Profile("Primary", fallback: backup.ProfileName, maxRetries: 2) with { StallTimeoutOverride = TimeSpan.FromMilliseconds(120) };
        var primaryClient = new ScriptedClient(Stall(), Ok("never reached"));
        var backupClient = new ScriptedClient(Ok("from-backup"));

        var progress = await RunAsync(
            new StageFailoverExecutor(FactoryWith((primary, primaryClient), (backup, backupClient)), primary, new[] { primary, backup }));

        Assert.Equal(backup, SinglePackage(progress).Profile);
        Assert.Equal(1, primaryClient.Calls);
        Assert.Equal(1, backupClient.Calls);
        var retry = Assert.Single(RetriesFor(primary, backup));
        Assert.Contains("stall timeout", retry.ErrorMessage);
    }

    [Fact]
    public async Task StallTimeout_IsDisarmedByTheFirstChunk()
    {
        // The stall clock moves past the timeout only after the first chunk was taken, so the timer cannot fire before it
        // on a slow runner; the second chunk then comes "220 ms" later on that clock.
        var clock = new ManualTimeProvider();
        var primary = Profile("Primary") with { StallTimeoutOverride = TimeSpan.FromMilliseconds(120), StallClock = clock };
        var client = new SlowAfterFirstChunkClient(() => clock.Advance(TimeSpan.FromMilliseconds(220)));

        var progress = await RunAsync(new StageFailoverExecutor(FactoryWith((primary, client)), primary, new[] { primary }));

        Assert.Equal("first second", SinglePackage(progress).Result.Content);
        Assert.Empty(RetriesFor(primary));
    }

    // Design calls once reached Health named after their schema (TaskOutlineSchema), so their per-phase latency
    // thresholds never applied. A second pass shows its own name and still counts as Phase 1.
    [Fact]
    public async Task DesignCall_IsRecordedWithThePhase1IdAndItsCompositionsName()
    {
        var primary = Profile("Primary");
        var executor = new StageFailoverExecutor(FactoryWith((primary, new ScriptedClient(Ok("not a change set")))), primary, new[] { primary });
        var design = new DesignPhase(executor, TestPrompts.Catalog);
        var composed = WonderBuild.Core.Orchestration.PromptCache.PromptLayoutComposer.Compose(
            new WonderBuild.Core.Llm.PromptCache.LedgerSnapshot(L0_SystemInstruction: "sys", L1_WorkspaceKnowledge: string.Empty),
            new WonderBuild.Core.Llm.PromptCache.RunSegment(R0_BaseContext: "base"),
            new WonderBuild.Core.Orchestration.PromptCache.PhaseTail(UserPrompt: "Plan it", OutputSpec: design.CreateOutputSpec()),
            supportsForcedTools: false,
            phaseId: PipelinePhases.DesignPass2,
            phaseName: PipelinePhases.DesignPass2Name);

        var dispatches = new ConcurrentQueue<LlmDispatchTelemetry>();
        void OnDispatch(LlmDispatchTelemetry t) { if (t.ProfileName == primary.ProfileName) dispatches.Enqueue(t); }
        SystemHealthTelemetryStore.Instance.LlmDispatchRecorded += OnDispatch;
        try
        {
            try
            {
                await foreach (var _ in design.ExecuteComposedAsync(composed, reasoningEffort: null, cachedContentName: null,
                    allowMissingFilesEject: false, onEjectTriggered: null, CancellationToken.None, onCompleted: _ => { })) { }
            }
            catch (Exception ex) when (ex is not Xunit.Sdk.XunitException)
            {
                // The scripted answer is no change set; only the call's record matters here.
            }
        }
        finally
        {
            SystemHealthTelemetryStore.Instance.LlmDispatchRecorded -= OnDispatch;
        }

        var dispatch = Assert.Single(dispatches);
        Assert.Equal(PipelinePhases.Design, dispatch.PhaseId);
        Assert.Equal(PipelinePhases.DesignPass2Name, dispatch.PhaseName);
    }

    private ModelProviderConfig Profile(string name, string? fallback = null, int maxRetries = 1) => new()
    {
        ProfileName = $"{name}-{_suffix}",
        ProviderId = "scripted",
        ModelName = $"{name.ToLowerInvariant()}-model",
        FallbackProfileName = fallback is null ? null : fallback.EndsWith(_suffix, StringComparison.OrdinalIgnoreCase) ? fallback : $"{fallback}-{_suffix}",
        MaxErrorRetriesBeforeFallback = maxRetries,
        SupportsForcedToolChoice = false,
    };

    private static StageAttemptPackage SinglePackage(IReadOnlyList<PromptExecutionProgress> progress)
    {
        var package = Assert.IsType<StageAttemptPackage>(Assert.Single(progress, p => p.StructuredPayload != null).StructuredPayload);
        Assert.Same(package, progress[^1].StructuredPayload); // the package is the last thing the caller sees
        return package;
    }

    private static List<PromptRetryRecord> RetriesFor(params ModelProviderConfig[] profiles) =>
        SystemHealthTelemetryStore.Instance.GetRecentRetries()
            .Where(r => profiles.Any(p => p.ProfileName == r.ProfileName))
            .ToList();

    private static async Task<List<PromptExecutionProgress>> RunAsync(
        StageFailoverExecutor executor,
        string systemPrompt = "System",
        string userPayload = "User",
        CancellationToken ct = default)
    {
        var progress = new List<PromptExecutionProgress>();
        await foreach (var item in executor.ExecuteStageWithFailoverAsync(Stage, systemPrompt, userPayload, output: null, reasoningEffort: null, cachedContentName: null, ct))
        {
            progress.Add(item);
        }
        return progress;
    }

    // LlmServiceFactory has no seam for injecting a client: it caches clients by profile name in a private dictionary,
    // and CreateClientForProfile returns a cached client as is. Seeding that cache keeps every call off the network.
    private static LlmServiceFactory FactoryWith(params (ModelProviderConfig Profile, ILlmClient Client)[] entries)
    {
        var factory = new LlmServiceFactory(TestSettings.NewManager());
        var field = typeof(LlmServiceFactory).GetField("_clients", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("LlmServiceFactory._clients was renamed; update this test seam.");
        var clients = (ConcurrentDictionary<string, ILlmClient>)field.GetValue(factory)!;
        foreach (var (profile, client) in entries)
        {
            clients[profile.ProfileName] = client;
        }
        return factory;
    }

    private static Func<CancellationToken, string> Ok(string text) => _ => text;

    private static Func<CancellationToken, string> Empty() => _ => string.Empty;

    private static Func<CancellationToken, string> Fail(string message) => _ => throw new HttpRequestException(message);

    /// <summary>Sends nothing until the call is cancelled, as a provider that accepted the request and hung.</summary>
    private static Func<CancellationToken, string> Stall() => ct =>
    {
        ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(30));
        ct.ThrowIfCancellationRequested();
        throw new TimeoutException("The stall timeout never fired.");
    };

    /// <summary>Streams one chunk at once, runs <c>between</c> (a test moves its stall clock past the timeout), then the second.</summary>
    private sealed class SlowAfterFirstChunkClient : ILlmClient
    {
        private readonly Action _between;

        public SlowAfterFirstChunkClient(Action between) => _between = between;

        public string ProviderId => "scripted";
        public string DefaultModel => "scripted";

        public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Profiles here stream.");

        public async IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            yield return "first ";
            await Task.Yield();
            _between();
            yield return "second";
        }
    }

    /// <summary>Streams one scripted step per call: the step's text as a single chunk (none when empty), or the step's exception.</summary>
    private sealed class ScriptedClient : ILlmClient
    {
        private readonly ConcurrentQueue<Func<CancellationToken, string>> _steps;
        private int _calls;

        public ScriptedClient(params Func<CancellationToken, string>[] steps) => _steps = new(steps);

        public int Calls => Volatile.Read(ref _calls);
        public ConcurrentQueue<LlmRequest> Requests { get; } = new();
        public string ProviderId => "scripted";
        public string DefaultModel => "scripted";

        public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Profiles here stream.");

        public async IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            Interlocked.Increment(ref _calls);
            Requests.Enqueue(request);
            await Task.Yield();
            if (!_steps.TryDequeue(out var step)) throw new InvalidOperationException("No scripted step left.");
            var text = step(ct);
            if (text.Length > 0) yield return text;
        }
    }
}
