using System;
using System.Collections.Generic;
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
    private static bool _registered;
    private static bool _loading;

    /// <summary>
    /// Runs when Godot loads this assembly, before any of its nodes is built, and only registers <see cref="Read"/>: the
    /// options call it the first time anything reads them.
    /// INVARIANT: no Godot API is called here. Godot loads the assembly before its bindings are ready, and reading OS's
    /// argument lists at this point crashed the exported app natively at start on Windows and Linux (2026-12-09: exit
    /// 0xC0000005 and 139, nothing logged). Registered in the root's _EnterTree instead, it came too late: a node built
    /// with the scene had read the options already, and the app opened unwired.
    /// </summary>
#pragma warning disable CA2255 // This assembly is the app itself, loaded once by Godot: the earliest point it has.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void OnAssemblyLoaded()
    {
        _loading = true;
        try
        {
            Use();
        }
        catch (Exception ex)
        {
            // An exception here would break every type of the assembly; the root's _EnterTree reports and retries it.
            Console.Error.WriteLine($"The launch arguments could not be registered when the app loaded: {ex.Message}");
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>Registers <see cref="Read"/> once; later calls do nothing.</summary>
    public static void Use()
    {
        if (_registered) return;
        BrainLaunchOptions.UseCommandLineFrom(Read);
        _registered = true;
    }

    /// <summary>
    /// Godot's argument lists, read the first time the options are read: by then a node is being built, so the engine is
    /// up. The guard turns a read during loading (something reading the options from this assembly's start-up code) into
    /// a reported error instead of a native crash.
    /// </summary>
    private static IEnumerable<string> Read()
    {
        if (_loading)
        {
            throw new InvalidOperationException(
                "the launch options were read while Godot was still loading the app, before its API can be called");
        }
        return BrainLaunchOptions.FromHostArguments(OS.GetExecutablePath(), OS.GetCmdlineArgs(), OS.GetCmdlineUserArgs());
    }
}
