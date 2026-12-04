using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.ViewModels;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

public sealed class HydrationFilesPresentationTests
{
    private static IServiceProvider CreateServiceProvider() => PresentationHost.Create();

    private static readonly List<string> TwoFiles = new() { @"C:\Dev\Project\A.cs", @"C:\Dev\Project\B.cs" };

    [Fact]
    public void HydrationFilesViewModel_WithNoFiles_ReportsEmpty()
    {
        var vm = new HydrationFilesViewModel(Array.Empty<string>(), new DummyClipboardService());

        Assert.Equal(0, vm.FileCount);
        Assert.False(vm.HasFiles);
    }

    [Fact]
    public void HydrationFilesViewModel_WithFiles_ExposesCountFilesAndSubtitle()
    {
        var vm = new HydrationFilesViewModel(TwoFiles, new DummyClipboardService());

        Assert.Equal(2, vm.FileCount);
        Assert.True(vm.HasFiles);
        Assert.StartsWith("2 ", vm.HeaderSubtitle);
        Assert.Equal(TwoFiles, vm.Files);
    }

    [Fact]
    public async Task HydrationFilesViewModel_CopyAll_CopiesPathsJoinedByNewLine()
    {
        var clipboard = new DummyClipboardService();
        var vm = new HydrationFilesViewModel(TwoFiles, clipboard);

        await vm.CopyAllAsync();

        Assert.Equal(string.Join(Environment.NewLine, TwoFiles), clipboard.LastCopiedText);
    }

    [Fact]
    public async Task HydrationFilesViewModel_CopyFile_CopiesOnlyThatPath()
    {
        var clipboard = new DummyClipboardService();
        var vm = new HydrationFilesViewModel(TwoFiles, clipboard);

        await vm.CopyFileAsync(TwoFiles[0]);

        Assert.Equal(TwoFiles[0], clipboard.LastCopiedText);
    }

    [Fact]
    public void HydrationFilesViewModel_Close_RaisesRequestClose()
    {
        var vm = new HydrationFilesViewModel(TwoFiles, new DummyClipboardService());
        bool closeRequested = false;
        vm.RequestClose += () => closeRequested = true;

        vm.Close();

        Assert.True(closeRequested);
    }

    [Fact]
    public void PromptExecutionViewModel_HydrationFiles_UpdatesAndResets()
    {
        var sp = CreateServiceProvider();
        var vm = sp.GetRequiredService<PromptExecutionViewModel>();

        Assert.False(vm.HasHydrationFiles);
        Assert.Empty(vm.HydrationFiles);
        Assert.DoesNotContain("(", vm.HydrationFilesButtonText);

        // Simulate Phase 0 progress arrival through the pipeline coordinator
        var coordinator = vm.PipelineCoordinator;
        var context = coordinator.BeginExecution("Discovery run", null, AttachmentPhases.Default);
        Assert.NotNull(context);

        var files = new List<string> { "Service.cs", "Controller.cs" };
        var progress = new PromptExecutionProgress(string.Empty, HydrationFiles: files);

        coordinator.ApplyProgress(progress, context);

        Assert.True(vm.HasHydrationFiles);
        Assert.Equal(files, vm.HydrationFiles);
        Assert.EndsWith("(2)", vm.HydrationFilesButtonText);

        // Simulate next run resetting hydration state
        coordinator.BeginExecution("Next run", null, AttachmentPhases.Default);

        Assert.False(vm.HasHydrationFiles);
        Assert.Empty(vm.HydrationFiles);
        Assert.DoesNotContain("(", vm.HydrationFilesButtonText);
    }

    [Fact]
    public async Task MainWindowViewModel_ShowsTheCompactJournalResultInThePromptStatus()
    {
        var sp = CreateServiceProvider();
        var mainVm = sp.GetRequiredService<MainWindowViewModel>();
        var journal = mainVm.Composition.Journal!;

        await journal.CompactJournalAsync();

        Assert.NotEqual(string.Empty, journal.StatusText);
        Assert.Equal(journal.StatusText, mainVm.Status);
    }

    [Fact]
    public void MainWindowViewModel_ShowHydrationFilesCommand_DelegatesToDialogService()
    {
        var sp = CreateServiceProvider();
        var mainVm = sp.GetRequiredService<MainWindowViewModel>();
        var dialogService = (DummyHydrationFilesDialogService)sp.GetRequiredService<IHydrationFilesDialogService>();

        Assert.False(mainVm.CanShowHydrationFiles);

        var files = new List<string> { "App.xaml.cs" };
        var coordinator = mainVm.PromptExecution.PipelineCoordinator;
        coordinator.ApplyProgress(new PromptExecutionProgress(string.Empty, HydrationFiles: files),
            coordinator.BeginExecution("Discovery run", null, AttachmentPhases.Default));

        Assert.True(mainVm.CanShowHydrationFiles);
        Assert.True(mainVm.ShowHydrationFilesCommand.CanExecute(null));
        mainVm.ShowHydrationFilesCommand.Execute(null);

        Assert.Equal(1, dialogService.CallCount);
        Assert.Equal(files, dialogService.LastShownFiles);
    }
}
