using System;
using System.Collections.ObjectModel;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Presentation.ViewModels.Settings;

[GenViewModel]
public sealed partial class PipelineSettingsSectionViewModel : AutoSettingsSectionViewModel
{
    public override string SectionTitle => "Pipeline & Reasoning";

    private const string Generating = "Generating";
    private const string Applying = "Applying";

    [SettingProperty("Mutation Synthesis Mode", Description = "Batch: up to 3 changes per code generation request. Parallel: one request per change. How many requests run at once is each profile's Max Concurrent Requests", Category = Generating, Order = 1)]
    [GenProp]
    private MutationSynthesisMode _synthesisMode = MutationSynthesisMode.Batch;

    [SettingProperty("Start the next plan task before the previous one is applied", Description = "On: a task starts as soon as the tasks it depends on have generated their changes, and gets those changes in its prompt. Off: a task waits until the tasks it depends on are applied.", Category = Generating, Order = 2)]
    [GenProp]
    private bool _startPlanTasksBeforeApply = true;

    [SettingProperty("Limit File Inventory to Scope", Description = "When a task has a scope, list only in-scope files in the project file inventory sent to design and coding, so the model cannot ask for files outside the scope. Turn it off to let the model see (and request) every project file", Category = Generating, Order = 3)]
    [GenProp]
    private bool _limitFileInventoryToScope = true;

    [SettingProperty("Craft Mode", Description = "Flags algorithmic slices with [Craft] in Plan mode and offers a Craft stub toggle in Task mode and on planned tasks to scaffold types and wiring while stubbing the core algorithm.", Category = Generating, Order = 4)]
    [GenProp]
    private bool _enableCraftMode;

    [SettingProperty("Arm the Next Change at Once", Description = "After you apply a change, the next one is armed straight away: copied to the clipboard and selected in the editor, which stays behind Contrepoint. Off: the next change is only shown, and Space (Arm next) arms it.", Category = Applying, Order = 5)]
    [GenProp]
    private bool _armNextChangeAtOnce;

    [SettingProperty("Limit Direct Apply", Description = "Turn off direct Apply for Complex tasks, and for Moderate tasks once 5 were applied in the last 30 minutes; above Low, Apply needs a 2-second hold. Off, Apply is one click for every task. Arm & Locate stays available to review each change in the editor", Category = Applying, Order = 6)]
    [GenProp]
    private bool _limitDirectApply = true;

    [SettingProperty("Refuse to Arm Edited Code", Description = "On: Arm & Locate reports a conflict when you edited the code after the change was generated, as Direct Apply always does. Off: it selects the code, tells you it was edited, and you decide what to paste", Category = Applying, Order = 7)]
    [GenProp]
    private bool _refuseToArmEditedCode;

    public ObservableCollection<MutationSynthesisMode> AvailableMutationModes { get; } =
        new(Enum.GetValues<MutationSynthesisMode>());

    public override void LoadFrom(UserSettings settings)
    {
        SynthesisMode = settings.MutationSynthesisMode;
        LimitFileInventoryToScope = settings.LimitFileInventoryToScope;
        StartPlanTasksBeforeApply = settings.StartPlanTasksBeforeApply;
        LimitDirectApply = settings.LimitDirectApply;
        RefuseToArmEditedCode = settings.RefuseToArmEditedCode;
        EnableCraftMode = settings.EnableCraftMode;
        ArmNextChangeAtOnce = settings.ArmNextChangeAtOnce;
    }

    public override void SaveTo(UserSettings settings)
    {
        settings.MutationSynthesisMode = SynthesisMode;
        settings.LimitFileInventoryToScope = LimitFileInventoryToScope;
        settings.StartPlanTasksBeforeApply = StartPlanTasksBeforeApply;
        settings.LimitDirectApply = LimitDirectApply;
        settings.RefuseToArmEditedCode = RefuseToArmEditedCode;
        settings.EnableCraftMode = EnableCraftMode;
        settings.ArmNextChangeAtOnce = ArmNextChangeAtOnce;
    }

    public override void ResetToDefaults()
    {
        SynthesisMode = MutationSynthesisMode.Batch;
        LimitFileInventoryToScope = true;
        StartPlanTasksBeforeApply = true;
        LimitDirectApply = true;
        RefuseToArmEditedCode = false;
        EnableCraftMode = false;
        ArmNextChangeAtOnce = false;
    }
}
