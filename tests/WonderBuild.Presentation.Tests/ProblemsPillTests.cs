using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

public class ProblemsPromptBlockTests
{
    [Fact]
    public void Format_ListsErrors_WithCodeWhenPresent()
    {
        string block = ProblemsPromptBlock.Format([
            new WorkspaceProblem("src/A.cs", 3, 9, false, "CS0103", "The name 'x' does not exist"),
            new WorkspaceProblem("web/b.ts", 7, 1, false, null, "Cannot find module")
        ]);

        Assert.Equal("Fix these errors:\n- src/A.cs:3:9 CS0103: The name 'x' does not exist\n- web/b.ts:7:1 Cannot find module", block);
    }

    [Fact]
    public void Format_WithWarnings_PutsErrorsAndWarningsInTheirOwnSections()
    {
        string block = ProblemsPromptBlock.Format([
            new WorkspaceProblem("a.cs", 4, 2, false, "CS1061", "no TargetNodes"),
            new WorkspaceProblem("a.cs", 1, 5, true, "CS0168", "unused")
        ]);

        Assert.Equal("Fix these errors and warnings:\nErrors (1):\n- a.cs:4:2 CS1061: no TargetNodes\nWarnings (1):\n- a.cs:1:5 CS0168: unused", block);
    }

    [Fact]
    public void Format_WarningsOnly_HasOnlyAWarningsSection()
    {
        string block = ProblemsPromptBlock.Format([new WorkspaceProblem("a.cs", 1, 5, true, "CS0168", "unused")]);

        Assert.Equal("Fix these warnings:\nWarnings (1):\n- a.cs:1:5 CS0168: unused", block);
    }

    [Theory]
    [InlineData("", "BLOCK")]
    [InlineData("  \r\n", "BLOCK")]
    [InlineData("Refactor X", "Refactor X\n\nBLOCK")]
    [InlineData("Refactor X\r\n\r\n", "Refactor X\n\nBLOCK")]
    public void AppendTo_KeepsTheExistingPrompt(string prompt, string expected)
    {
        Assert.Equal(expected, ProblemsPromptBlock.AppendTo(prompt, "BLOCK"));
    }

    [Theory]
    [InlineData("Fix it\n\nOLD\nLINE", "Fix it\n\nNEW")]
    [InlineData("Fix it\r\n\r\nOLD\r\nLINE\r\nthen test", "Fix it\r\n\r\nNEW\r\nthen test")]
    [InlineData("Fix it\n\nOLD\nLINE edited", "Fix it\n\nOLD\nLINE edited\n\nNEW")]
    [InlineData("OLD\nLINE\n\nOLD\nLINE", "OLD\nLINE\n\nOLD\nLINE\n\nNEW")]
    [InlineData("Fix it", "Fix it\n\nNEW")]
    public void ReplaceOrAppend_ReplacesOnlyAnUntouchedSinglePreviousBlock(string prompt, string expected)
    {
        Assert.Equal(expected, ProblemsPromptBlock.ReplaceOrAppend(prompt, "OLD\nLINE", "NEW"));
    }

    private const string Block = "Fix these errors and warnings:\nErrors (1):\n- a.cs:4:2 CS1061: no TargetNodes\nWarnings (1):\n- a.cs:1:5 CS0168: unused";

    [Theory]
    [InlineData(Block, true)]
    [InlineData("Fix this:\r\n\r\nFix these errors and warnings:\r\nErrors (1):\r\n- a.cs:4:2 CS1061: no TargetNodes\r\nWarnings (1):\r\n- a.cs:1:5 CS0168: unused", true)]
    [InlineData("Only this one:\n- a.cs:1:5 CS0168: unused\nand also rename Foo", true)]
    [InlineData("Fix these errors and warnings:\nErrors (1):\nWarnings (1):", false)]
    [InlineData("- a.cs:4:2 CS1061: no TargetNodes, but differently", false)]
    [InlineData("Refactor X", false)]
    public void ContainsAnyProblemLine_TrueWhileOneProblemLineStandsUnchanged(string prompt, bool expected)
    {
        Assert.Equal(expected, ProblemsPromptBlock.ContainsAnyProblemLine(prompt, Block));
    }

    [Fact]
    public void ContainsAnyProblemLine_FalseWithoutABlock()
    {
        Assert.False(ProblemsPromptBlock.ContainsAnyProblemLine(Block, null));
    }
}

public class ProblemsPillViewModelTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PlaysAnErrorCueOnlyWhenThePillAppearsWithErrors(bool useSounds)
    {
        var settings = TestSettings.NewManager();
        settings.Current.UseSounds = useSounds;
        {
            var sounds = new RecordingCueSounds();
            var (vm, source, _, _) = Create(cueSounds: sounds, settings: settings);
            using (vm)
            {
                vm.IncludeWarnings = true;
                source.Push(0, 3);
                source.Push(1, 3);
                Assert.Empty(sounds.Cues);

                source.Push(0, 0);
                source.Push(1, 0);
                source.Push(3, 0);
                Assert.Equal(useSounds ? [CueSound.ErrorsPillAppeared] : Array.Empty<CueSound>(), sounds.Cues);

                source.Push(0, 0);
                source.Push(2, 0);
                Assert.Equal(useSounds ? [CueSound.ErrorsPillAppeared, CueSound.ErrorsPillAppeared] : Array.Empty<CueSound>(), sounds.Cues);
            }
        }
    }

    [Fact]
    public void ShowsOnlyWithErrors_OrWithWarningsWhenWarnsIsTicked()
    {
        var (vm, source, _, _) = Create();
        Assert.False(vm.IsVisible);

        source.Push(0, 4);
        Assert.False(vm.IsVisible);
        Assert.Contains("4 warnings hidden", vm.ToolTipText);

        vm.IncludeWarnings = true;
        Assert.True(vm.IsVisible);

        vm.IncludeWarnings = false;
        source.Push(2, 4);
        Assert.True(vm.IsVisible);
        Assert.StartsWith("Append 2 errors", vm.ToolTipText);
        Assert.Contains("Ctrl+Shift+E", vm.ToolTipText);
    }

    [Fact]
    public async Task Copy_AppendsBelowThePrompt_AndAsksForWarningsOnlyWhenTicked()
    {
        var (vm, source, prompt, _) = Create();
        source.Problems = [new WorkspaceProblem("a.cs", 1, 1, false, "E1", "boom")];
        source.Push(1, 0);
        prompt.UserPrompt = "Fix the build";

        await ((AsyncRelayCommand)vm.CopyToPromptCommand).ExecuteAsync();

        Assert.Equal("Fix the build\n\nFix these errors:\n- a.cs:1:1 E1: boom", prompt.UserPrompt);
        Assert.False(source.LastRequest!.IncludeWarnings);
    }

    [Fact]
    public async Task CopyAgain_ReplacesTheLastCopy_InsteadOfStacking()
    {
        var (vm, source, prompt, _) = Create();
        source.Problems = [new WorkspaceProblem("a.cs", 1, 1, false, "E1", "boom")];
        source.Push(1, 0);
        prompt.UserPrompt = "Fix the build";
        await ((AsyncRelayCommand)vm.CopyToPromptCommand).ExecuteAsync();

        source.Problems = [new WorkspaceProblem("b.cs", 2, 1, false, "E2", "bang")];
        await ((AsyncRelayCommand)vm.CopyToPromptCommand).ExecuteAsync();

        Assert.Equal("Fix the build\n\nFix these errors:\n- b.cs:2:1 E2: bang", prompt.UserPrompt);
    }

    [Fact]
    public async Task Copy_TellsTheRunStartTheLastBlock_SoAnEditedPromptStillListsProblems()
    {
        var tracker = new ProblemsPromptTracker();
        var (vm, source, prompt, _) = Create(tracker);
        Assert.False(tracker.ListsProblems("Fix these errors:\n- a.cs:1:1 E1: boom"));

        source.Problems = [new WorkspaceProblem("a.cs", 1, 1, false, "E1", "boom"), new WorkspaceProblem("b.cs", 2, 1, false, "E2", "bang")];
        source.Push(2, 0);
        await ((AsyncRelayCommand)vm.CopyToPromptCommand).ExecuteAsync();

        Assert.True(tracker.ListsProblems(prompt.UserPrompt));
        Assert.True(tracker.ListsProblems(prompt.UserPrompt.Replace("- b.cs:2:1 E2: bang", "and keep the API")));
        Assert.False(tracker.ListsProblems("Refactor X"));
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(1, 130)]
    [InlineData(2, -1)]
    public async Task Copy_AboveTheThreshold_LetsTheUserPick(int choice, int expectedLines)
    {
        var (vm, source, prompt, confirm) = Create();
        source.Problems = Enumerable.Range(1, 130).Select(i => new WorkspaceProblem("a.cs", i, 1, false, null, "e")).ToList();
        source.Push(130, 0);
        confirm.Choice = choice;

        await ((AsyncRelayCommand)vm.CopyToPromptCommand).ExecuteAsync();

        Assert.Equal(["Copy first 100", "Copy all 130", "Cancel"], confirm.LastChoices);
        if (expectedLines < 0) Assert.Equal(string.Empty, prompt.UserPrompt);
        else Assert.Equal(expectedLines, prompt.UserPrompt.Split('\n').Count(l => l.StartsWith("- ")));
    }

    [Fact]
    public void IndexWarning_ShowsWhileTheEditorHasNotLoadedEveryProject_AndClearsOnACompleteIndexOrADisconnect()
    {
        var (vm, source, _, _) = Create();
        Assert.False(vm.HasIndexWarning);

        source.PushIndex(new LanguageIndexStatusPayload("csharp", 24, ["tests/Core.Tests/Core.Tests.csproj", "src/Core/Core.csproj"]));

        Assert.True(vm.HasIndexWarning);
        Assert.False(vm.IsVisible); // the errors pill keeps its own visibility
        Assert.Equal("C# index: 2/24 not loaded", vm.IndexWarningText);
        Assert.Contains("The editor has not loaded 2 of 24 C# projects:", vm.IndexWarningToolTip);
        Assert.Contains("  tests/Core.Tests/Core.Tests.csproj", vm.IndexWarningToolTip);
        Assert.Contains("a change may miss its callers", vm.IndexWarningToolTip);

        source.PushIndex(new LanguageIndexStatusPayload("csharp", 24, []));
        Assert.False(vm.HasIndexWarning);

        source.PushIndex(new LanguageIndexStatusPayload("csharp", 24, ["src/Core/Core.csproj"]));
        source.PushIndex(null);
        Assert.False(vm.HasIndexWarning);
        Assert.Equal(string.Empty, vm.IndexWarningText);
    }

    [Fact]
    public void IndexWarning_ReadsTheStatusAlreadyReportedWhenCreated()
    {
        var sp = PresentationHost.Create();
        var source = new FakeProblemsSource { LanguageIndex = new LanguageIndexStatusPayload("csharp", 3, ["a/A.csproj"]) };
        var vm = new ProblemsPillViewModel(source, sp.GetRequiredService<PromptExecutionViewModel>(), new ImmediateUiDispatcher(),
            new ChoosingConfirmation(), new ProblemsPromptTracker(), sp.GetRequiredService<UserSettingsManager>());

        Assert.True(vm.HasIndexWarning);
        Assert.Equal("C# index: 1/3 not loaded", vm.IndexWarningText);
        Assert.False(vm.IsIndexWarningMinor);
    }

    [Fact]
    public void IndexWarning_IsANeutralNote_WhenFewerThanATenthOfTheProjectsAreMissing()
    {
        var sp = PresentationHost.Create();
        var source = new FakeProblemsSource();
        var vm = new ProblemsPillViewModel(source, sp.GetRequiredService<PromptExecutionViewModel>(), new ImmediateUiDispatcher(),
            new ChoosingConfirmation(), new ProblemsPromptTracker(), sp.GetRequiredService<UserSettingsManager>());
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        source.PushIndex(new LanguageIndexStatusPayload("csharp", 26, ["tests/Host.Tests/Host.Tests.csproj"]));
        Assert.True(vm.HasIndexWarning);
        Assert.True(vm.IsIndexWarningMinor);
        Assert.Contains(nameof(ProblemsPillViewModel.IsIndexWarningMinor), changed);

        source.PushIndex(new LanguageIndexStatusPayload("csharp", 20, ["a/A.csproj", "b/B.csproj"]));
        Assert.False(vm.IsIndexWarningMinor); // exactly 10%: a warning

        source.PushIndex(new LanguageIndexStatusPayload("csharp", 26, Enumerable.Range(0, 26).Select(i => $"p{i}/P.csproj").ToList()));
        Assert.False(vm.IsIndexWarningMinor);

        source.PushIndex(null);
        Assert.False(vm.IsIndexWarningMinor);
    }

    [Fact]
    public void UsagesOff_ShowsANeutralNote_UntilTheyAreOnAgain()
    {
        var (vm, source, _, _) = Create();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        source.PushUsagesOff(true);
        Assert.True(vm.HasIndexWarning);
        Assert.True(vm.IsIndexWarningMinor);
        Assert.Equal("Usages off: too slow", vm.IndexWarningText);
        Assert.Contains("reconnect the editor", vm.IndexWarningToolTip);
        Assert.Contains(nameof(ProblemsPillViewModel.HasIndexWarning), changed);
        Assert.Contains(nameof(ProblemsPillViewModel.IndexWarningText), changed);

        source.PushUsagesOff(false);
        Assert.False(vm.HasIndexWarning);
    }

    [Fact]
    public async Task Restart_IsOfferedOnlyByAnEditorThatCan_AndRunsOnceAtATime()
    {
        var (vm, source, prompt, _) = Create();
        source.Push(2, 0);
        Assert.False(vm.CanRestartLanguageServer);
        Assert.False(vm.RestartLanguageServerCommand.CanExecute(null));

        source.Push(2, 0, canRestart: true);
        Assert.True(vm.CanRestartLanguageServer);
        Assert.True(vm.RestartLanguageServerCommand.CanExecute(null));

        source.Restart = new TaskCompletionSource<bool>();
        vm.RestartLanguageServerCommand.Execute(null);
        Assert.False(vm.RestartLanguageServerCommand.CanExecute(null));
        vm.RestartLanguageServerCommand.Execute(null);
        source.Restart.SetResult(true);
        for (int i = 0; i < 3000 && !vm.RestartLanguageServerCommand.CanExecute(null); i++) await Task.Delay(10);

        Assert.True(vm.RestartLanguageServerCommand.CanExecute(null));
        Assert.Equal(1, source.Restarts);
        Assert.Equal(string.Empty, prompt.UserPrompt);
    }

    [Fact]
    public void Shortcut_CtrlShiftE_RunsTheCopy_OnlyWhileThePillShows()
    {
        var source = new FakeProblemsSource();
        var sp = PresentationHost.Create(s => s.AddSingleton<IWorkspaceProblemsSource>(source));
        var router = sp.GetRequiredService<IUserIntentRouter>();
        var shortcut = new IntentShortcut(AppKey.E, KeyModifier.Ctrl | KeyModifier.Shift);

        Assert.False(router.TryExecuteShortcut(shortcut));

        source.Problems = [new WorkspaceProblem("a.cs", 1, 1, false, null, "boom")];
        source.Push(1, 0);
        Assert.True(router.TryExecuteShortcut(shortcut));
    }

    private static (ProblemsPillViewModel Vm, FakeProblemsSource Source, PromptExecutionViewModel Prompt, ChoosingConfirmation Confirm) Create(
        ProblemsPromptTracker? tracker = null, ICueSoundPlayer? cueSounds = null, UserSettingsManager? settings = null)
    {
        var sp = PresentationHost.Create();
        var prompt = sp.GetRequiredService<PromptExecutionViewModel>();
        prompt.UserPrompt = string.Empty;
        var source = new FakeProblemsSource();
        var confirm = new ChoosingConfirmation();
        var vm = new ProblemsPillViewModel(source, prompt, new ImmediateUiDispatcher(), confirm, tracker ?? new ProblemsPromptTracker(), settings ?? sp.GetRequiredService<UserSettingsManager>(), cueSounds: cueSounds)
        {
            IncludeWarnings = false
        };
        return (vm, source, prompt, confirm);
    }

    private sealed class RecordingCueSounds : ICueSoundPlayer
    {
        public List<CueSound> Cues { get; } = [];

        public void Play(CueSound cue) => Cues.Add(cue);

        public Task PlayAsync(CueSound cue, CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromCanceled(cancellationToken);
            }

            Play(cue);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeProblemsSource : IWorkspaceProblemsSource
    {
        public IReadOnlyList<WorkspaceProblem> Problems { get; set; } = [];
        public ProblemsRequest? LastRequest { get; private set; }
        public bool IsConnected => true;
        public event Action<ProblemsSummaryPayload>? ProblemsSummaryChanged;

        public void Push(int errors, int warnings, bool canRestart = false) =>
            ProblemsSummaryChanged?.Invoke(new ProblemsSummaryPayload(errors, warnings, canRestart));

        public TaskCompletionSource<bool> Restart { get; set; } = new();
        public int Restarts { get; private set; }

        public Task<bool> RestartLanguageServerAsync(CancellationToken ct = default)
        {
            Restarts++;
            return Restart.Task;
        }

        public LanguageIndexStatusPayload? LanguageIndex { get; set; }
        public event Action<LanguageIndexStatusPayload?>? LanguageIndexChanged;

        public void PushIndex(LanguageIndexStatusPayload? status)
        {
            LanguageIndex = status;
            LanguageIndexChanged?.Invoke(status);
        }

        public bool UsagesOff { get; private set; }
        public event Action<bool>? UsagesOffChanged;

        public void PushUsagesOff(bool off)
        {
            UsagesOff = off;
            UsagesOffChanged?.Invoke(off);
        }

        public Task<ProblemsPayload> GetProblemsAsync(ProblemsRequest request, CancellationToken ct = default)
        {
            LastRequest = request;
            return Task.FromResult(new ProblemsPayload(Problems));
        }
    }

    private sealed class ChoosingConfirmation : IUserConfirmationService
    {
        public int Choice { get; set; }
        public IReadOnlyList<string>? LastChoices { get; private set; }

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) => Task.FromResult(true);

        public Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> choices, CancellationToken ct = default)
        {
            LastChoices = choices;
            return Task.FromResult(Choice);
        }
    }
}
