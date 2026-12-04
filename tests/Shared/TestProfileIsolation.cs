using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;

namespace WonderBuild.Tests.Shared;

/// <summary>
/// Gives every test run its own profile folder. Without it, code that uses UserSettingsManager.Instance (or anything
/// else rooted at BrainLaunchOptions.Current.ProfileRoot) reads and overwrites the developer's real
/// %APPDATA%\Contrepoint\settings.json. Runs when the test assembly loads, before any test touches those singletons.
/// </summary>
internal static class TestProfileIsolation
{
    private const string ProfileRootEnv = "WB_PROFILE_ROOT";

    [ModuleInitializer]
    internal static void Initialize()
    {
        string root = Path.Combine(
            Path.GetTempPath(),
            "wonderbuild-tests",
            $"{typeof(TestProfileIsolation).Assembly.GetName().Name}-{Environment.ProcessId}");
        Directory.CreateDirectory(root);
        Environment.SetEnvironmentVariable(ProfileRootEnv, root);

        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        };
    }
}
