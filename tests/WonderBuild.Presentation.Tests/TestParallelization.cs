using Xunit;

namespace WonderBuild.Presentation.Tests;

// Test classes run in parallel: each Presentation container has its own settings (PresentationHost, TestSettings).
// A class that changes process-wide state (SystemHealthTelemetryStore.Instance, whose dispatches reach every running
// pipeline context; CommandErrors.UnhandledError) joins this collection, which runs after the others, alone.
[CollectionDefinition("SystemHealthTelemetryTests", DisableParallelization = true)]
public sealed class ProcessWideStateCollection;
