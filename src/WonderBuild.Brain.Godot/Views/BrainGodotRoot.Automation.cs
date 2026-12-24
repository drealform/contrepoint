using System;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading.Tasks;
using Serilog;
using WonderBuild.Core.Configuration;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>
/// The out-of-product automation agent, loaded by path when the app starts with --automation-agent and
/// --automation-pipe, as the WPF app loads its own. The app has no compile-time reference to it: it names only the
/// agent's entry type.
/// </summary>
public partial class BrainGodotRoot
{
    private const string AutomationEntryTypeName = "WonderBuild.Automation.Agent.Godot.GodotAutomationAgent";

    private IAsyncDisposable? _automationAgent;

    private void AttachAutomationAgent(BrainLaunchOptions options)
    {
        if (!options.IsAutomationEnabled || _serviceProvider == null) return;
        try
        {
            string agentPath = options.AutomationAgentPath
                ?? throw new InvalidOperationException("Automation agent path is not configured.");
            if (!File.Exists(agentPath)) throw new FileNotFoundException($"Automation agent not found at '{agentPath}'.", agentPath);

            // The app's own load context, not the default one: the agent must see the app's view models and services as
            // the same types. Its own assemblies (the agent core, the protocol) resolve from its folder.
            var context = AssemblyLoadContext.GetLoadContext(typeof(BrainGodotRoot).Assembly) ?? AssemblyLoadContext.Default;
            string agentDirectory = Path.GetDirectoryName(agentPath)!;
            context.Resolving += (ctx, name) =>
            {
                string candidate = Path.Combine(agentDirectory, $"{name.Name}.dll");
                return File.Exists(candidate) ? ctx.LoadFromAssemblyPath(candidate) : null;
            };

            var entry = context.LoadFromAssemblyPath(agentPath).GetType(AutomationEntryTypeName, throwOnError: true)!
                .GetMethod("Attach", BindingFlags.Public | BindingFlags.Static, [typeof(IServiceProvider), typeof(string)])
                ?? throw new MissingMethodException(AutomationEntryTypeName, "Attach");
            _automationAgent = entry.Invoke(null, [_serviceProvider, options.AutomationPipeName!]) as IAsyncDisposable
                ?? throw new InvalidOperationException($"{AutomationEntryTypeName}.Attach must return IAsyncDisposable.");
            Log.Information("[Automation] Agent attached on pipe '{Pipe}'.", options.AutomationPipeName);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[Automation] The agent could not be attached.");
        }
    }

    private void DisposeAutomationAgent()
    {
        if (_automationAgent == null) return;
        var teardown = Task.Run(async () => await _automationAgent.DisposeAsync());
        if (!teardown.Wait(TimeSpan.FromSeconds(2))) Log.Warning("[Automation] Agent teardown timed out after 2 seconds.");
        _automationAgent = null;
    }
}
