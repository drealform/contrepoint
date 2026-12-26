using System;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Presentation.ViewModels.Settings;

[GenViewModel]
public sealed partial class GeneralSettingsSectionViewModel : AutoSettingsSectionViewModel
{
    public override string SectionTitle => "General";

    [SettingProperty("Architecture Map", Description = "Shows the Architecture map tab and its map in every workspace, and lets runs be scoped to map nodes. Building and checking the map is free (0 LLM tokens); only Map flow and similar buttons call the model. Off turns off the tab and all its database reads.", Order = 1)]
    [GenProp]
    private bool _enableArchitectureDag = true;

    [SettingProperty("Big Map Threshold (steps)", Description = "A mapped project with at least this many steps in two or more flows gets room suggestions on its densest steps, and in All flows hides the links between flows and their labels until you select a step. 0 turns this off.", Order = 2, Min = 0, Max = 500, Step = 1)]
    [GenProp]
    private int _architectureDeclutterMinSteps = 12;

    [SettingProperty("Map Budget (tokens)", Description = "How much code outline one Map flow, Map the rest, Map called files or Update call sends to the model. A bigger project's outline is cut to fit; more keeps more of its code and costs more.", Order = 3, Min = 5000, Max = 50000, Step = 1000)]
    [GenProp]
    private int _architectureMapTokenBudget = 20000;

    [SettingProperty("Room Budget (tokens)", Description = "How much code outline one Expand into a room or Remap this room call sends to the model. More shows more of the room's code and costs more.", Order = 4, Min = 2000, Max = 15000, Step = 500)]
    [GenProp]
    private int _architectureRoomTokenBudget = 8000;

    [SettingProperty("Minimize to Show the Editor", Description = "When this desktop does not let Contrepoint bring the editor forward (GNOME on Wayland), the app minimizes itself so the editor gets the focus. Off: the app stays in front and you switch to the editor yourself.", Order = 5, LinuxOnly = true)]
    [GenProp]
    private bool _minimizeToShowEditor = true;

    public override void LoadFrom(UserSettings settings)
    {
        EnableArchitectureDag = settings.EnableArchitectureDag;
        ArchitectureDeclutterMinSteps = settings.ArchitectureDeclutterMinSteps;
        ArchitectureMapTokenBudget = settings.ArchitectureMapTokenBudget;
        ArchitectureRoomTokenBudget = settings.ArchitectureRoomTokenBudget;
        MinimizeToShowEditor = settings.MinimizeToShowEditor;
    }

    public override void SaveTo(UserSettings settings)
    {
        settings.EnableArchitectureDag = EnableArchitectureDag;
        settings.ArchitectureDeclutterMinSteps = Math.Clamp(ArchitectureDeclutterMinSteps, 0, 500);
        settings.ArchitectureMapTokenBudget = Math.Clamp(ArchitectureMapTokenBudget, 5000, 50000);
        settings.ArchitectureRoomTokenBudget = Math.Clamp(ArchitectureRoomTokenBudget, 2000, 15000);
        settings.MinimizeToShowEditor = MinimizeToShowEditor;
    }
}
