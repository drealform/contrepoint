using System;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

/// <summary>The "Usage limits" row at the bottom of the Context window tooltip.</summary>
public sealed class TokenBudgetProviderUsageTests
{
    [Fact]
    public void The_row_is_hidden_until_a_provider_reports_limits()
    {
        var budget = new TokenBudgetViewModel();

        Assert.False(budget.HasProviderUsage);
        Assert.Empty(budget.ProviderUsageDisplay);
    }

    [Fact]
    public void Reported_windows_are_listed_in_the_order_given()
    {
        var budget = new TokenBudgetViewModel();

        budget.UpdateProviderUsage(Limits(("5h", 0), ("weekly", 5.03)));

        Assert.True(budget.HasProviderUsage);
        Assert.Equal("5h 0% · weekly 5%", budget.ProviderUsageDisplay);
        Assert.Equal("#F1F5F9", budget.ProviderUsageColor);
    }

    [Theory]
    [InlineData(74.9, "#F1F5F9")]
    [InlineData(75, "#E5C07B")]
    [InlineData(90, "#F14C4C")]
    public void The_fullest_window_sets_the_colour(double fullest, string colour)
    {
        var budget = new TokenBudgetViewModel();

        budget.UpdateProviderUsage(Limits(("5h", fullest), ("weekly", 10)));

        Assert.Equal(colour, budget.ProviderUsageColor);
    }

    [Fact]
    public void A_call_to_a_provider_that_reports_nothing_hides_the_row()
    {
        var budget = new TokenBudgetViewModel();
        budget.UpdateProviderUsage(Limits(("5h", 40)));

        budget.UpdateProviderUsage(null);

        Assert.False(budget.HasProviderUsage);
        Assert.Empty(budget.ProviderUsageDisplay);
    }

    [Fact]
    public void Refreshing_context_limit_after_commit_does_not_double_count_session_totals()
    {
        var budget = new TokenBudgetViewModel();
        budget.UpdateDisplays(new TokenUsageInfo(1000, 200, 1200, 500), 100_000, "ProfileA");
        budget.CommitRunUsage();

        Assert.Equal(1000, budget.RuntimeInputTokens);
        Assert.Equal(200, budget.RuntimeOutputTokens);
        Assert.Equal(500, budget.RuntimeCachedTokens);

        budget.RefreshContextLimitDisplay(200_000, "ProfileB");

        Assert.Equal(1000, budget.RuntimeInputTokens);
        Assert.Equal(200, budget.RuntimeOutputTokens);
        Assert.Equal(500, budget.RuntimeCachedTokens);
        Assert.Equal(1200, budget.RuntimeTotalTokens);

        // A later commit must not re-add the already-committed run either.
        budget.CommitRunUsage();
        Assert.Equal(1000, budget.RuntimeInputTokens);
        Assert.Equal(200, budget.RuntimeOutputTokens);
    }

    [Fact]
    public void ResetRuntimeTotals_keeps_totals_at_zero_when_last_usage_is_shown()
    {
        var budget = new TokenBudgetViewModel();
        budget.UpdateDisplays(new TokenUsageInfo(1000, 200, 1200, 100), 100_000, "ProfileA");
        budget.CommitRunUsage();

        budget.ResetRuntimeTotals();

        Assert.Equal(0, budget.RuntimeInputTokens);
        Assert.Equal(0, budget.RuntimeOutputTokens);
        Assert.Equal(0, budget.RuntimeCachedTokens);
        Assert.Equal(0, budget.RuntimeTotalTokens);
    }

    [Fact]
    public void The_context_tooltip_states_the_percent_used_with_one_decimal()
    {
        var budget = new TokenBudgetViewModel();

        budget.UpdateDisplays(new TokenUsageInfo(37_000, 440, 37_440), 100_000, "ProfileA");

        Assert.StartsWith("Context Window: 37,440 / 100,000 tokens (37.4% used)", budget.ContextUsageTooltip, StringComparison.Ordinal);
        Assert.Equal(100_000, budget.ContextLimit);
    }

    private static ProviderUsageLimits Limits(params (string Name, double Used)[] windows) =>
        new(Array.ConvertAll(windows, w => new ProviderUsageWindow(w.Name, w.Used)), DateTime.UtcNow);
}
