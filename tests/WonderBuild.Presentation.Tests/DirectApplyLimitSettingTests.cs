using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.Staging.Abstractions;
using WonderBuild.Presentation.Staging.Coordination;
using WonderBuild.Presentation.Staging.Services;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Tests;

/// <summary>Turning Limit Direct Apply off lifts the hold on every live task's changes, not only the shown task's.</summary>
public sealed class DirectApplyLimitSettingTests
{
    private sealed class Settings : IUserSettingsSource
    {
        public UserSettings Current { get; set; } = new();
        public event Action<UserSettings>? SettingsChanged;
        public void Change(UserSettings next)
        {
            Current = next;
            SettingsChanged?.Invoke(next);
        }
    }

    private static ChangeSet Moderate(string id) => new("Moderate", "notes", false, "", Array.Empty<PlanChallenge>(), Array.Empty<PlanAlternative>(),
        new[] { new MutationTarget(id, "src/A.cs", "a", "Run", MutationAction.ReplaceBlock, "void Run()") });

    [Fact]
    public void Turning_the_limit_off_lifts_the_hold_in_a_session_that_is_not_shown()
    {
        var sp = PresentationHost.Create();
        var settings = new Settings();
        var sessions = new StagingSessions(new TaskStagingSessionFactory(new FakeMutationStagingDispatcher()));
        var coord = new StagingAreaCoordinatorViewModel(
            sp.GetRequiredService<IUiDispatcher>(),
            sessions,
            sp.GetRequiredService<IStagingGraphBuilder>(),
            sp.GetRequiredService<IStagingBranchSynthesisService>(),
            sp.GetRequiredService<IAgentProfileProvider>(),
            sp.GetRequiredService<IClipboardService>(),
            sp.GetRequiredService<ICodeHighlightingService>(),
            settings);
        try
        {
            var shown = sessions.Selected;
            var other = sessions.Create();
            var shownChange = new MutationVertex { Id = "m1", ChallengeLevel = "high" };
            var otherChange = new MutationVertex { Id = "m2", ChallengeLevel = "high" };
            shown.ChangeSet = Moderate("m1");
            other.ChangeSet = Moderate("m2");
            shown.Queue.SetActiveQueue(new[] { shownChange });
            other.Queue.SetActiveQueue(new[] { otherChange });
            settings.Change(settings.Current); // decorates both, limit on
            Assert.True(shownChange.RequiresHoldToApply);
            Assert.True(otherChange.RequiresHoldToApply);
            Assert.NotSame(other, sessions.Selected);

            var off = new UserSettings { LimitDirectApply = false };
            settings.Change(off);

            Assert.False(shownChange.RequiresHoldToApply);
            Assert.False(otherChange.RequiresHoldToApply);
        }
        finally
        {
            coord.Unbind();
        }
    }
}
