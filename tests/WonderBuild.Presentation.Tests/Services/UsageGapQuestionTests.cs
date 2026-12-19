using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Services;

namespace WonderBuild.Presentation.Tests.Services;

/// <summary>The question a task asks when the editor could not look up the usages it needs.</summary>
public sealed class UsageGapQuestionTests
{
    private static readonly UsageGap Gap = new(
        new[] { "BillingService.Charge" },
        "the editor has not loaded 7 of 24 C# projects",
        Enumerable.Range(1, 7).Select(i => $"tests/P{i}/P{i}.csproj").ToList());

    [Theory]
    [InlineData(0, UsageGapChoice.Retry)]
    [InlineData(1, UsageGapChoice.ContinueWithout)]
    [InlineData(2, UsageGapChoice.Cancel)]
    public async Task EachButton_MapsToItsChoice_AndClosingTheDialogCancels(int button, UsageGapChoice expected)
    {
        var dialog = new ChoosingConfirmation(button);
        var pipeline = PresentationHost.Create(services => services.AddSingleton<IUserConfirmationService>(dialog))
            .GetRequiredService<PromptPipelineCoordinator>();

        var choice = await pipeline.ResolveUsageGapAsync(Gap, CancellationToken.None);

        Assert.Equal(expected, choice);
        Assert.Equal(PromptPipelineCoordinator.UsagesUnavailableTitle, dialog.Title);
        Assert.Equal(new[] { "Retry", "Run without usages", "Cancel" }, dialog.Choices); // the last is what closing picks
    }

    [Fact]
    public void TheQuestion_NamesTheSymbols_TheReason_AndAtMostFiveProjects()
    {
        string message = PromptPipelineCoordinator.UsageGapMessage(Gap);

        Assert.Contains("BillingService.Charge", message);
        Assert.Contains("the editor has not loaded 7 of 24 C# projects", message);
        Assert.Contains("Not loaded: P1, P2, P3, P4, P5 and 2 more.", message);
        Assert.Contains(".NET SDK", message);
    }

    [Fact]
    public void TheQuestion_GivesTheFixForVsCodeAndForVisualStudio()
    {
        string message = PromptPipelineCoordinator.UsageGapMessage(Gap);

        Assert.Contains("C# Doctor", message);
        Assert.Contains("Solution Explorer", message);
    }

    private static readonly string Root = Path.Combine(Path.GetTempPath(), "usage-gap-ws");
    private static readonly string[] Missing = { "App.Android/App.Android.csproj", "App/App.csproj" };

    [Fact]
    public async Task DontAskAgain_IsRemembered_WithTheProjectsMissingThen_AndOnlyWithRunWithoutUsages()
    {
        var prefs = new UsageGapPreferences(new MemoryExclusionRepo());

        Assert.False(await prefs.IsSkippedAsync(Root, Missing, CancellationToken.None));
        await prefs.SkipAsync(Root, Missing, CancellationToken.None);

        Assert.True(await prefs.IsSkippedAsync(Root, Missing, CancellationToken.None));
        Assert.True(await prefs.IsSkippedAsync(Root, new[] { "App\\App.csproj" }, CancellationToken.None)); // fewer missing now
        Assert.False(await prefs.IsSkippedAsync(Root, new[] { "App/App.csproj", "Core/Core.csproj" }, CancellationToken.None)); // a new one
        Assert.False(await prefs.IsSkippedAsync(Path.Combine(Root, "other"), Missing, CancellationToken.None)); // another workspace
        Assert.False(await prefs.IsSkippedAsync(Root, Array.Empty<string>(), CancellationToken.None)); // no project named: asked
    }

    [Theory]
    [InlineData(0, false)] // Retry with the box ticked: asked again next time
    [InlineData(2, false)] // Cancel with the box ticked: asked again next time
    [InlineData(1, true)]  // Run without usages with the box ticked: remembered
    public async Task TheTickedBox_IsRememberedOnlyWithRunWithoutUsages(int button, bool remembered)
    {
        var repo = new MemoryExclusionRepo();
        var dialog = new ChoosingConfirmation(button, check: true);
        // replace: after the app's own registrations, which would win otherwise.
        var sp = PresentationHost.Create(replace: services =>
        {
            services.AddSingleton<IUserConfirmationService>(dialog);
            services.AddSingleton(new UsageGapPreferences(repo));
        });
        var sync = Assert.IsType<PeripheralSyncCoordinator>(sp.GetRequiredService<IPeripheralSyncCoordinator>());
        sync.WorkspaceRootPath = Root;
        var pipeline = sp.GetRequiredService<PromptPipelineCoordinator>();
        var gap = Gap with { UnloadedProjects = Missing };

        await pipeline.ResolveUsageGapAsync(gap, CancellationToken.None);
        Assert.Equal(1, dialog.Asked);
        Assert.Equal(PromptPipelineCoordinator.UsageGapDontAskLabel, dialog.CheckLabel);

        var second = await pipeline.ResolveUsageGapAsync(gap, CancellationToken.None);
        Assert.Equal(remembered ? 1 : 2, dialog.Asked);
        if (remembered) Assert.Equal(UsageGapChoice.ContinueWithout, second);
    }

    [Fact]
    public async Task Without_workspace_records_nothing_is_remembered_and_the_question_is_always_asked()
    {
        var prefs = new UsageGapPreferences(null);

        await prefs.SkipAsync(Root, Missing, CancellationToken.None);

        Assert.False(prefs.CanRemember);
        Assert.False(await prefs.IsSkippedAsync(Root, Missing, CancellationToken.None));
    }

    private sealed class MemoryExclusionRepo : WonderBuild.Core.History.IWorkspaceExclusionRepository
    {
        private readonly Dictionary<string, WonderBuild.Core.Models.WorkspaceExclusionRecord> _records = new(StringComparer.OrdinalIgnoreCase);

        public Task<WonderBuild.Core.Models.WorkspaceExclusionRecord> GetExclusionsAsync(string workspaceKey, string? workspaceRoot = null, CancellationToken ct = default) =>
            Task.FromResult(_records.TryGetValue(workspaceKey, out var r) ? r : new WonderBuild.Core.Models.WorkspaceExclusionRecord { Id = workspaceKey, WorkspaceRoot = workspaceRoot });

        public Task SaveExclusionsAsync(WonderBuild.Core.Models.WorkspaceExclusionRecord record, CancellationToken ct = default)
        {
            _records[record.Id] = record;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<WonderBuild.Core.Models.WorkspaceExclusionRecord>> ListWorkspaceExclusionsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<WonderBuild.Core.Models.WorkspaceExclusionRecord>>(_records.Values.ToList());
    }

    private sealed class ChoosingConfirmation : IUserConfirmationService
    {
        private readonly int _button;
        private readonly bool _check;

        public ChoosingConfirmation(int button, bool check = false)
        {
            _button = button;
            _check = check;
        }

        public string? Title { get; private set; }
        public IReadOnlyList<string>? Choices { get; private set; }
        public string? CheckLabel { get; private set; }
        public int Asked { get; private set; }

        public Task<(int Choice, bool Checked)> ChooseWithCheckAsync(string title, string message, IReadOnlyList<string> choices, string checkLabel, CancellationToken ct = default)
        {
            Asked++;
            Title = title;
            Choices = choices;
            CheckLabel = checkLabel;
            return Task.FromResult((_button, _check));
        }

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) => Task.FromResult(true);

        public Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> choices, CancellationToken ct = default)
        {
            Title = title;
            Choices = choices;
            return Task.FromResult(_button);
        }
    }
}
