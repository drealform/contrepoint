using System;
using Serilog;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Brain.Godot.Themes;

/// <summary>
/// Godot 4.7 implementation of <see cref="IGraphThemeService"/> backed by <see cref="CelestialThemePalette"/>.
/// </summary>
public sealed class GodotGraphThemeService : IGraphThemeService
{
    private bool _initialized;

    public CelestialGraphTheme CurrentTheme { get; private set; } = CelestialGraphTheme.CopernicanHeliocentric;

    public CelestialThemeDescriptor CurrentDescriptor => CelestialThemePalette.Get(CurrentTheme);

    public event Action<CelestialGraphTheme>? ThemeChanged;

    public void ApplyTheme(CelestialGraphTheme theme)
    {
        if (_initialized && CurrentTheme == theme)
        {
            return;
        }

        _initialized = true;
        CurrentTheme = theme;
        WpfColors.ApplyTheme(theme);
        ThemeChanged?.Invoke(theme);
        Log.Information("[GodotGraphThemeService] Applied celestial graph theme: {Theme}", theme);
    }
}
