namespace WonderBuild.Core.Tests.Logging;

/// <summary>
/// Tests that replace the process-wide <see cref="Serilog.Log.Logger"/> (directly, or through
/// <c>AppLogger.Initialize</c>/<c>Shutdown</c>). xUnit runs test classes in parallel, so one of these swapping the
/// logger while another asserts on what was logged made the other fail now and then.
/// INVARIANT: every test class that sets or closes the global logger joins this collection; its tests run one at a time.
/// </summary>
[CollectionDefinition(Name)]
public sealed class GlobalSerilogLoggerCollection
{
    public const string Name = "Global Serilog logger";
}
