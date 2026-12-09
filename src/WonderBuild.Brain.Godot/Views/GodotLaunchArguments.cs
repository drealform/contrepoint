using System;
using System.Runtime.CompilerServices;
using Godot;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// Gives <see cref="BrainLaunchOptions"/> the process's arguments as Godot has them: the engine's, then the ones after
/// "--". On Linux and macOS the .NET runtime inside Godot is given no arguments, so without them --self-test,
/// --profile-root and --hands-pipe were ignored there (the export self-test started a normal app and waited).
/// </summary>
internal static class GodotLaunchArguments
{
    private static bool _given;

    /// <summary>
    /// Runs when Godot loads this assembly, before any of its nodes is built.
    /// INVARIANT: the arguments are given before anything reads the launch options. Set in the root's _EnterTree they
    /// came too late (2026-12-09): a node built with the scene had already read them, setting them threw, and the app
    /// opened unwired: no connection, no settings.
    /// </summary>
#pragma warning disable CA2255 // This assembly is the app itself, loaded once by Godot: the earliest point it has.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void OnAssemblyLoaded()
    {
        try
        {
            Use();
        }
        catch (Exception ex)
        {
            // An exception here would break every type of the assembly; the root's _EnterTree reports and retries it.
            _given = false;
            GD.PrintErr($"The launch arguments could not be read from Godot when the app loaded: {ex.Message}");
        }
    }

    /// <summary>Gives the arguments once; later calls do nothing.</summary>
    public static void Use()
    {
        if (_given) return;
        _given = true;
        BrainLaunchOptions.UseCommandLine(BrainLaunchOptions.FromHostArguments(
            OS.GetExecutablePath(), OS.GetCmdlineArgs(), OS.GetCmdlineUserArgs()));
    }
}
