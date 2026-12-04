using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

public sealed class SessionInteractionGateTests
{
    private sealed class GateTestHarness
    {
        public IServiceProvider ServiceProvider { get; }
        public PromptExecutionViewModel PromptExecution { get; }
        public IMutationBranchSynthesisService BranchSynthesis { get; }
        public InspectionFocusModalViewModel FocusModal { get; }
        public StagingAreaCoordinatorViewModel Coordinator { get; }
        public SessionInteractionGate Gate { get; }

        public GateTestHarness()
        {
            ServiceProvider = PresentationHost.Create();
            PromptExecution = ServiceProvider.GetRequiredService<PromptExecutionViewModel>();
            BranchSynthesis = ServiceProvider.GetRequiredService<IMutationBranchSynthesisService>();
            FocusModal = ServiceProvider.GetRequiredService<InspectionFocusModalViewModel>();
            Coordinator = ServiceProvider.GetRequiredService<StagingAreaCoordinatorViewModel>();
            Gate = (SessionInteractionGate)ServiceProvider.GetRequiredService<ISessionInteractionGate>();
        }
    }

    [Fact]
    public void DefaultState_AllowsAllOperations()
    {
        var h = new GateTestHarness();

        Assert.True(h.Gate.CanSwitchSession);
        Assert.True(h.Gate.CanSwitchTask);
        Assert.True(h.Gate.CanCreateSession);
        Assert.True(h.Gate.CanDeleteSession);
        Assert.Null(h.Gate.LockReason);
    }

    [Fact]
    public void SetExecutingSwitch_BlocksAndFiresGateStateChanged()
    {
        var h = new GateTestHarness();
        int eventCount = 0;
        h.Gate.GateStateChanged += () => eventCount++;

        h.Gate.SetExecutingSwitch(true);

        Assert.Equal(1, eventCount);
        Assert.False(h.Gate.CanSwitchSession);
        Assert.False(string.IsNullOrEmpty(h.Gate.LockReason));

        h.Gate.SetExecutingSwitch(false);

        Assert.Equal(2, eventCount);
        Assert.True(h.Gate.CanSwitchSession);
        Assert.Null(h.Gate.LockReason);
    }

    public enum Subsystem
    {
        PromptGeneration,
        InspectionFocusModal,
        ArmedMutation
    }

    // Generation and the focus modal each raise exactly one GateStateChanged per property change (lock, unlock).
    // The armed-mutation path also raises it through queue registration, so only "at least lock and unlock" is pinned.
    [Theory]
    [InlineData(Subsystem.PromptGeneration, 2)]
    [InlineData(Subsystem.InspectionFocusModal, 2)]
    [InlineData(Subsystem.ArmedMutation, 1)]
    public void SubsystemInFlight_LocksSessionInteractionGate_AndRaisesGateStateChanged(Subsystem subsystem, int minEvents)
    {
        var h = new GateTestHarness();
        int eventCount = 0;
        h.Gate.GateStateChanged += () => eventCount++;
        var vertex = new MutationVertex { Id = "m1", TargetSymbol = "Foo", ReplacementCode = "int x = 1;" };

        switch (subsystem)
        {
            case Subsystem.PromptGeneration:
                h.PromptExecution.PipelineCoordinator.IsGenerating = true;
                break;
            case Subsystem.InspectionFocusModal:
                h.FocusModal.IsFocusModeActive = true;
                break;
            case Subsystem.ArmedMutation:
                h.Coordinator.QueueStore.Register(new[] { vertex });
                h.Coordinator.QueueStore.SetActiveQueue(new[] { vertex });
                vertex.State = MutationState.Active;
                h.Coordinator.UpdateMutationState("m1", MutationState.Active);
                break;
        }

        Assert.False(h.Gate.CanSwitchSession);
        Assert.False(string.IsNullOrEmpty(h.Gate.LockReason));

        switch (subsystem)
        {
            case Subsystem.PromptGeneration:
                h.PromptExecution.PipelineCoordinator.IsGenerating = false;
                break;
            case Subsystem.InspectionFocusModal:
                h.FocusModal.IsFocusModeActive = false;
                break;
            case Subsystem.ArmedMutation:
                vertex.State = MutationState.Applied;
                h.Coordinator.UpdateMutationState("m1", MutationState.Applied);
                break;
        }

        Assert.True(h.Gate.CanSwitchSession);
        Assert.True(eventCount >= minEvents, $"expected at least {minEvents} GateStateChanged events, saw {eventCount}");
    }

    [Fact]
    public void Dispose_UnsubscribesFromAllEvents()
    {
        var h = new GateTestHarness();
        int eventCount = 0;
        h.Gate.GateStateChanged += () => eventCount++;

        h.Gate.Dispose();

        h.PromptExecution.PipelineCoordinator.IsGenerating = true;
        h.FocusModal.IsFocusModeActive = true;

        Assert.Equal(0, eventCount);
    }
}
