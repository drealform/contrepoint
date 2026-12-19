using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Serilog.Core;
using Serilog.Events;
using WonderBuild.Presentation.Services;
using Xunit;

namespace WonderBuild.Presentation.Tests;

/// <summary>The Hands core's log lines reach the app's log once the in-app editor host runs.</summary>
[Collection("SystemHealthTelemetryTests")] // replaces the process-wide Serilog logger and the core's Logger.Sink
public sealed class InAppEditorHostsCoreLogTests
{
    [Fact]
    public async Task A_core_log_line_reaches_the_app_log_with_the_editor_hosts_prefix()
    {
        string marker = "core-log-" + Guid.NewGuid().ToString("N");
        var collected = new Collector();
        var previous = Serilog.Log.Logger;
        var previousSink = WonderBuild.Hands.Host.Core.Logger.Sink;
        using var logger = new Serilog.LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(collected).CreateLogger();
        Serilog.Log.Logger = logger;
        try
        {
            await using var hosts = new InAppEditorHosts();
            hosts.Start("ContrepointEditor-test-" + Guid.NewGuid().ToString("N")[..8], _ => { }, wslFolder: null);

            WonderBuild.Hands.Host.Core.Logger.Warn("anchorMatcher", marker);
        }
        finally
        {
            Serilog.Log.Logger = previous;
            WonderBuild.Hands.Host.Core.Logger.Sink = previousSink;
        }

        // Other tests may log meanwhile: only the marker's line is looked at.
        var (template, message) = Assert.Single(collected.Events, e => e.Message.Contains(marker, StringComparison.Ordinal));
        Assert.Equal("[EditorHosts] {Message}", template);
        Assert.EndsWith($"[WARN] [anchorMatcher] {marker}", message, StringComparison.Ordinal);
    }

    private sealed class Collector : ILogEventSink
    {
        private readonly List<(string Template, string Message)> _events = new();

        public IReadOnlyList<(string Template, string Message)> Events
        {
            get { lock (_events) return _events.ToList(); }
        }

        public void Emit(LogEvent logEvent)
        {
            string message = logEvent.Properties.TryGetValue("Message", out var value) && value is ScalarValue { Value: string s } ? s : "";
            lock (_events) _events.Add((logEvent.MessageTemplate.Text, message));
        }
    }
}
