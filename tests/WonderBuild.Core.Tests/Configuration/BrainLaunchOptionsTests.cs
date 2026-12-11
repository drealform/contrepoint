using WonderBuild.Core.Configuration;

namespace WonderBuild.Core.Tests.Configuration;

public sealed class BrainLaunchOptionsTests
{
    private static readonly Func<string, string?> NoEnv = _ => null;

    /// <summary>
    /// The export self-test as Godot hands its arguments over on Linux and macOS: the engine's ("--headless") and the
    /// ones after "--" in a list of their own. Every switch is read from them.
    /// </summary>
    [Fact]
    public void GodotsArgumentLists_GiveEverySwitch()
    {
        string profile = Path.Combine(Path.GetTempPath(), "selftest-profile");
        string[] args = BrainLaunchOptions.FromHostArguments(
            "/tmp/Contrepoint.Godot.x86_64",
            new[] { "--headless" },
            new[] { "--wb-brain", "--self-test-no-keystore", "--profile-root", profile, "--hands-pipe", "ContrepointSelfTest" });

        var options = BrainLaunchOptions.Parse(args, NoEnv);

        Assert.True(options.IsSelfTest);
        Assert.True(options.SelfTestSkipsKeyStore);
        Assert.True(options.IsUnattended);
        Assert.Equal(profile, options.ProfileRoot);
        Assert.Equal("ContrepointSelfTest", options.HandsPipeName);
    }

    [Fact]
    public void UseCommandLine_AfterTheOptionsWereRead_IsRefused()
    {
        _ = BrainLaunchOptions.Current; // read once, as every app does at start

        Assert.Throws<InvalidOperationException>(() => BrainLaunchOptions.UseCommandLine(new[] { "Brain", "--self-test" }));
        Assert.False(BrainLaunchOptions.Current.IsSelfTest);
    }

    [Fact]
    public void UseCommandLineFrom_AfterTheOptionsWereRead_IsRefused()
    {
        _ = BrainLaunchOptions.Current;

        Assert.Throws<InvalidOperationException>(() => BrainLaunchOptions.UseCommandLineFrom(() => new[] { "Brain", "--self-test" }));
    }

    /// <summary>
    /// Godot's source is registered while the app's assembly loads and read only when the options are first read (its API
    /// cannot be called at load): it is called once, and its list is kept.
    /// </summary>
    [Fact]
    public void HostCommandLine_ReadsItsSourceOnFirstUse_Once()
    {
        var line = new HostCommandLine();
        int calls = 0;
        line.SetSource(() => { calls++; return new[] { "app", "--self-test" }; });

        Assert.Equal(0, calls); // registering reads nothing
        Assert.Equal(new[] { "app", "--self-test" }, line.Get(() => new[] { "process" }));
        Assert.Equal(new[] { "app", "--self-test" }, line.Get(() => new[] { "process" }));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void HostCommandLine_ASourceThatFails_FallsBackToTheProcessArguments_AndIsNotCalledAgain()
    {
        var line = new HostCommandLine();
        int calls = 0;
        line.SetSource(() => { calls++; throw new InvalidOperationException("not ready"); });

        Assert.Equal(new[] { "process" }, line.Get(() => new[] { "process" }));
        Assert.Equal(new[] { "process" }, line.Get(() => new[] { "process" }));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void HostCommandLine_WithoutAHostList_IsTheProcessArguments()
    {
        Assert.Equal(new[] { "process" }, new HostCommandLine().Get(() => new[] { "process" }));
    }

    [Fact]
    public void CommandLine_IsACopy()
    {
        string[] first = BrainLaunchOptions.CommandLine;
        if (first.Length > 0) first[0] = "changed";

        Assert.NotEqual("changed", BrainLaunchOptions.CommandLine.FirstOrDefault());
    }

    /// <summary>
    /// Only the launch options read the process's arguments: Environment.GetCommandLineArgs() is empty inside Godot on
    /// Linux and macOS, so a direct call elsewhere misses the arguments there.
    /// </summary>
    [Fact]
    public void NoProductCode_ReadsTheCommandLineFromEnvironment()
    {
        string src = Path.Combine(FindRepoRoot(), "src");
        var callers = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}.godot{Path.DirectorySeparatorChar}"))
            .Where(f => Path.GetFileName(f) != "BrainLaunchOptions.cs")
            .Where(f => File.ReadAllText(f).Contains("Environment.GetCommandLineArgs()", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(src, f))
            .ToList();

        Assert.Empty(callers);
    }

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "WonderBuild.Core"))) return dir.FullName;
        }
        throw new DirectoryNotFoundException("The repository root was not found above " + AppContext.BaseDirectory);
    }

    [Fact]
    public void Parse_NoSwitches_UsesDefaults()
    {
        var options = BrainLaunchOptions.Parse(new[] { "Brain.exe" }, NoEnv);

        Assert.False(options.IsAutomationEnabled);
        Assert.False(options.IsIsolatedProfile);
        Assert.Equal(BrainLaunchOptions.DefaultHandsPipeName, options.HandsPipeName);
        Assert.Equal(BrainLaunchOptions.DefaultInstanceMutexName, options.InstanceMutexName);
    }

    /// <summary>
    /// A Brain launched from an editor window that serves a fallback pipe gets only
    /// --hands-pipe: it uses that pipe with the default profile and the default instance lock, so it never runs beside
    /// another default-profile Brain.
    /// </summary>
    [Fact]
    public void Parse_PipeWithoutProfile_KeepsTheDefaultProfileAndInstanceLock()
    {
        var options = BrainLaunchOptions.Parse(new[] { "Brain.exe", "--hands-pipe", "WonderBuildBridge-cursor-4242" }, NoEnv);

        Assert.Equal("WonderBuildBridge-cursor-4242", options.HandsPipeName);
        Assert.False(options.IsIsolatedProfile);
        Assert.Equal(BrainLaunchOptions.DefaultInstanceMutexName, options.InstanceMutexName);
    }

    [Fact]
    public void Parse_ArgumentsOverrideEnvironment()
    {
        var env = new Dictionary<string, string?>
        {
            [BrainLaunchOptions.HandsPipeEnv] = "from-env",
            [BrainLaunchOptions.AutomationPipeEnv] = "auto-env",
            [BrainLaunchOptions.AutomationAgentEnv] = AgentDll
        };

        var options = BrainLaunchOptions.Parse(new[] { "Brain.exe", "--hands-pipe", "from-arg" }, k => env.GetValueOrDefault(k));

        Assert.Equal("from-arg", options.HandsPipeName);
        Assert.Equal("auto-env", options.AutomationPipeName);
        Assert.True(options.IsAutomationEnabled);
    }

    // Absolute on every OS: a "C:\" path is not absolute on Linux and macOS.
    private static readonly string AgentDll = Path.Combine(Path.GetTempPath(), "agent", "env.dll");

    [Theory]
    [InlineData(null, false)]
    [InlineData("0", false)]
    [InlineData("1", true)]
    public void Parse_Unattended_ComesFromItsOwnSwitch_NotFromAutomation(string? value, bool expected)
    {
        var env = new Dictionary<string, string?>
        {
            [BrainLaunchOptions.AutomationPipeEnv] = "auto-env",
            [BrainLaunchOptions.AutomationAgentEnv] = AgentDll,
            [BrainLaunchOptions.UnattendedEnv] = value
        };

        var options = BrainLaunchOptions.Parse(new[] { "Brain.exe" }, k => env.GetValueOrDefault(k));

        Assert.True(options.IsAutomationEnabled);
        Assert.Equal(expected, options.IsUnattended);
    }

    [Fact]
    public void Parse_UnattendedOtherThanZeroOrOne_Throws() =>
        Assert.Throws<ArgumentException>(() => BrainLaunchOptions.Parse(new[] { "Brain.exe" }, k => k == BrainLaunchOptions.UnattendedEnv ? "yes" : null));

    [Fact]
    public void Parse_ProfileRoot_DerivesDistinctMutex()
    {
        var a = BrainLaunchOptions.Parse(new[] { "--profile-root", Path.Combine(Path.GetTempPath(), "profiles", "a") }, NoEnv);
        var b = BrainLaunchOptions.Parse(new[] { "--profile-root", Path.Combine(Path.GetTempPath(), "profiles", "b") }, NoEnv);

        Assert.True(a.IsIsolatedProfile);
        Assert.StartsWith(BrainLaunchOptions.DefaultInstanceMutexName + "_", a.InstanceMutexName);
        Assert.NotEqual(a.InstanceMutexName, b.InstanceMutexName);
    }

    [Fact]
    public void HashPath_KeepsCaseWhereTheFileSystemDoes()
    {
        var lower = Path.Combine(Path.GetTempPath(), "profiles", "work");
        var upper = Path.Combine(Path.GetTempPath(), "profiles", "WORK");

        Assert.Equal(BrainLaunchOptions.HashPath(lower, ignoreCase: true), BrainLaunchOptions.HashPath(upper, ignoreCase: true));
        Assert.NotEqual(BrainLaunchOptions.HashPath(lower, ignoreCase: false), BrainLaunchOptions.HashPath(upper, ignoreCase: false));
    }

    public static TheoryData<string[]> InvalidArguments => new()
    {
        new[] { "--automation-pipe", "p" },
        new[] { "--automation-agent", @"C:\a.dll" },
        new[] { "--profile-root", @"relative\path" },
        new[] { "--hands-pipe", @"bad\name" },
        new[] { "--hands-pipe" },
        new[] { "--automation-pipe", "--automation-agent", @"C:\a.dll" }
    };

    [Theory]
    [MemberData(nameof(InvalidArguments))]
    public void Parse_InvalidCombinations_Throw(string[] args)
    {
        Assert.Throws<ArgumentException>(() => BrainLaunchOptions.Parse(args, NoEnv));
    }
}
