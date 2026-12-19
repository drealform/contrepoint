using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Licensing;

namespace WonderBuild.Presentation.ViewModels.Settings;

[GenViewModel]
public sealed partial class GeneralSettingsSectionViewModel : AutoSettingsSectionViewModel
{
    private const int MinimumFontSizeOffset = UserSettings.MinimumGlobalFontSizeOffset;
    private const int MaximumFontSizeOffset = UserSettings.MaximumGlobalFontSizeOffset;
    private static readonly string[] FontSizeOptions = Enumerable
        .Range(MinimumFontSizeOffset, MaximumFontSizeOffset - MinimumFontSizeOffset + 1)
        .Select(offset => offset == 0 ? "0 (Default)" : offset.ToString("+0;-0", CultureInfo.InvariantCulture))
        .ToArray();
    private int _globalFontSizeOffset;

    public override string SectionTitle => "General";
    public StringSettingPropertyViewModel GlobalFontSizeSetting { get; }

    private readonly LicenseService? _license;

    /// <param name="license">Gates the key-benefit themes; null (tests, the fallback section) gates nothing.</param>
    public GeneralSettingsSectionViewModel(LicenseService? license = null)
    {
        _license = license;
        // A key registered or removed with Settings open: the note follows (the section lives as long as the licence).
        if (_license != null) _license.Changed += () => OnPropertyChanged(nameof(GraphThemeNote));
        GlobalFontSizeSetting = new StringSettingPropertyViewModel(
            nameof(UserSettings.GlobalFontSizeOffset),
            "Global Font Size",
            "Adjusts text size throughout the app.",
            category: null,
            order: 0,
            () => FontSizeOptions[_globalFontSizeOffset - MinimumFontSizeOffset],
            SetGlobalFontSizeOffset,
            FontSizeOptions);
    }

    public ObservableCollection<CelestialGraphTheme> AvailableGraphThemes { get; } =
        new(KeyBenefits.PickerOrder(CelestialThemePalette.DisplayOrder));

    [SettingProperty("Contrepoint Theme", Description = "Controls the look of the entire app.", Order = 1, NoteSource = nameof(GraphThemeNote))]
    [GenProp]
    [AlsoNotify(nameof(GraphThemeNote))]
    private CelestialGraphTheme _selectedGraphTheme = KeyBenefits.FreeGraphTheme;

    /// <summary>Shown under the theme while a key benefit is picked without a key: Save keeps the free theme.</summary>
    public string? GraphThemeNote =>
        _license != null && !_license.IsLicensed && KeyBenefits.IsKeyBenefit(SelectedGraphTheme)
            ? KeyBenefits.LockedNote(CelestialThemePalette.Get(SelectedGraphTheme).DisplayName)
            : null;

    /// <summary>Shown under Disable Visual Effects when the app turned them off itself.</summary>
    public string? VisualEffectsNote => VisualEffects.SoftwareRendering
        ? "Off on this computer: it draws without a graphics driver (software rendering), where each effect pauses the app the first time it is shown."
        : null;

    [SettingProperty("Disable Visual Effects", Description = "Turn off shaders, particles, glow pulses, and UI animations", Order = 2, NoteSource = nameof(VisualEffectsNote))]
    [GenProp]
    private bool _disableVisualEffects;

    [SettingProperty("Architecture Map", Description = "Shows the Architecture map tab and its map in every workspace, and lets runs be scoped to map nodes. Building and checking the map is free (0 LLM tokens); only Map flow and similar buttons call the model. Off turns off the tab and all its database reads.", Order = 3)]
    [GenProp]
    private bool _enableArchitectureDag = true;

    [SettingProperty("Big Map Threshold (steps)", Description = "A mapped project with at least this many steps in two or more flows gets room suggestions on its densest steps, and in All flows hides the links between flows and their labels until you select a step. 0 turns this off.", Order = 4, Min = 0, Max = 500, Step = 1)]
    [GenProp]
    private int _architectureDeclutterMinSteps = 12;

    [SettingProperty("Map Budget (tokens)", Description = "How much code outline one Map flow, Map the rest, Map called files or Update call sends to the model. A bigger project's outline is cut to fit; more keeps more of its code and costs more.", Order = 5, Min = 5000, Max = 40000, Step = 1000)]
    [GenProp]
    private int _architectureMapTokenBudget = 15000;

    [SettingProperty("Room Budget (tokens)", Description = "How much code outline one Expand into a room or Remap this room call sends to the model. More shows more of the room's code and costs more.", Order = 6, Min = 2000, Max = 15000, Step = 500)]
    [GenProp]
    private int _architectureRoomTokenBudget = 8000;

    [SettingProperty("Rank Map Outline by References", Description = "Experimental: when a project's outline must be cut, files used by many that use little (shared types, helpers) lose detail first and files that drive others keep it. Changes what new maps look like.", Order = 7)]
    [GenProp]
    private bool _architectureReferenceRankedOutline;

    [SettingProperty("Craft Mode", Description = "Flags algorithmic slices with [Craft] in Plan mode and offers a Craft stub toggle in Task mode and on planned tasks to scaffold types and wiring while stubbing the core algorithm.", Order = 8)]
    [GenProp]
    private bool _enableCraftMode;

    [SettingProperty("Minimize to Show the Editor", Description = "When this desktop does not let Contrepoint bring the editor forward (GNOME on Wayland), the app minimizes itself so the editor gets the focus. Off: the app stays in front and you switch to the editor yourself.", Order = 9, LinuxOnly = true)]
    [GenProp]
    private bool _minimizeToShowEditor = true;

    [SettingProperty("Arm the Next Change at Once", Description = "After you apply a change, the next one is armed straight away: copied to the clipboard and selected in the editor, which stays behind Contrepoint. Off: the next change is only shown, and Space (Arm next) arms it.", Order = 10)]
    [GenProp]
    private bool _armNextChangeAtOnce;

    public override void LoadFrom(UserSettings settings)
    {
        SelectedGraphTheme = settings.GraphTheme;
        _globalFontSizeOffset = settings.GetGlobalFontSizeOffset();
        GlobalFontSizeSetting.RefreshFromSource();
        DisableVisualEffects = settings.DisableVisualEffects;
        EnableCraftMode = settings.EnableCraftMode;
        EnableArchitectureDag = settings.EnableArchitectureDag;
        ArchitectureDeclutterMinSteps = settings.ArchitectureDeclutterMinSteps;
        ArchitectureMapTokenBudget = settings.ArchitectureMapTokenBudget;
        ArchitectureRoomTokenBudget = settings.ArchitectureRoomTokenBudget;
        ArchitectureReferenceRankedOutline = settings.ArchitectureReferenceRankedOutline;
        MinimizeToShowEditor = settings.MinimizeToShowEditor;
        ArmNextChangeAtOnce = settings.ArmNextChangeAtOnce;
    }

    public override void SaveTo(UserSettings settings)
    {
        settings.GraphTheme = KeyBenefits.Allowed(SelectedGraphTheme, _license?.IsLicensed ?? true);
        settings.GlobalFontSizeOffset = _globalFontSizeOffset;
        settings.DisableVisualEffects = DisableVisualEffects;
        settings.EnableCraftMode = EnableCraftMode;
        settings.EnableArchitectureDag = EnableArchitectureDag;
        settings.ArchitectureDeclutterMinSteps = Math.Clamp(ArchitectureDeclutterMinSteps, 0, 500);
        settings.ArchitectureMapTokenBudget = Math.Clamp(ArchitectureMapTokenBudget, 5000, 40000);
        settings.ArchitectureRoomTokenBudget = Math.Clamp(ArchitectureRoomTokenBudget, 2000, 15000);
        settings.ArchitectureReferenceRankedOutline = ArchitectureReferenceRankedOutline;
        settings.MinimizeToShowEditor = MinimizeToShowEditor;
        settings.ArmNextChangeAtOnce = ArmNextChangeAtOnce;
    }

    private void SetGlobalFontSizeOffset(string option)
    {
        int index = Array.IndexOf(FontSizeOptions, option);
        if (index < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(option), option, "Unknown font size offset.");
        }

        _globalFontSizeOffset = MinimumFontSizeOffset + index;
    }
}
