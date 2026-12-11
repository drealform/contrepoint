// Every project that compiles this file can write TestSettings.NewManager() without a using.
global using WonderBuild.Tests.Shared;
using System;
using System.IO;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Tests.Shared;

/// <summary>
/// A settings object of a test's own, in a new folder under the test run's profile root (TestProfileIsolation), so tests
/// that change settings can run in parallel: none of them shares <see cref="UserSettingsManager.Instance"/>.
/// </summary>
internal static class TestSettings
{
    public static UserSettingsManager NewManager()
    {
        string root = Path.Combine(
            Environment.GetEnvironmentVariable(BrainLaunchOptions.ProfileRootEnv) ?? Path.GetTempPath(),
            "settings-" + Guid.NewGuid().ToString("N"));
        return new UserSettingsManager(root);
    }
}
