using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace WonderBuild.Core.Configuration;

/// <summary>
/// Process-level launch switches resolved once from command-line arguments and environment variables.
/// Command-line arguments win over environment variables. All switches are optional; without them the
/// Brain runs with its default profile, default editor pipe, and no automation agent. The automation agent
/// lives outside the product and is loaded only when both its pipe and path are given.
/// </summary>
public sealed class BrainLaunchOptions
{
    public const string AutomationPipeArg = "--automation-pipe";
    public const string AutomationAgentArg = "--automation-agent";
    public const string ProfileRootArg = "--profile-root";
    public const string HandsPipeArg = "--hands-pipe";

    /// <summary>Start, check the key store, log the result and exit: 0 passed, 2 failed (see <see cref="AppSelfTest"/>).</summary>
    public const string SelfTestArg = "--self-test";

    /// <summary>With <see cref="SelfTestArg"/>: check only that the app starts (a CI runner without a keyring).</summary>
    public const string SelfTestNoKeyStoreArg = "--self-test-no-keystore";
    public const string AutomationPipeEnv = "WB_AUTOMATION_PIPE";
    public const string AutomationAgentEnv = "WB_AUTOMATION_AGENT";
    public const string ProfileRootEnv = "WB_PROFILE_ROOT";
    public const string HandsPipeEnv = "WB_HANDS_PIPE";
    public const string UnattendedEnv = "WB_UNATTENDED";
    public const string DefaultHandsPipeName = "WonderBuildBridge";
    public const string DefaultInstanceMutexName = @"Local\WonderBuild_Brain_Instance_Lock";

    private static readonly Lazy<BrainLaunchOptions> _current =
        new(() => Parse(CommandLine, Environment.GetEnvironmentVariable));

    private static readonly HostCommandLine _hostCommandLine = new();

    public static BrainLaunchOptions Current => _current.Value;

    /// <summary>
    /// The process's arguments, which every launch switch is read from: the ones the host set with
    /// <see cref="UseCommandLine"/> or <see cref="UseCommandLineFrom"/>, else <see cref="Environment.GetCommandLineArgs"/>.
    /// Read them here, never from Environment: in the Godot app .NET runs inside Godot, and on Linux and macOS it is given
    /// no arguments at all (Windows reads the process's command line from the OS), so --self-test, --profile-root and
    /// --hands-pipe were lost.
    /// </summary>
    public static string[] CommandLine => _hostCommandLine.Get(Environment.GetCommandLineArgs);

    /// <summary>
    /// The host's own list of the process's arguments, given before anything reads <see cref="Current"/>.
    /// INVARIANT: the options are read once; setting the arguments after that throws, so a late call cannot leave the
    /// app running on options read from the wrong list.
    /// </summary>
    public static void UseCommandLine(IEnumerable<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (_current.IsValueCreated)
        {
            throw new InvalidOperationException("The launch options were read before the host set the command line.");
        }
        _hostCommandLine.Set(args);
    }

    /// <summary>
    /// How to read the host's own list of the process's arguments, given before anything reads <see cref="Current"/>
    /// and called the first time something does (once; the result is kept). For a host whose API cannot be called yet
    /// when it registers: Godot loads the app's assembly before its bindings are ready, and an early call crashed the
    /// exported app natively on every system (2026-12-09).
    /// </summary>
    public static void UseCommandLineFrom(Func<IEnumerable<string>> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (_current.IsValueCreated)
        {
            throw new InvalidOperationException("The launch options were read before the host set the command line.");
        }
        _hostCommandLine.SetSource(source);
    }

    /// <summary>
    /// The process's arguments as a host that splits them knows them: the program, the engine's own arguments, then the
    /// user arguments (Godot gives those after "--" separately). Only the switches are looked for, so the order of the two
    /// lists does not matter, and an argument in both is harmless.
    /// </summary>
    public static string[] FromHostArguments(string program, IEnumerable<string> engineArgs, IEnumerable<string> userArgs)
    {
        ArgumentNullException.ThrowIfNull(engineArgs);
        ArgumentNullException.ThrowIfNull(userArgs);
        return new[] { program ?? string.Empty }.Concat(engineArgs).Concat(userArgs).ToArray();
    }

    public string? AutomationPipeName { get; }
    public string? AutomationAgentPath { get; }
    public string? ProfileRoot { get; }
    public string HandsPipeName { get; }

    /// <summary>
    /// Nobody watches this run (<see cref="UnattendedEnv"/> = 1, set by the e2e runner): startup dialogs are skipped. An
    /// automation agent alone does not imply it; a Brain started from the test window's "Launch Brain" is used by hand.
    /// </summary>
    public bool IsUnattended { get; }

    /// <summary><see cref="SelfTestArg"/>: a headless start-up check that exits by itself. Implies <see cref="IsUnattended"/>.</summary>
    public bool IsSelfTest { get; }

    /// <summary><see cref="SelfTestNoKeyStoreArg"/>: the self-test leaves the key store out.</summary>
    public bool SelfTestSkipsKeyStore { get; private init; }

    public bool IsAutomationEnabled => AutomationPipeName != null;
    public bool IsIsolatedProfile => ProfileRoot != null;

    /// <summary>
    /// Isolated profiles get their own instance mutex so a second Brain can run beside the default one.
    /// </summary>
    public string InstanceMutexName => ProfileRoot == null
        ? DefaultInstanceMutexName
        : $"{DefaultInstanceMutexName}_{HashPath(ProfileRoot, ignoreCase: !OperatingSystem.IsLinux())}";

    private BrainLaunchOptions(string? automationPipeName, string? automationAgentPath, string? profileRoot, string handsPipeName, bool isUnattended, bool isSelfTest)
    {
        IsSelfTest = isSelfTest;
        IsUnattended = isUnattended || isSelfTest;
        AutomationPipeName = automationPipeName;
        AutomationAgentPath = automationAgentPath;
        ProfileRoot = profileRoot;
        HandsPipeName = handsPipeName;
    }

    public static BrainLaunchOptions Parse(string[] args, Func<string, string?> getEnvironmentVariable)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);

        string? automationPipe = Resolve(args, AutomationPipeArg, AutomationPipeEnv, getEnvironmentVariable);
        string? automationAgent = Resolve(args, AutomationAgentArg, AutomationAgentEnv, getEnvironmentVariable);
        string? profileRoot = Resolve(args, ProfileRootArg, ProfileRootEnv, getEnvironmentVariable);
        string? handsPipe = Resolve(args, HandsPipeArg, HandsPipeEnv, getEnvironmentVariable);

        ValidatePipeName(automationPipe, AutomationPipeArg);
        ValidatePipeName(handsPipe, HandsPipeArg);

        if (profileRoot != null && !Path.IsPathFullyQualified(profileRoot))
        {
            throw new ArgumentException($"{ProfileRootArg} must be an absolute path, got '{profileRoot}'.");
        }

        if ((automationPipe == null) != (automationAgent == null))
        {
            throw new ArgumentException($"{AutomationPipeArg} and {AutomationAgentArg} must be provided together.");
        }

        if (automationAgent != null && !Path.IsPathFullyQualified(automationAgent))
        {
            throw new ArgumentException($"{AutomationAgentArg} must be an absolute path, got '{automationAgent}'.");
        }

        string? unattended = getEnvironmentVariable(UnattendedEnv)?.Trim();
        if (!string.IsNullOrEmpty(unattended) && unattended is not ("0" or "1"))
        {
            throw new ArgumentException($"{UnattendedEnv} must be 1 or 0, got '{unattended}'.");
        }

        bool selfTest = Array.Exists(args, a => string.Equals(a, SelfTestArg, StringComparison.OrdinalIgnoreCase));
        bool skipKeyStore = Array.Exists(args, a => string.Equals(a, SelfTestNoKeyStoreArg, StringComparison.OrdinalIgnoreCase));
        return new BrainLaunchOptions(automationPipe, automationAgent, profileRoot, handsPipe ?? DefaultHandsPipeName, unattended == "1", selfTest || skipKeyStore)
        {
            SelfTestSkipsKeyStore = skipKeyStore
        };
    }

    private static string? Resolve(string[] args, string argName, string envName, Func<string, string?> getEnv)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (!string.Equals(args[i], argName, StringComparison.OrdinalIgnoreCase)) continue;

            if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                throw new ArgumentException($"Launch argument '{argName}' requires a value.");
            }

            return args[i + 1].Trim();
        }

        var envValue = getEnv(envName);
        return string.IsNullOrWhiteSpace(envValue) ? null : envValue.Trim();
    }

    private static void ValidatePipeName(string? pipeName, string argName)
    {
        if (pipeName == null) return;

        if (pipeName.Length == 0 || pipeName.IndexOfAny(new[] { '\\', '/', ':' }) >= 0)
        {
            throw new ArgumentException($"{argName} must be a bare pipe name without path separators, got '{pipeName}'.");
        }
    }

    /// <summary>
    /// A short hash of <paramref name="path"/>'s full form. Case is ignored where the file system usually ignores it
    /// (Windows, macOS): on Linux two profile folders that differ only in case are two profiles.
    /// </summary>
    internal static string HashPath(string path, bool ignoreCase)
    {
        var full = Path.GetFullPath(path).TrimEnd('\\', '/');
        var normalized = ignoreCase ? full.ToUpperInvariant() : full;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(hash, 0, 8);
    }
}

/// <summary>
/// The host's list of the process's arguments: given as a list, or read once from a source the first time it is asked
/// for (and kept, a failure included). Without either, the process's own arguments.
/// </summary>
internal sealed class HostCommandLine
{
    private readonly object _gate = new();
    private string[]? _args;
    private Func<IEnumerable<string>>? _source;

    public void Set(IEnumerable<string> args)
    {
        lock (_gate) _args = args.ToArray();
    }

    public void SetSource(Func<IEnumerable<string>> source)
    {
        lock (_gate) _source = source;
    }

    /// <summary>A copy of the arguments; <paramref name="processArgs"/> when the host gave none or its source failed.</summary>
    public string[] Get(Func<string[]> processArgs)
    {
        lock (_gate)
        {
            if (_args == null && _source != null)
            {
                try
                {
                    _args = _source().ToArray();
                }
                catch (Exception ex)
                {
                    // Read once and kept either way. No logger runs yet, so the reason goes to standard error; the
                    // process's own arguments are what is left (complete on Windows, empty inside Godot on Linux and macOS).
                    Console.Error.WriteLine($"The launch arguments could not be read from the host: {ex.Message}");
                    _args = processArgs();
                }
            }
            return (string[])(_args ?? processArgs()).Clone();
        }
    }
}
