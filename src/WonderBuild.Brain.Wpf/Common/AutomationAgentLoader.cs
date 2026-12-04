using System;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Brain.Wpf.Common;

/// <summary>
/// Loads the out-of-product automation agent by path. The Brain has no compile-time reference to it;
/// the agent's own dependencies resolve from its folder, shared WonderBuild assemblies from the Brain.
/// </summary>
internal static class AutomationAgentLoader
{
    private const string EntryTypeName = "WonderBuild.Automation.Agent.AutomationAgent";
    private const string EntryMethodName = "Attach";

    public static IAsyncDisposable Attach(BrainLaunchOptions options, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(services);

        string agentPath = options.AutomationAgentPath
            ?? throw new InvalidOperationException("Automation agent path is not configured.");
        string pipeName = options.AutomationPipeName
            ?? throw new InvalidOperationException("Automation pipe name is not configured.");

        if (!File.Exists(agentPath))
        {
            throw new FileNotFoundException($"Automation agent not found at '{agentPath}'.", agentPath);
        }

        string agentDirectory = Path.GetDirectoryName(agentPath)!;
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            string candidate = Path.Combine(agentDirectory, $"{name.Name}.dll");
            return File.Exists(candidate) ? context.LoadFromAssemblyPath(candidate) : null;
        };

        var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(agentPath);
        var entry = assembly.GetType(EntryTypeName, throwOnError: true)!
            .GetMethod(EntryMethodName, BindingFlags.Public | BindingFlags.Static, new[] { typeof(IServiceProvider), typeof(string) })
            ?? throw new MissingMethodException(EntryTypeName, EntryMethodName);

        return entry.Invoke(null, new object[] { services, pipeName }) as IAsyncDisposable
            ?? throw new InvalidOperationException($"{EntryTypeName}.{EntryMethodName} must return IAsyncDisposable.");
    }
}
