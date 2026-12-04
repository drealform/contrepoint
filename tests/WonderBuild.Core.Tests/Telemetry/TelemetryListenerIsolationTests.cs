using WonderBuild.Core.Telemetry;

namespace WonderBuild.Core.Tests.Telemetry;

[Collection("SystemHealthTelemetryStore")]
public sealed class TelemetryListenerIsolationTests
{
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
