using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

/// <summary>The Context window card of the prompt bar: one prompt's figures, and stepping to earlier prompts.</summary>
public sealed class ContextWindowViewModelTests
{
    private readonly PromptCompositionViewModel _composition = new(new DummyClipboardService());
    private readonly TokenBudgetViewModel _budget = new();

    [Fact]
    public void Before_any_prompt_the_card_is_empty_against_the_selected_profiles_window()
    {
        _budget.RefreshContextLimitDisplay(200_000, "Profile");
        using var card = NewCard();

        Assert.False(card.HasPrompt);
        Assert.False(card.HasPromptLine);
        Assert.Equal("0/200K (0.0%)", card.UsageDisplay);
        Assert.Equal(0.0, card.BarFillWidth);
        Assert.Empty(card.Rows);
        Assert.False(card.CanShowPrevious);
        Assert.False(card.CanShowNext);
    }

    [Fact]
    public void A_composed_prompt_shows_its_estimate_until_its_call_answers()
    {
        _budget.RefreshContextLimitDisplay(100_000, "Profile");
        using var card = NewCard();

        _composition.UpdateComposition(Prompt("Design", "Design", estimatedTotal: 20_000, expectedCacheable: 500,
            ("T1", 400), ("RC", 600), ("L1", 500), ("L0", 500), ("H0", 0)));

        Assert.True(card.HasPrompt);
        Assert.Equal("~20K/100K (20.0%)", card.UsageDisplay);
        Assert.Equal("Design", card.PromptName);
        Assert.Equal("This run · 1 of 1", card.PromptPosition);
        Assert.Equal("~25.0%", card.CacheRatioDisplay);
        Assert.False(card.HasRunPeak);
    }

    [Fact]
    public void An_answered_call_shows_its_own_tokens_window_and_cache_share()
    {
        _budget.RefreshContextLimitDisplay(100_000, "Selected profile");
        using var card = NewCard();
        _composition.UpdateComposition(Prompt("Design", "Design", estimatedTotal: 20_000, expectedCacheable: 500, ("T1", 400), ("L1", 600)));

        _composition.UpdateCallUsage("Design", new TokenUsageInfo(40_000, 10_000, 50_000, CachedTokens: 10_000, IsFinal: true), 500_000);

        Assert.Equal("50K/500K (10.0%)", card.UsageDisplay);
        Assert.Equal("25.0%", card.CacheRatioDisplay);
        Assert.Equal(Math.Round(0.10 * ContextWindowViewModel.BarTrackWidth, 1), card.BarFillWidth);
    }

    [Fact]
    public void An_answered_call_with_nothing_cached_shows_zero_not_the_expected_share()
    {
        using var card = NewCard();
        _composition.UpdateComposition(Prompt("Design", "Design", estimatedTotal: 2_000, expectedCacheable: 1_500, ("L1", 1_500), ("T1", 500)));

        _composition.UpdateCallUsage("Design", new TokenUsageInfo(2_100, 50, 2_150, CachedTokens: 0, IsFinal: true), 0);

        Assert.Equal("0.0%", card.CacheRatioDisplay);
    }

    [Fact]
    public void Rows_list_the_parts_that_hold_something_with_tokens_and_share_under_short_names()
    {
        using var card = NewCard();

        _composition.UpdateComposition(Prompt("Design", "Design", estimatedTotal: 0, expectedCacheable: 0,
            ("T0", 0), ("L0", 100), ("L1", 12_500), ("H0", 0), ("RA", 5_000), ("RC", 2_400), ("T1", 5_000)));

        Assert.Equal(
            new[]
            {
                ("Prompt & directives", "5,000 · 20%"),
                ("Source code", "2,400 · 9.6%"),
                ("AST & structure", "5,000 · 20%"),
                ("Workspace knowledge", "12.5K · 50%"),
                ("System instruction", "100 · 0.4%")
            },
            card.Rows.Select(r => (r.Name, r.ValueDisplay)));
        Assert.Equal("~25K/16.4K (100.0%)", card.UsageDisplay);
    }

    [Fact]
    public void The_largest_prompt_of_the_run_is_named_once_the_run_has_more_than_one()
    {
        using var card = NewCard();
        _composition.UpdateComposition(Prompt("Discovery", "Discovery", estimatedTotal: 9_000, expectedCacheable: 0, ("T1", 9_000)));
        _composition.UpdateComposition(Prompt("Design", "Design", estimatedTotal: 48_200, expectedCacheable: 0, ("T1", 48_200)));
        _composition.UpdateComposition(Prompt("Synthesis", "Coding (n1)", estimatedTotal: 3_000, expectedCacheable: 0, ("T1", 3_000)));

        Assert.Equal("Coding (n1)", card.PromptName);
        Assert.Equal("This run · 3 of 3", card.PromptPosition);
        Assert.True(card.HasRunPeak);
        Assert.Equal("~48.2K · Design", card.RunPeakDisplay);

        _composition.UpdateCallUsage("Design", new TokenUsageInfo(60_000, 1_000, 61_000, IsFinal: true), 0);

        Assert.Equal("61K · Design", card.RunPeakDisplay);
    }

    [Fact]
    public void Stepping_back_walks_this_runs_prompts_and_forward_returns_to_the_newest()
    {
        using var card = NewCard();
        ShowRun("Discovery", "Design", "Synthesis");

        Assert.True(card.CanShowPrevious);
        card.ShowPreviousCommand.Execute(null);
        Assert.Equal(("Design", "This run · 2 of 3"), (card.PromptName, card.PromptPosition));
        Assert.True(card.CanShowNext);

        card.ShowPreviousCommand.Execute(null);
        Assert.Equal("Discovery", card.PromptName);
        Assert.False(card.CanShowPrevious);

        card.ShowNextCommand.Execute(null);
        card.ShowNextCommand.Execute(null);
        Assert.Equal("Synthesis", card.PromptName);
        Assert.False(card.CanShowNext);
    }

    [Fact]
    public void A_viewed_earlier_prompt_stays_while_the_run_composes_more_and_the_newest_is_one_step_away()
    {
        using var card = NewCard();
        ShowRun("Discovery", "Design");
        card.ShowPreviousCommand.Execute(null);

        _composition.UpdateComposition(Prompt("Synthesis", "Synthesis", estimatedTotal: 100, expectedCacheable: 0, ("T1", 100)));

        Assert.Equal(("Discovery", "This run · 1 of 3"), (card.PromptName, card.PromptPosition));

        card.ShowLatestCommand.Execute(null);

        Assert.Equal("Synthesis", card.PromptName);
        Assert.False(card.CanShowNext);
    }

    [Fact]
    public void A_new_run_returns_to_the_newest_and_the_replaced_runs_prompts_are_a_step_back()
    {
        using var card = NewCard();
        ShowRun("Discovery", "Design");
        card.ShowPreviousCommand.Execute(null);

        _composition.ResetForNewRun();

        Assert.False(card.HasPrompt);
        Assert.True(card.HasPromptLine);
        Assert.Equal(("No prompt yet", "This run"), (card.PromptName, card.PromptPosition));
        Assert.True(card.CanShowPrevious);

        card.ShowPreviousCommand.Execute(null);
        Assert.Equal(("Design", "Previous run · 2 of 2"), (card.PromptName, card.PromptPosition));
        Assert.True(card.HasRunPeak);

        _composition.UpdateComposition(Prompt("Design", "Design", estimatedTotal: 700, expectedCacheable: 0, ("T1", 700)));
        Assert.Equal("Previous run · 2 of 2", card.PromptPosition);

        card.ShowNextCommand.Execute(null);
        Assert.Equal(("Design", "This run · 1 of 1"), (card.PromptName, card.PromptPosition));
        Assert.Equal("~700/16.4K (4.3%)", card.UsageDisplay);
    }

    [Fact]
    public void Earlier_runs_keep_sizes_but_not_prompt_text_and_only_the_last_ten_are_kept()
    {
        using var card = NewCard();
        for (int run = 1; run <= ContextWindowViewModel.MaxPreviousRuns + 2; run++)
        {
            _composition.UpdateComposition(Prompt("Design", $"Design {run}", estimatedTotal: run * 100, expectedCacheable: 0, ("T1", run * 100)));
            _composition.ResetForNewRun();
        }

        var seen = new List<string>();
        while (card.CanShowPrevious)
        {
            card.ShowPreviousCommand.Execute(null);
            seen.Add($"{card.PromptName}|{card.PromptPosition}|{card.Rows.Single().ValueDisplay}");
        }

        Assert.Equal(ContextWindowViewModel.MaxPreviousRuns, seen.Count);
        Assert.Equal("Design 12|Previous run · 1 of 1|1,200 · 100%", seen[0]);
        Assert.Equal("Design 3|10 runs back · 1 of 1|300 · 100%", seen[^1]);
    }

    [Fact]
    public void Showing_another_run_returns_to_its_newest_prompt()
    {
        using var card = NewCard();
        ShowRun("Discovery", "Design");
        card.ShowPreviousCommand.Execute(null);

        _composition.SetCompositions(new[]
        {
            Prompt("Ask", "Ask", estimatedTotal: 300, expectedCacheable: 0, ("T1", 300))
        });

        Assert.Equal(("Ask", "This run · 1 of 1"), (card.PromptName, card.PromptPosition));
        Assert.False(card.CanShowNext);
        Assert.False(card.CanShowPrevious);
    }

    [Fact]
    public void Each_change_notifies_once_for_all_properties_and_a_disposed_card_stops_listening()
    {
        var card = NewCard();
        var notified = new List<string?>();
        card.PropertyChanged += (_, e) => notified.Add(e.PropertyName);

        _composition.UpdateComposition(Prompt("Design", "Design", estimatedTotal: 100, expectedCacheable: 0, ("T1", 100)));

        Assert.Equal(new string?[] { string.Empty }, notified);

        card.Dispose();
        _composition.ResetForNewRun();
        _budget.RefreshContextLimitDisplay(50_000, "Other");

        Assert.Single(notified);
    }

    private ContextWindowViewModel NewCard() => new(_composition, _budget);

    private void ShowRun(params string[] phases)
    {
        foreach (string phase in phases)
        {
            _composition.UpdateComposition(Prompt(phase, phase, estimatedTotal: 1_000, expectedCacheable: 0, ("T1", 1_000)));
        }
    }

    private static PromptCompositionRecord Prompt(
        string phaseId, string phaseName, int estimatedTotal, int expectedCacheable, params (string Id, int Tokens)[] segments) =>
        new(
            Proof: new PrefixProofRecord(EstimatedTotalTokens: estimatedTotal),
            Segments: segments.Select(s => new PromptSegmentItem(Id: s.Id, Name: s.Id, Content: "text of " + s.Id, Bytes: s.Tokens * 4, EstimatedTokens: s.Tokens)).ToList(),
            ExpectedCacheableTokens: expectedCacheable,
            PhaseId: phaseId,
            PhaseName: phaseName);
}
