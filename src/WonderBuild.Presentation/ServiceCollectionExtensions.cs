using System;
using System.IO;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WonderBuild.Architecture;
using WonderBuild.Benchmarking.Execution;
using WonderBuild.Benchmarking.Fixtures;
using WonderBuild.Benchmarking.Persistence;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Orchestration;
using WonderBuild.Core.Orchestration.PromptCache.Sources;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Core.Prompts;
using WonderBuild.Core.Vcs;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Common.Services;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels;
using WonderBuild.Presentation.ViewModels.Components;
using WonderBuild.Presentation.ViewModels.Settings;

namespace WonderBuild.Presentation;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddPromptDictation(this IServiceCollection services) =>
        services.AddSingleton<WhisperDictation>().AddTransient<PromptDictation>();

    public static IServiceCollection AddBrainPresentation(this IServiceCollection services)
    {
        // 1. Core Configuration, Caching & AST Services
        // INVARIANT: one settings object per process, the app's UserSettingsManager.Instance; readers get it as
        // IUserSettingsSource. TryAdd lets a test container bring its own (guarded by SettingsRegistrationTests).
        services.TryAddSingleton(_ => UserSettingsManager.Instance);
        services.TryAddSingleton<IUserSettingsSource>(sp => sp.GetRequiredService<UserSettingsManager>());
        services.AddSingleton<LlmServiceFactory>();
        services.AddSingleton<PromptCacheLedger>();
        services.AddSingleton<ConversationJournalCoordinator>();
        services.TryAddSingleton<IJournalCompactionModel, LlmJournalCompactionModel>();
        services.AddSingleton<JournalCompactor>();
        services.TryAddSingleton<IWorkspaceGit, GitCliWorkspace>();
        services.AddSingleton<CommitMessageDrafter>();

        // Prompt catalog: defaults ship in <bin>\Prompts, the user's copy lives next to history.db. The host loads it
        // at startup through PromptLoadCoordinator; the tool registry follows every reload.
        services.TryAddSingleton(sp => new PromptCatalogService(
            PromptCatalogService.BinDefaultsFolder,
            PromptCatalogService.UserFolderIn(sp.GetRequiredService<UserSettingsManager>().AppFolder)));
        services.TryAddSingleton<IPromptCatalog>(sp => sp.GetRequiredService<PromptCatalogService>());
        services.AddSingleton<OrchestrationToolRegistration>();
        services.AddSingleton(sp =>
        {
            // Created with the loader so the tool registry follows the first load and every reload.
            sp.GetRequiredService<OrchestrationToolRegistration>();
            return new PromptLoadCoordinator(
                sp.GetRequiredService<PromptCatalogService>(),
                sp.GetRequiredService<IUserConfirmationService>(),
                sp.GetRequiredService<IExternalBrowserService>());
        });

        // History Storage & Session Coordinator (LiteDb is primary; ephemeral is fallback)
        services.TryAddSingleton<ISessionRepository>(_ => new EphemeralInMemorySessionRepository("Default in-memory fallback"));
        services.TryAddSingleton(sp => new HistoryBackups(sp.GetRequiredService<UserSettingsManager>().HistoryDatabaseFile));
        services.TryAddSingleton<IPlanRepository>(sp => sp.GetRequiredService<ISessionRepository>());
        services.TryAddSingleton<IWorkspaceCommitRepository>(sp => sp.GetRequiredService<ISessionRepository>());
        services.TryAddSingleton<IWorkspaceArchitectureRepository>(_ => new InMemoryWorkspaceArchitectureRepository());
        services.TryAddSingleton<IBenchmarkRepository>(sp =>
        {
            var settingsMgr = sp.GetRequiredService<UserSettingsManager>();
            return LiteDbBenchmarkRepository.OpenOrFallback(Path.Combine(settingsMgr.AppFolder, "benchmarks.db"));
        });
        services.TryAddSingleton(sp => new BenchmarkFixtureLoader(
            BenchmarkFixtureLoader.BinFixturesFolder,
            BenchmarkFixtureLoader.UserFixturesFolderIn(sp.GetRequiredService<UserSettingsManager>().AppFolder)));
        services.TryAddSingleton<BenchmarkSuiteRunner>();
        services.TryAddSingleton<IBenchmarkDialogService, NoOpBenchmarkDialogService>();
        services.TryAddSingleton<IQuickAddModelDialogService, NoOpQuickAddModelDialogService>();
        services.TryAddSingleton<FirstStartQuickAdd>();
        // Construct ModelBenchmarkViewModel via ActivatorUtilities rather than registering an IDisposable transient in
        // the root ServiceProvider (which would retain every opened window/VM until app exit).
        services.AddTransient<Func<ModelBenchmarkViewModel>>(sp =>
            () => ActivatorUtilities.CreateInstance<ModelBenchmarkViewModel>(sp));

        services.AddSingleton<SessionHistoryService>(sp =>
        {
            var repo = sp.GetRequiredService<ISessionRepository>();
            var settings = sp.GetRequiredService<UserSettingsManager>().Current;
            var retention = new SessionRetentionPruner(
                repo, sp.GetService<IPlanRepository>(), settings.HistoryMaxSessions, settings.HistoryRetentionDays);
            return new SessionHistoryService(repo, retentionPruner: retention);
        });

        // 2. Audio & Speech Services
        services.AddSingleton<Narrator>(sp =>
        {
            var narrator = Narrator.Instance;
            foreach (var provider in sp.GetServices<INarratorVoiceProvider>())
            {
                narrator.RegisterProvider(provider);
            }
            return narrator;
        });
        // Resolved through the Narrator registration, so the voices are registered before anything controls reading.
        services.AddSingleton<INarrationControl>(sp => sp.GetRequiredService<Narrator>());
        services.AddSingleton<ReadingPillViewModel>();
        services.AddSingleton<NarrationNotice>();
        services.TryAddSingleton<WonderBuild.Core.Audio.Phonon.IPhononVoice, WonderBuild.Core.Audio.Phonon.PhononVoice>();
        services.AddSingleton<WonderBuild.Presentation.Services.Audio.PhononInstall>();

        // 3. ViewModels & Diagnostic Infrastructure
        services.AddSingleton<TokenBudgetViewModel>();
        services.AddSingleton(sp => new AgentProfileService(
            sp.GetRequiredService<LlmServiceFactory>(), sp.GetRequiredService<UserSettingsManager>()));
        services.AddSingleton<IAgentProfileProvider>(sp => sp.GetRequiredService<AgentProfileService>());
        services.AddSingleton<AgentConfigViewModel>(sp =>
        {
            var exclusionRepo = sp.GetService<IWorkspaceExclusionRepository>();
            var peripheralSync = sp.GetService<IPeripheralSyncCoordinator>();
            var agentConfig = new AgentConfigViewModel(sp.GetRequiredService<AgentProfileService>(), sp.GetRequiredService<UserSettingsManager>(),
                exclusionRepo, peripheralSync);
            // The picker's outline size (1.0.3 item 7).
            agentConfig.AttachOutlineEstimator(sp.GetRequiredService<ScopeOutlineEstimator>(), sp.GetService<IUiDispatcher>());
            return agentConfig;
        });
        services.AddSingleton(sp => new JournalCompactionViewModel(
            sp.GetRequiredService<JournalCompactor>(), sp.GetRequiredService<IUserConfirmationService>(),
            () => sp.GetRequiredService<IAgentProfileProvider>()));
        services.AddSingleton<PromptCompositionViewModel>();
        services.AddSingleton<ContextWindowViewModel>();
        services.AddSingleton<DiagnosticConsoleViewModel>();
        services.TryAddSingleton<ILogAnalysisDialogService, NoOpLogAnalysisDialogService>();
        services.AddSingleton<SystemHealthViewModel>();
        services.AddSingleton<IDiagnosticsLogSink>(sp => sp.GetRequiredService<DiagnosticConsoleViewModel>());
        services.AddSingleton(sp => new WorkspaceCommitCoordinator(
            sp.GetRequiredService<SessionHistoryService>(),
            sp.GetRequiredService<IWorkspaceCommitRepository>(),
            sp.GetRequiredService<IWorkspaceGit>(),
            sp.GetRequiredService<IEditorWorkspaceActions>(),
            sp.GetRequiredService<IUserConfirmationService>(),
            sp.GetRequiredService<ICommitDialogService>(),
            () => sp.GetRequiredService<ISessionInteractionGate>(),
            sp.GetRequiredService<CommitMessageDrafter>(),
            () => sp.GetRequiredService<IAgentProfileProvider>()));
        services.AddSingleton<SessionHistoryViewModel>();
        services.AddSingleton<ArmChain>();
        services.AddSingleton<ActiveArmingHudViewModel>();

        // 4. Session & Coordination Infrastructure
        services.AddSingleton(_ => new HandsBridgeClient(WonderBuild.Core.Configuration.BrainLaunchOptions.Current.HandsPipeName));
        services.AddSingleton<IEditorPeripheral>(sp => sp.GetRequiredService<HandsBridgeClient>());
        services.TryAddSingleton<IEditorWorkspaceActions>(sp => sp.GetRequiredService<HandsBridgeClient>());
        services.AddSingleton<IDiagnosticsSource>(sp => sp.GetRequiredService<HandsBridgeClient>());
        services.TryAddSingleton<IWorkspaceProblemsSource>(sp => sp.GetRequiredService<HandsBridgeClient>());
        services.AddSingleton<IPeripheralSyncCoordinator, PeripheralSyncCoordinator>();
        services.AddSingleton<IHostSwitchTarget>(sp =>
            sp.GetRequiredService<IPeripheralSyncCoordinator>() as IHostSwitchTarget
            ?? throw new InvalidOperationException("The registered IPeripheralSyncCoordinator cannot switch editor windows."));
        services.AddSingleton(sp =>
        {
            var prompt = sp.GetRequiredService<PromptExecutionViewModel>();
            return new HostAttachCoordinator(
                sp.GetRequiredService<IHostSwitchTarget>(),
                sp.GetRequiredService<IUserConfirmationService>(),
                sp.GetRequiredService<IUiDispatcher>(),
                () => prompt.CanCancelGeneration,
                prompt.CancelGeneration,
                sp.GetService<IHostDockingService>(),
                sp.GetService<IDiagnosticsLogSink>());
        });
        services.AddSingleton<InAppEditorHosts>();
        services.AddSingleton<WorkspaceSymbolContextSource>(sp =>
        {
            var peripheral = sp.GetRequiredService<IEditorPeripheral>();
            var exclusionRepo = sp.GetService<IWorkspaceExclusionRepository>();
            var peripheralSync = sp.GetService<IPeripheralSyncCoordinator>();
            return new WorkspaceSymbolContextSource(
                peripheral,
                exclusionRepo,
                () => peripheralSync?.WorkspaceKey);
        });
        services.AddSingleton(sp => new ScopeOutlineEstimator(sp.GetRequiredService<WorkspaceSymbolContextSource>()));
        services.AddSingleton(sp =>
        {
            // Created with the engine so the tool registry follows the catalog before the first request.
            sp.GetRequiredService<OrchestrationToolRegistration>();
            return ActivatorUtilities.CreateInstance<PromptExecutionEngine>(sp);
        });

        // 5. Presentation ViewModels
        services.TryAddSingleton<IPromptDraftStore>(sp => new SettingsPromptDraftStore(sp.GetRequiredService<UserSettingsManager>()));
        services.AddSingleton<PromptExecutionViewModel>();
        services.AddSingleton<ProblemsPromptTracker>();
        services.AddSingleton<ProblemsPillViewModel>();
        services.AddSingleton<IUserIntentRouter, UserIntentRouter>();

        // The licence: one owner, its own file, validated once against Polar.
        services.AddSingleton(sp => new WonderBuild.Presentation.Licensing.LicenseStore(sp.GetRequiredService<UserSettingsManager>()));
        services.TryAddSingleton<WonderBuild.Presentation.Licensing.ILicenseValidator, WonderBuild.Presentation.Licensing.PolarLicenseValidator>();
        services.AddSingleton(sp => new WonderBuild.Presentation.Licensing.LicenseService(
            sp.GetRequiredService<WonderBuild.Presentation.Licensing.LicenseStore>(),
            sp.GetRequiredService<WonderBuild.Presentation.Licensing.ILicenseValidator>(),
            sp.GetRequiredService<UserSettingsManager>()));
        services.AddSingleton<LicenseReminderViewModel>();

        // 6. Settings Sections Registration
        services.AddSingleton<ISettingsSectionViewModel, GeneralSettingsSectionViewModel>();
        services.AddSingleton<ISettingsSectionViewModel, HistorySettingsSectionViewModel>();
        services.AddSingleton<ISettingsSectionViewModel, PipelineSettingsSectionViewModel>();
        services.AddSingleton<ISettingsSectionViewModel, PromptsSettingsSectionViewModel>();
        services.AddSingleton<ISettingsSectionViewModel, AudioSettingsSectionViewModel>();
        services.AddSingleton<ISettingsSectionViewModel, AppearanceSettingsSectionViewModel>();
        services.AddSingleton<ISettingsSectionViewModel, AgentProfilesSettingsSectionViewModel>();
        services.AddSingleton<ISettingsSectionViewModel, LicenseSettingsSectionViewModel>();
        services.AddSingleton<ISettingsSectionViewModel, AboutSettingsSectionViewModel>();
        services.AddSingleton<WorkspaceSettingsSectionViewModel>();
        services.AddSingleton<ISettingsSectionViewModel>(sp =>
        {
            var section = sp.GetRequiredService<WorkspaceSettingsSectionViewModel>();
            var agentConfig = sp.GetService<AgentConfigViewModel>();
            if (agentConfig != null)
            {
                section.ScopesChanged += () => _ = agentConfig.RefreshScopesAsync();
            }
            return section;
        });
        services.TryAddSingleton<IExternalBrowserService, SafeExternalBrowserService>();

        services.AddTransient<SettingsViewModel>();

        // 7. Interaction Gate, History Coordinator & Composition Root
        services.AddSingleton<SessionSwitchState>();
        services.AddSingleton<ISessionInteractionGate, SessionInteractionGate>();
        services.AddSingleton<IPlanHeadRuns, PlanHeadRuns>();
        services.AddSingleton<TaskSnapshotCoordinator>();
        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton<ICodeHighlightingService, CodeHighlightingService>();

        // 8. Ingestion & Multimodal Attachment Infrastructure
        services.TryAddSingleton<IClipboardAttachmentProvider, NoOpClipboardAttachmentProvider>();
        services.AddSingleton<IAttachmentIngestionService, AttachmentIngestionService>();
        services.AddSingleton<PromptAttachmentTrayViewModel>();

        // 9. Execution Pipeline Coordinator & ViewModels
        services.AddSingleton(sp => new UsageGapPreferences(sp.GetService<IWorkspaceExclusionRepository>()));
        services.AddSingleton<PromptPipelineCoordinator>();
        services.AddSingleton<IPlanTaskExecutor>(sp => sp.GetRequiredService<PromptPipelineCoordinator>());
        services.AddSingleton<IPlanDraftSource>(sp => sp.GetRequiredService<PromptPipelineCoordinator>());
        services.AddSingleton<ICorrectionPipeline>(sp => sp.GetRequiredService<PromptPipelineCoordinator>());
        services.TryAddSingleton<IStagedRunSource>(sp => sp.GetRequiredService<TaskSnapshotCoordinator>());
        services.TryAddSingleton<IRunHistorySaves>(sp => sp.GetRequiredService<TaskSnapshotCoordinator>());
        services.TryAddSingleton<ITaskPromptRunner>(sp => sp.GetRequiredService<PromptPipelineCoordinator>());
        services.TryAddSingleton<PredecessorDelta>();
        services.TryAddSingleton<IPredecessorDelta>(sp => sp.GetRequiredService<PredecessorDelta>());
        services.TryAddSingleton<IPlanCompletionCheck>(sp => new PredecessorDriftCheck(sp.GetRequiredService<PredecessorDelta>()));
        services.TryAddSingleton<IPlanRunSessions, StagingPlanRunSessions>();
        services.TryAddSingleton<IPlanStartPolicySource>(sp => PlanChainingSetting.From(sp.GetRequiredService<UserSettingsManager>()));
        services.AddSingleton<PlanCoordinator>();
        services.AddSingleton<IPlanTabDeletion>(sp => sp.GetRequiredService<PlanCoordinator>());
        services.AddSingleton<PlanDrafts>();
        services.TryAddSingleton<IPlanTaskSnapshotSource, PlanTaskSnapshots>();
        services.AddSingleton<PlanGraphLink>();
        services.AddSingleton<PlanTabProgress>();
        services.AddSingleton<PlanHistorySource>();
        services.AddSingleton<IPlanHistorySource>(sp => sp.GetRequiredService<PlanHistorySource>());
        services.AddSingleton<PlanViewModel>(sp => new PlanViewModel(
            sp.GetRequiredService<PlanCoordinator>(),
            sp.GetRequiredService<PlanDrafts>(),
            sp.GetRequiredService<IPlanDraftSource>(),
            sp.GetRequiredService<IUiDispatcher>(),
            sp.GetRequiredService<IPlanHistorySource>(),
            sp.GetRequiredService<AgentConfigViewModel>().AvailableProfiles,
            sp.GetRequiredService<UserSettingsManager>(),
            sp.GetService<IDiagnosticsLogSink>(),
            sp.GetService<IUserConfirmationService>()));
        // Quick Ask (docs/quick-ask.md): a question on the side, never part of a run or of history.
        services.TryAddSingleton<IModelProfileCatalog, ModelProfileCatalog>();
        services.TryAddSingleton(sp => new QuestionContextDiscovery(
            sp.GetRequiredService<LlmServiceFactory>(),
            sp.GetRequiredService<IPromptCatalog>(),
            sp.GetRequiredService<IEditorPeripheral>(),
            sp.GetRequiredService<WorkspaceSymbolContextSource>()));
        services.TryAddSingleton<IQuickAskSources, QuickAskSources>();
        services.TryAddSingleton<IQuickAskTransport, LlmQuickAskTransport>();
        services.TryAddSingleton<IModelChoice>(sp => sp.GetRequiredService<AgentConfigViewModel>());
        services.AddSingleton(sp => new QuickAskContextBuilder(
            sp.GetRequiredService<IQuickAskSources>(),
            sp.GetRequiredService<IStagingAreaCoordinator>(),
            () => sp.GetRequiredService<AgentConfigViewModel>().GetActiveScopePatterns(),
            nodeId => sp.GetService<IArchTabCoordinator>()?.GetQuickAskContext(nodeId)));
        services.AddSingleton<QuickAskViewModel>();
        services.TryAddSingleton<IQuickAskWindowService, NoOpQuickAskWindowService>();
        services.AddSingleton(sp => new QuickAskLauncher(
            sp.GetRequiredService<QuickAskViewModel>(),
            sp.GetRequiredService<IQuickAskWindowService>(),
            sp.GetRequiredService<IStagingAreaCoordinator>(),
            sp.GetService<IDiagnosticsLogSink>(),
            sp.GetService<IArchTabCoordinator>()));

        services.AddSingleton<CorrectionPassService>();
        services.AddSingleton<ChangeSetRevisionService>();
        services.TryAddSingleton<IArchHostBridge, ArchHostBridge>();
        services.AddSingleton<PromptExecutionViewModel>();
        services.AddSingleton<IUserIntentRouter, UserIntentRouter>();
        return services;
    }
}
