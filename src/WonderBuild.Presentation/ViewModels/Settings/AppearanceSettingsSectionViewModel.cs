using System;
using System.Collections.ObjectModel;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Presentation.ViewModels.Settings;

/// <summary>
/// The decorative settings: how things look and move, never what the app does. Kept apart from General so the
/// settings people actually change (theme, font size, visual effects) are not buried among them.
/// </summary>
[GenViewModel]
public sealed partial class AppearanceSettingsSectionViewModel : AutoSettingsSectionViewModel
{
    public override string SectionTitle => "Appearance";

    public ObservableCollection<TaskCircleDecoratorStyle> AvailableDecorators { get; } =
        new(Enum.GetValues<TaskCircleDecoratorStyle>());

    [SettingProperty("Kairos Decorator", Description = "Sets the decoration style for task circles and plan hexagons in the timeline.", Order = 1)]
    [GenProp]
    private TaskCircleDecoratorStyle _selectedDecorator = TaskCircleDecoratorStyle.AstrolabeRings;

    [SettingProperty("Telemetry Corona", Description = "Draws short rays around each task circle and plan hexagon in the timeline, in the colour of its challenge level.", Order = 2)]
    [GenProp]
    private bool _enableTelemetryCorona = true;

    [SettingProperty("Spinner Intensity", Description = "Speed and luminescence of orbit spinners", Order = 3, Min = 0.0, Max = 1.0, Step = 0.1)]
    [GenProp]
    private double _spinnerIntensity = 1.0;

    public ObservableCollection<string> AvailableFontFamilies { get; } =
        new() { "Segoe UI", "Consolas", "Cascadia Code", "Arial", "Calibri" };

    [SettingProperty("Graph Font Family", Description = "Typography for graph descriptions and node badges", Order = 4, OptionsSource = nameof(AvailableFontFamilies))]
    [GenProp]
    private string _fontFamily = "Segoe UI";

    public override void LoadFrom(UserSettings settings)
    {
        SelectedDecorator = settings.TaskCircleDecorator;
        EnableTelemetryCorona = settings.EnableTelemetryCorona;
        // INVARIANT: 1.0 is the spinner's fastest and most rays (OrbitPhysicsSimulator); a higher saved value changes nothing.
        SpinnerIntensity = Math.Clamp(settings.SpinnerIntensity, 0.0, 1.0);
        FontFamily = settings.GraphDescriptionFontFamily;
    }

    public override void SaveTo(UserSettings settings)
    {
        settings.TaskCircleDecorator = SelectedDecorator;
        settings.EnableTelemetryCorona = EnableTelemetryCorona;
        settings.SpinnerIntensity = SpinnerIntensity;
        settings.GraphDescriptionFontFamily = FontFamily;
    }
}
