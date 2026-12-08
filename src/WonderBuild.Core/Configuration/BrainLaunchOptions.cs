using System;
using System.IO;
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
        new(() => Parse(Environment.GetCommandLineArgs(), Environment.GetEnvironmentVariable));

    public static BrainLaunchOptions Current => _current.Value;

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
        : $"{DefaultInstanceMutexName}_{HashPath(ProfileRoot)}";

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

    private static string HashPath(string path)
    {
        var normalized = Path.GetFullPath(path).TrimEnd('\\', '/').ToUpperInvariant();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(hash, 0, 8);
    }
}
