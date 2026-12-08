using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.History;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.ViewModels;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

/// <summary>The prompt bar's working spinner also turns while a change set's code is generated again (Retry, Load All).</summary>
public sealed class SynthesisSpinnerTests
{
    private sealed class BusySynthesis : IMutationBranchSynthesisService
    {
        private bool _isBusy;
        public bool IsBusy => _isBusy;
        public event Action? BusyChanged;

        public void Set(bool busy)
        {
            _isBusy = busy;
            BusyChanged?.Invoke();
        }
    }

    [Fact]
    public void Generating_a_change_sets_code_again_shows_the_working_spinner_with_the_Coding_phase()
    {
        var synthesis = new BusySynthesis();
        var vm = PresentationHost.Create(replace: s => s.AddSingleton<IMutationBranchSynthesisService>(synthesis))
            .GetRequiredService<PromptExecutionViewModel>();
        var announced = new List<string?>();
        vm.PropertyChanged += (_, e) => announced.Add(e.PropertyName);
        Assert.False(vm.IsWorking);
        Assert.Equal(string.Empty, vm.ActivePhaseLabel);

        synthesis.Set(true);

        Assert.True(vm.IsWorking);
        Assert.False(vm.IsGenerating); // no prompt run: the prompt bar stays usable
        Assert.Equal(PromptPhaseLabels.Coding, vm.ActivePhaseLabel);
        Assert.Contains(nameof(PromptExecutionViewModel.IsWorking), announced);
        Assert.Contains(nameof(PromptExecutionViewModel.ActivePhaseLabel), announced);

        synthesis.Set(false);

        Assert.False(vm.IsWorking);
        Assert.Equal(string.Empty, vm.ActivePhaseLabel);
    }

    [Fact]
    public void A_task_on_the_timeline_that_cannot_be_opened_says_why_in_the_status_bar()
    {
        var synthesis = new BusySynthesis();
        var services = PresentationHost.Create(replace: s => s.AddSingleton<IMutationBranchSynthesisService>(synthesis));
        var main = services.GetRequiredService<MainWindowViewModel>();
        var tab = new TaskTabViewModel(new TaskHeaderRecord(Guid.NewGuid(), Guid.NewGuid(), 1, "Task 1", null, DateTime.UtcNow, null, TaskRunStatus.Completed, TaskMutationSummary.Empty));
        synthesis.Set(true);

        main.History.SelectTaskTabCommand.Execute(tab); // refused before anything is awaited

        Assert.Equal("Cannot switch task: Code synthesis is running for an alternative or retry.", main.Status);
    }
}
