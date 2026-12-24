using System;
using System.Collections.ObjectModel;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Models;

namespace WonderBuild.Presentation.ViewModels.Settings;

[GenViewModel]
public sealed partial class PipelineSettingsSectionViewModel : AutoSettingsSectionViewModel
{
    public override string SectionTitle => "Pipeline & Reasoning";

    [SettingProperty("Mutation Synthesis Mode", Description = "Batch: up to 3 changes per code generation request. Parallel: one request per change. How many requests run at once is each profile's Max Concurrent Requests", Order = 2)]
    [GenProp]
    private MutationSynthesisMode _synthesisMode = MutationSynthesisMode.Batch;

    [SettingProperty("Default Collapse Threshold", Description = "Severity threshold for auto-collapsing challenge sparring alerts", Order = 3)]
    [GenProp]
    private ChallengeSeverity _collapseSeverity = ChallengeSeverity.Major;

    [SettingProperty("Auto-Expand Changes", Description = "Expand staging graph change cards at or above this priority rank (Core Logic 8 down to Boilerplate 1); lower-ranked changes start collapsed", Order = 3)]
    [GenProp]
    private MutationExpandThreshold _mutationExpandThreshold = MutationExpandThreshold.Presentation;

    [SettingProperty("Pass Attachments to Discovery", Description = "Include attached files and images in Phase 0 workspace file requisition by default", Order = 4)]
    [GenProp]
    private bool _passAttachmentsToDiscovery;

    [SettingProperty("Pass Attachments to CodeGen", Description = "Include attached files and images in Phase 2 mutation code generation by default (uses more tokens)", Order = 5)]
    [GenProp]
    private bool _passAttachmentsToCodeGen;    

    [SettingProperty("Smaller Phase 2 Context", Description = "Send code generation only the symbol outline entries the plan relates to. Uses fewer tokens, but Phase 2 can no longer reuse Phase 1's cached prompt prefix", Order = 6)]
    [GenProp]
    private bool _narrowPhase2Outline = true;

    [SettingProperty("Limit File Inventory to Scope", Description = "When a task has a scope, list only in-scope files in the project file inventory sent to design and coding, so the model cannot ask for files outside the scope. Turn it off to let the model see (and request) every project file", Order = 6)]
    [GenProp]
    private bool _limitFileInventoryToScope = true;

    [SettingProperty("Start the next plan task before the previous one is applied", Description = "On: a task starts as soon as the tasks it depends on have generated their changes, and gets those changes in its prompt. Off: a task waits until the tasks it depends on are applied.", Order = 6)]
    [GenProp]
    private bool _startPlanTasksBeforeApply = true;

    [SettingProperty("Limit Direct Apply", Description = "Turn off direct Apply for Complex tasks, and for Moderate tasks once 5 were applied in the last 30 minutes; above Low, Apply needs a 2-second hold. Off, Apply is one click for every task. Arm & Locate stays available to review each change in the editor", Order = 7)]
    [GenProp]
    private bool _limitDirectApply = true;

    public ObservableCollection<ChallengeSeverity> AvailableCollapseSeverities { get; } =
        new(Enum.GetValues<ChallengeSeverity>());

    public ObservableCollection<MutationSynthesisMode> AvailableMutationModes { get; } =
        new(Enum.GetValues<MutationSynthesisMode>());

    public override void LoadFrom(UserSettings settings)
    {
        PassAttachmentsToDiscovery = settings.DefaultPassAttachmentsToDiscovery;
        PassAttachmentsToCodeGen = settings.DefaultPassAttachmentsToCodeGen;
        SynthesisMode = settings.MutationSynthesisMode;
        NarrowPhase2Outline = settings.NarrowPhase2Outline;
        LimitFileInventoryToScope = settings.LimitFileInventoryToScope;
        StartPlanTasksBeforeApply = settings.StartPlanTasksBeforeApply;
        LimitDirectApply = settings.LimitDirectApply;
        CollapseSeverity = settings.DefaultCollapseSeverityThreshold;
        MutationExpandThreshold = settings.DefaultMutationExpandThreshold;
    }

    public override void SaveTo(UserSettings settings)
    {
        settings.DefaultPassAttachmentsToDiscovery = PassAttachmentsToDiscovery;
        settings.DefaultPassAttachmentsToCodeGen = PassAttachmentsToCodeGen;
        settings.MutationSynthesisMode = SynthesisMode;
        settings.NarrowPhase2Outline = NarrowPhase2Outline;
        settings.LimitFileInventoryToScope = LimitFileInventoryToScope;
        settings.StartPlanTasksBeforeApply = StartPlanTasksBeforeApply;
        settings.LimitDirectApply = LimitDirectApply;
        settings.DefaultCollapseSeverityThreshold = CollapseSeverity;
        settings.DefaultMutationExpandThreshold = MutationExpandThreshold;
    }

    public override void ResetToDefaults()
    {
        PassAttachmentsToDiscovery = false;
        PassAttachmentsToCodeGen = false;
        SynthesisMode = MutationSynthesisMode.Batch;
        NarrowPhase2Outline = true;
        LimitFileInventoryToScope = true;
        StartPlanTasksBeforeApply = true;
        LimitDirectApply = true;
        CollapseSeverity = ChallengeSeverity.Major;
        MutationExpandThreshold = MutationExpandThreshold.Presentation;
    }
}
