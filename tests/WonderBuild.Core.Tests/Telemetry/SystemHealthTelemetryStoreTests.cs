using WonderBuild.Core.Telemetry;

namespace WonderBuild.Core.Tests.Telemetry;

// INVARIANT: SystemHealthTelemetryStore.Instance is process-wide; classes touching it share this collection so they never run in parallel.
[Collection("SystemHealthTelemetryStore")]
public sealed class SystemHealthTelemetryStoreTests
{
    [Fact]
    public void PromptRetry_And_Phase1MissingFiles_TelemetryRecordingAndProperties()
    {
        var store = SystemHealthTelemetryStore.Instance;
        store.Clear();

        store.RecordErrorRetry("PrimaryProfile", "gemini-2.5-pro", "Phase 1 Plan", 1, 3, "HTTP 503 Service Unavailable");
        store.RecordPhase1MissingFiles(new[] { "src/Core/Model.cs", "src/Core/Service.cs" });

        var retries = store.GetRecentRetries();
        Assert.Single(retries);
        Assert.Equal("Phase 1 Plan", retries[0].PhaseName);
        Assert.Equal("PrimaryProfile", retries[0].ProfileName);
        Assert.Equal("gemini-2.5-pro", retries[0].ModelName);
        Assert.Equal(1, retries[0].AttemptNumber);
        Assert.Equal(3, retries[0].MaxRetries);
        Assert.Equal("1/3", retries[0].AttemptDisplay);
        Assert.Equal("HTTP 503 Service Unavailable", retries[0].ErrorMessage);

        var missingFiles = store.GetPhase1MissingFiles();
        Assert.Single(missingFiles);
        Assert.Equal(2, missingFiles[0].MissingFiles.Count);
        Assert.Equal("src/Core/Model.cs", missingFiles[0].MissingFiles[0]);
        Assert.Equal("src/Core/Service.cs", missingFiles[0].MissingFiles[1]);
    }

    [Fact]
    public void RecordLlmDispatch_AListenerThatThrows_DoesNotStopTheOthersOrTheCaller()
    {
        var store = SystemHealthTelemetryStore.Instance;
        int calls = 0;
        Action<LlmDispatchTelemetry> failing = _ => throw new InvalidOperationException("listener bug");
        Action<LlmDispatchTelemetry> counting = _ => calls++;
        Action failingChanged = () => throw new InvalidOperationException("listener bug");

        store.LlmDispatchRecorded += failing;
        store.LlmDispatchRecorded += counting;
        store.TelemetryChanged += failingChanged;
        try
        {
            store.RecordLlmDispatch(new LlmDispatchTelemetry(Guid.NewGuid(), DateTime.UtcNow, "Phase 1", "p", "m", "e", false,
                1, 2, 3, 4, 0, 0, 0, true, null));

            Assert.Equal(1, calls);
        }
        finally
        {
            store.LlmDispatchRecorded -= failing;
            store.LlmDispatchRecorded -= counting;
            store.TelemetryChanged -= failingChanged;
        }
    }
}
