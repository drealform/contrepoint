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

    private static ProviderUsageLimits Limits(params (string Name, double Used)[] windows) =>
        new(Array.ConvertAll(windows, w => new ProviderUsageWindow(w.Name, w.Used)), DateTime.UtcNow);
}
