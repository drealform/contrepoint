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

    private const string Goal = "Add slugs.\n```cs\nSlugify(\"a b\", 3) == \"a-b\"\n```\nKeep it pure.";

    [Fact]
    public void Every_task_gets_the_goal_word_for_word_after_its_scope_line_and_before_the_challenges()
    {
        string prompt = PlanTaskPrompt.Compose("Add the TextSlug helper.", Challenges, hasLaterTasks: true, goal: Goal).ReplaceLineEndings("\n");

        int scope = prompt.IndexOf(PlanTaskPrompt.ScopeLine, StringComparison.Ordinal);
        int goal = prompt.IndexOf(PlanTaskPrompt.GoalStart, StringComparison.Ordinal);
        int challenges = prompt.IndexOf("PLAN CHALLENGES", StringComparison.Ordinal);
        Assert.True(scope >= 0 && goal > scope && challenges > goal, prompt);
        Assert.Contains("````\n" + Goal + "\n````", prompt); // fenced longer than the goal's own fence
    }

    [Fact]
    public void A_task_without_challenges_or_later_tasks_still_gets_the_goal()
    {
        string prompt = PlanTaskPrompt.Compose("Add TextSlug tests.", null, goal: Goal);

        Assert.StartsWith("Add TextSlug tests.", prompt);
        Assert.Contains(PlanTaskPrompt.GoalStart, prompt);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void The_journal_cut_removes_only_the_goal_and_keeps_line_endings(string newline)
    {
        string composed = PlanTaskPrompt.Compose("Add the TextSlug helper.", Challenges, hasLaterTasks: true, goal: Goal);
        string prompt = composed.ReplaceLineEndings(newline);
        string expected = PlanTaskPrompt.Compose("Add the TextSlug helper.", Challenges, hasLaterTasks: true).ReplaceLineEndings(newline);

        Assert.Equal(expected, PlanTaskPrompt.WithoutGoal(prompt));
        Assert.Equal(expected, PlanTaskPrompt.WithoutGoal(expected)); // nothing to cut: unchanged
    }
}
