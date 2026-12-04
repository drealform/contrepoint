using System;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using WonderBuild.Core.Logging;

namespace WonderBuild.Presentation.Tests;

internal static class PresentationTestSetup
{
    private const string TempLogPrefix = "WonderBuild_Test_Logs_";
    private static readonly string TempLogDir = Path.Combine(Path.GetTempPath(), TempLogPrefix + Guid.NewGuid().ToString("N"));

    [ModuleInitializer]
    internal static void Initialize()
    {
        // Each test run gets its own log folder (runs may overlap) and deletes it when the process exits; folders an
        // aborted run left behind are cleared once they are a day old.
        DeleteStaleLogFolders(TimeSpan.FromDays(1));
        Directory.CreateDirectory(TempLogDir);
        AppLogger.OverrideLogPath = TempLogDir;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => TryDelete(TempLogDir);

        // Formatted numbers ("12.4s", "4,812") follow the current culture, which is right for the UI; tests pin it
        // so their expected text holds on any machine.
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
    }

    private static void DeleteStaleLogFolders(TimeSpan age)
    {
        foreach (var folder in Directory.EnumerateDirectories(Path.GetTempPath(), TempLogPrefix + "*"))
        {
            if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(folder) > age) TryDelete(folder);
        }
    }

    private static void TryDelete(string folder)
    {
        try { Directory.Delete(folder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // in use by another run: the next one clears it
    }
}
