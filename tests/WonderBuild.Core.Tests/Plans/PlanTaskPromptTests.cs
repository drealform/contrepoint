using WonderBuild.Core.History;
using WonderBuild.Core.Plans;

namespace WonderBuild.Core.Tests.Plans;

public sealed class PlanTaskPromptTests
{
    private static readonly PlanRootChallenge[] Challenges = { new("Risk", "Keep it thread-safe.", "Major", PassToTasks: true) };

    [Fact]
    public void A_task_with_later_tasks_is_told_to_keep_to_its_step_before_the_challenges()
    {
        string prompt = PlanTaskPrompt.Compose("Add the TextSlug helper.", Challenges, hasLaterTasks: true);

        Assert.StartsWith("Add the TextSlug helper.\n\n" + PlanTaskPrompt.ScopeLine + "\n\nPLAN CHALLENGES", prompt.ReplaceLineEndings("\n"));
        Assert.Equal("Add the TextSlug helper.\n\n" + PlanTaskPrompt.ScopeLine,
            PlanTaskPrompt.Compose("Add the TextSlug helper.", null, hasLaterTasks: true).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void The_last_task_gets_no_scope_line_and_a_prompt_with_nothing_to_add_stays_as_written()
    {
        Assert.DoesNotContain(PlanTaskPrompt.ScopeLine, PlanTaskPrompt.Compose("Add TextSlug tests.", Challenges));
        Assert.Equal("Add TextSlug tests.", PlanTaskPrompt.Compose("Add TextSlug tests.", null));
    }
}
