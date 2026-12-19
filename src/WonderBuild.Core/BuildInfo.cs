using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Reflection;

namespace WonderBuild.Core;

public static class BuildInfo
{
    /// <summary>
    /// The file the app assembly was built to, for a host that loads it from memory (the Godot Brain run from source:
    /// its assembly has no Location, so the build date would otherwise be the Godot editor's file date).
    /// </summary>
    public static string? AppAssemblyFile { get; set; }

    public static Assembly ResolveAppAssembly(Assembly? assembly = null)
    {
        if (assembly != null) return assembly;

        var entry = Assembly.GetEntryAssembly();
        if (entry != null && !entry.FullName?.StartsWith("Godot", StringComparison.OrdinalIgnoreCase) == true)
        {
            return entry;
        }

        var appAssembly = AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(a => a.GetName().Name is { } name &&
                (name.StartsWith("WonderBuild.Brain", StringComparison.OrdinalIgnoreCase) ||
                 name.StartsWith("Contrepoint.", StringComparison.OrdinalIgnoreCase)))
            ?? typeof(BuildInfo).Assembly;

        return appAssembly;
    }

    public static string GetVersion(Assembly? assembly = null)
    {
        var target = ResolveAppAssembly(assembly);
        var infoVer = target.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVer))
        {
            int plusIndex = infoVer.IndexOf('+');
            return plusIndex > 0 ? infoVer.Substring(0, plusIndex) : infoVer;
        }

        return target.GetName().Version?.ToString(3) ?? "0.1.0";
    }

    [UnconditionalSuppressMessage("SingleFile", "IL3000:Avoid accessing Assembly.Location in single file apps", Justification = "Safely falls back to Environment.ProcessPath if Assembly.Location is empty in single-file deployments.")]
    public static string GetBuildTimestamp(Assembly? assembly = null)
    {
        var target = ResolveAppAssembly(assembly);

        // 1. Check compile-time AssemblyMetadata attribute
        var metadataAttr = target.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => string.Equals(a.Key, "BuildTimestamp", StringComparison.OrdinalIgnoreCase));
        if (metadataAttr != null && !string.IsNullOrWhiteSpace(metadataAttr.Value))
        {
            // Stamped in UTC (Directory.Build.props).
            return metadataAttr.Value.Trim() + UtcSuffix;
        }

        // 2. Fallback to physical assembly binary or process executable last write time
        try
        {
            string? location = assembly == null ? AppAssemblyFile : null;
            try
            {
                if (string.IsNullOrEmpty(location)) location = target.Location;
            }
            catch
            {
                // Ignore reflection access errors
            }

            string? targetPath = !string.IsNullOrEmpty(location) ? location : Environment.ProcessPath;
            if (!string.IsNullOrEmpty(targetPath) && File.Exists(targetPath))
            {
                return File.GetLastWriteTimeUtc(targetPath).ToString("yyyy-MM-dd HH:mm:ss") + UtcSuffix;
            }
        }
        catch
        {
            // Ignore access errors on sandboxed paths
        }

        return DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss") + UtcSuffix;
    }

    /// <summary>Every build time is UTC and says so: a release built on GitHub and one built here read alike.</summary>
    public const string UtcSuffix = " UTC";

    public static string GetDisplayString(string appName, Assembly? assembly = null)
    {
        string ver = GetVersion(assembly);
        string date = GetBuildTimestamp(assembly);
        return $"{appName} v{ver} (Built: {date})";
    }

    /// <summary>
    /// The runtime and system the app runs on, for the first lines of the log: a bug report from a machine nobody here
    /// has says which .NET and which OS (".NET 10.0.15 on Microsoft Windows 10.0.26300, X64 process on X64").
    /// </summary>
    public static string GetRuntimeString() =>
        $"{System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription} on " +
        $"{System.Runtime.InteropServices.RuntimeInformation.OSDescription.Trim()}, " +
        $"{System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture} process on " +
        $"{System.Runtime.InteropServices.RuntimeInformation.OSArchitecture}";
}
