using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;

namespace WonderBuild.Core;

/// <summary>The folders that ship beside the app's assemblies: <c>Prompts</c>, <c>Docs</c>, <c>Benchmarks</c>.</summary>
public static class ShippedFolders
{
    // INVARIANT: next to this assembly, not AppContext.BaseDirectory: a Godot host's base directory is the engine's,
    // not .godot/mono/temp/bin. Single-file builds have no Location and fall back to the exe folder.
    [UnconditionalSuppressMessage("SingleFile", "IL3000:Avoid accessing Assembly.Location in single file apps", Justification = "An empty Location (single-file builds) falls back to AppContext.BaseDirectory.")]
    public static string PathTo(string folderName)
    {
        var location = typeof(ShippedFolders).Assembly.Location;
        var root = string.IsNullOrEmpty(location) ? null : Path.GetDirectoryName(location);
        return Path.Combine(root ?? AppContext.BaseDirectory, folderName);
    }
}
