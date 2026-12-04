using WonderBuild.Core.Audio;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

public class ReadingPillViewModelTests
{
    [Fact]
    public void FollowsTheNarration_AndTogglesPause()
    {
        var narration = new FakeNarrationControl { CanPause = true };
        var vm = new ReadingPillViewModel(narration, new ImmediateUiDispatcher());
        Assert.False(vm.IsReading);

        narration.Set(reading: true, paused: false);
        Assert.True(vm.IsReading);
        Assert.True(vm.CanPause);

        vm.TogglePauseCommand.Execute(null);
        Assert.Equal(1, narration.PauseCalls);
        Assert.True(vm.IsPaused);

        vm.TogglePauseCommand.Execute(null);
        Assert.Equal(1, narration.ResumeCalls);
        Assert.False(vm.IsPaused);

        vm.StopReadingCommand.Execute(null);
        Assert.Equal(1, narration.StopCalls);
        Assert.False(vm.IsReading);
    }

    [Fact]
    public void VoiceThatCannotPause_IgnoresTogglePause()
    {
        var narration = new FakeNarrationControl { CanPause = false };
        var vm = new ReadingPillViewModel(narration, new ImmediateUiDispatcher());
        narration.Set(reading: true, paused: false);

        vm.TogglePauseCommand.Execute(null);

        Assert.Equal(0, narration.PauseCalls);
    }

    [Fact]
    public void CollapseChoice_SurvivesTheNextReading()
    {
        var narration = new FakeNarrationControl();
        var vm = new ReadingPillViewModel(narration, new ImmediateUiDispatcher());
        Assert.True(vm.IsExpanded);

        vm.ToggleExpandedCommand.Execute(null);
        narration.Set(reading: true, paused: false);
        narration.Set(reading: false, paused: false);
        narration.Set(reading: true, paused: false);

        Assert.False(vm.IsExpanded);
    }

    private sealed class FakeNarrationControl : INarrationControl
    {
        public bool IsReading { get; private set; }
        public bool IsPaused { get; private set; }
        public bool CanPause { get; set; }
        public int PauseCalls { get; private set; }
        public int ResumeCalls { get; private set; }
        public int StopCalls { get; private set; }
        public event Action? StateChanged;

        public void Set(bool reading, bool paused)
        {
            IsReading = reading;
            IsPaused = paused;
            StateChanged?.Invoke();
        }

        public void Pause() { PauseCalls++; Set(IsReading, true); }
        public void Resume() { ResumeCalls++; Set(IsReading, false); }
        public void Stop() { StopCalls++; Set(false, false); }
    }
}
