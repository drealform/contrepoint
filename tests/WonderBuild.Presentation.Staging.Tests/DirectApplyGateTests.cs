using System;
using WonderBuild.Presentation.Staging.Coordination;
using Xunit;

namespace WonderBuild.Presentation.Staging.Tests;

public sealed class DirectApplyGateTests
{
    private DateTime _now = new(2026, 11, 10, 12, 0, 0, DateTimeKind.Utc);

    private DirectApplyGate Gate() => new(() => _now);

    [Fact]
    public void WithTheSettingOff_NothingIsHeldBack()
    {
        var gate = Gate();
        for (int i = 0; i < 6; i++) gate.RecordApplied(new object(), "Moderate");

        Assert.Null(gate.BlockReason("Complex", limitEnabled: false));
        Assert.Null(gate.BlockReason("Moderate", limitEnabled: false));
    }

    [Fact]
    public void ComplexTasks_AreAlwaysHeldBack_AndSimplerOnesNever()
    {
        var gate = Gate();
        for (int i = 0; i < 6; i++) gate.RecordApplied(new object(), "Moderate");

        Assert.Contains("Complex", gate.BlockReason("Complex", limitEnabled: true));
        Assert.Null(gate.BlockReason("High", limitEnabled: true));
        Assert.Null(gate.BlockReason("Low", limitEnabled: true));
    }

    [Fact]
    public void ModerateTasks_PauseAfterFiveAppliedWithinHalfAnHour_AndResumeWhenTheOldestAges()
    {
        var gate = Gate();
        var first = new object();
        gate.RecordApplied(first, "Moderate");
        gate.RecordApplied(first, "Moderate");
        gate.RecordApplied(new object(), "Low");
        for (int i = 0; i < 3; i++)
        {
            _now = _now.AddMinutes(5);
            gate.RecordApplied(new object(), "Moderate");
        }

        Assert.Null(gate.BlockReason("Moderate", limitEnabled: true));

        _now = _now.AddMinutes(5);
        gate.RecordApplied(new object(), "Moderate");

        Assert.NotNull(gate.BlockReason("Moderate", limitEnabled: true));
        Assert.Equal(new DateTime(2026, 11, 10, 12, 30, 0, DateTimeKind.Utc), gate.ReopensUtc);

        _now = new DateTime(2026, 11, 10, 12, 30, 0, DateTimeKind.Utc);
        Assert.Null(gate.BlockReason("Moderate", limitEnabled: true));
        Assert.Null(gate.ReopensUtc);
    }
}
