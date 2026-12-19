namespace WonderBuild.Hands.Host.Tests;

// Test classes run in parallel. A class that swaps the core's process-wide Logger.Sink (to read the lines it logs) joins
// this collection, which runs after the others, alone: a parallel swap would take its lines or put back the wrong sink.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class CoreLoggerCollection
{
    public const string Name = "CoreLoggerSink";
}
