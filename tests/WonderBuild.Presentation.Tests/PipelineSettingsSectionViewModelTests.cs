using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.ViewModels.Settings;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public class PipelineSettingsSectionViewModelTests
{
    [Fact]
    public void LimitFileInventoryToScope_IsOnByDefault()
    {
        Assert.True(new PipelineSettingsSectionViewModel().LimitFileInventoryToScope);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LimitFileInventoryToScope_LoadsFromAndSavesToTheSettings(bool value)
    {
        var vm = new PipelineSettingsSectionViewModel();

        vm.LoadFrom(new UserSettings { LimitFileInventoryToScope = value });
        Assert.Equal(value, vm.LimitFileInventoryToScope);

        var target = new UserSettings { LimitFileInventoryToScope = !value };
        vm.SaveTo(target);
        Assert.Equal(value, target.LimitFileInventoryToScope);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StartPlanTasksBeforeApply_IsOnByDefault_LoadsFromSavesToAndResets(bool value)
    {
        var vm = new PipelineSettingsSectionViewModel();
        Assert.True(vm.StartPlanTasksBeforeApply);
        Assert.Contains(vm.PropertyItems, p => p.PropertyName == nameof(PipelineSettingsSectionViewModel.StartPlanTasksBeforeApply));

        vm.LoadFrom(new UserSettings { StartPlanTasksBeforeApply = value });
        Assert.Equal(value, vm.StartPlanTasksBeforeApply);

        var target = new UserSettings { StartPlanTasksBeforeApply = !value };
        vm.SaveTo(target);
        Assert.Equal(value, target.StartPlanTasksBeforeApply);

        vm.ResetToDefaults();
        Assert.True(vm.StartPlanTasksBeforeApply);
    }

    [Fact]
    public void ResetToDefaults_TurnsLimitFileInventoryToScopeBackOn()
    {
        var vm = new PipelineSettingsSectionViewModel();
        vm.LoadFrom(new UserSettings { LimitFileInventoryToScope = false });

        vm.ResetToDefaults();

        Assert.True(vm.LimitFileInventoryToScope);
    }

    [Fact]
    public void PipelineDefaults_MatchExpectedDefaults_AndResetToDefaults()
    {
        var vm = new PipelineSettingsSectionViewModel();

        Assert.False(vm.PassAttachmentsToDiscovery);
        Assert.Equal(MutationSynthesisMode.Batch, vm.SynthesisMode);
        Assert.True(vm.NarrowPhase2Outline);
        Assert.True(vm.LimitDirectApply);

        vm.PassAttachmentsToDiscovery = true;
        vm.SynthesisMode = MutationSynthesisMode.Parallel;
        vm.NarrowPhase2Outline = false;
        vm.LimitDirectApply = false;

        vm.ResetToDefaults();

        Assert.False(vm.PassAttachmentsToDiscovery);
        Assert.Equal(MutationSynthesisMode.Batch, vm.SynthesisMode);
        Assert.True(vm.NarrowPhase2Outline);
        Assert.True(vm.LimitDirectApply);
    }
}
