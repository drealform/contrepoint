using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Licensing;

namespace WonderBuild.Presentation.ViewModels.Settings;

/// <summary>
/// How things look and move, never what the app does: first what people change (theme, text size, effects), then which
/// cards start open, then the decoration.
/// </summary>
[GenViewModel]
public sealed partial class AppearanceSettingsSectionViewModel : AutoSettingsSectionViewModel
{
    private const int MinimumFontSizeOffset = UserSettings.MinimumGlobalFontSizeOffset;

    private readonly LicenseService? _license;

    /// <param name="license">Gates the key-benefit themes; null (tests, the fallback section) gates nothing.</param>
    public AppearanceSettingsSectionViewModel(LicenseService? license = null)
    {
        _license = license;
        // A key registered or removed with Settings open: the note follows (the section lives as long as the licence).
        if (_license != null) _license.Changed += () => OnPropertyChanged(nameof(GraphThemeNote));
    }

    public override string SectionTitle => "Appearance";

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

    public ObservableCollection<string> FontSizeOptions { get; } =
        new(Enumerable.Range(MinimumFontSizeOffset, UserSettings.MaximumGlobalFontSizeOffset - MinimumFontSizeOffset + 1).Select(FontSizeOption));

    private static string FontSizeOption(int offset) =>
        offset == 0 ? "0 (Default)" : offset.ToString("+0;-0", CultureInfo.InvariantCulture);

    [SettingProperty("Global Font Size", Description = "Adjusts text size throughout the app.", Order = 2, OptionsSource = nameof(FontSizeOptions))]
    [GenProp]
    private string _globalFontSizeOffset = FontSizeOption(0);

    public ObservableCollection<string> AvailableFontFamilies { get; } =
        new() { "Segoe UI", "Consolas", "Cascadia Code", "Arial", "Calibri" };

    [SettingProperty("Graph Font Family", Description = "Typography for graph descriptions and node badges", Order = 3, OptionsSource = nameof(AvailableFontFamilies))]
    [GenProp]
    private string _fontFamily = "Segoe UI";

    [SettingProperty("Disable Visual Effects", Description = "Turn off shaders, particles, glow pulses, and UI animations", Order = 4, NoteSource = nameof(VisualEffectsNote))]
    [GenProp]
    private bool _disableVisualEffects;

    [SettingProperty("Auto-Expand Changes", Description = "Expand staging graph change cards at or above this priority rank (Core Logic 8 down to Boilerplate 1); lower-ranked changes start collapsed", Order = 5)]
    [GenProp]
    private MutationExpandThreshold _mutationExpandThreshold = MutationExpandThreshold.Presentation;

    [SettingProperty("Default Collapse Threshold", Description = "Severity threshold for auto-collapsing challenge sparring alerts", Order = 6)]
    [GenProp]
    private ChallengeSeverity _collapseSeverity = ChallengeSeverity.Major;

    public ObservableCollection<TaskCircleDecoratorStyle> AvailableDecorators { get; } =
        new(Enum.GetValues<TaskCircleDecoratorStyle>());

    [SettingProperty("Kairos Decorator", Description = "Sets the decoration style for task circles and plan hexagons in the timeline.", Order = 7)]
    [GenProp]
    private TaskCircleDecoratorStyle _selectedDecorator = TaskCircleDecoratorStyle.AstrolabeRings;

    [SettingProperty("Telemetry Corona", Description = "Draws short rays around each task circle and plan hexagon in the timeline, in the colour of its challenge level.", Order = 8)]
    [GenProp]
    private bool _enableTelemetryCorona = true;

    [SettingProperty("Spinner Intensity", Description = "Speed and luminescence of orbit spinners", Order = 9, Min = 0.0, Max = 1.0, Step = 0.1)]
    [GenProp]
    private double _spinnerIntensity = 1.0;

    public override void LoadFrom(UserSettings settings)
    {
        SelectedGraphTheme = settings.GraphTheme;
        GlobalFontSizeOffset = FontSizeOption(settings.GetGlobalFontSizeOffset());
        DisableVisualEffects = settings.DisableVisualEffects;
        MutationExpandThreshold = settings.DefaultMutationExpandThreshold;
        CollapseSeverity = settings.DefaultCollapseSeverityThreshold;
        SelectedDecorator = settings.TaskCircleDecorator;
        EnableTelemetryCorona = settings.EnableTelemetryCorona;
        // INVARIANT: 1.0 is the spinner's fastest and most rays (OrbitPhysicsSimulator); a higher saved value changes nothing.
        SpinnerIntensity = Math.Clamp(settings.SpinnerIntensity, 0.0, 1.0);
        FontFamily = settings.GraphDescriptionFontFamily;
    }

    public override void SaveTo(UserSettings settings)
    {
        settings.GraphTheme = KeyBenefits.Allowed(SelectedGraphTheme, _license?.IsLicensed ?? true);
        int fontSize = FontSizeOptions.IndexOf(GlobalFontSizeOffset);
        if (fontSize >= 0) settings.GlobalFontSizeOffset = MinimumFontSizeOffset + fontSize;
        settings.DisableVisualEffects = DisableVisualEffects;
        settings.DefaultMutationExpandThreshold = MutationExpandThreshold;
        settings.DefaultCollapseSeverityThreshold = CollapseSeverity;
        settings.TaskCircleDecorator = SelectedDecorator;
        settings.EnableTelemetryCorona = EnableTelemetryCorona;
        settings.SpinnerIntensity = SpinnerIntensity;
        settings.GraphDescriptionFontFamily = FontFamily;
    }
}
