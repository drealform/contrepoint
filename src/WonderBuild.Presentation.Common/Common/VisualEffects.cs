using System;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Presentation.Common;

/// <summary>
/// Whether the app draws its visual effects (shaders, particles, glow pulses, UI animations): off when the user turns
/// them off, and off on a software renderer, which compiles each shader on the main thread the first time it is drawn
/// and pauses the app for seconds (measured 5-9 s under Mesa's llvmpipe in a VM).
/// </summary>
public static class VisualEffects
{
    private static volatile bool _softwareRendering;

    /// <summary>True once the app reported a renderer that draws without a graphics driver.</summary>
    public static bool SoftwareRendering => _softwareRendering;

    /// <summary>Whether effects are drawn with these settings: not turned off, and not on a software renderer.</summary>
    public static bool IsEnabled(UserSettings settings) => !_softwareRendering && !settings.DisableVisualEffects;

    /// <summary>Called once at start with the graphics adapter's name; an app that never calls it keeps its effects.</summary>
    public static void ReportRenderer(string? adapterName) => _softwareRendering = IsSoftwareRenderer(adapterName);

    /// <summary>Mesa's llvmpipe and softpipe, and Google's SwiftShader: the software renderers a GPU-less machine gets.</summary>
    public static bool IsSoftwareRenderer(string? adapterName) =>
        !string.IsNullOrWhiteSpace(adapterName)
        && (adapterName.Contains("llvmpipe", StringComparison.OrdinalIgnoreCase)
            || adapterName.Contains("softpipe", StringComparison.OrdinalIgnoreCase)
            || adapterName.Contains("SwiftShader", StringComparison.OrdinalIgnoreCase));
}
