using System;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Presentation.Abstractions;

/// <summary>
/// Platform-agnostic contract for dynamically switching celestial graph visual themes at runtime.
/// </summary>
public interface IGraphThemeService
{
    CelestialGraphTheme CurrentTheme { get; }

    event Action<CelestialGraphTheme>? ThemeChanged;

    void ApplyTheme(CelestialGraphTheme theme);
}
