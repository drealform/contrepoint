using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.PromptCache;
using Xunit;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Core.Tests.Pipelines;

/// <summary>The planning call's loop: compose, send, validate, and one re-dispatch with the rejection reason.</summary>
public sealed class PlanDraftRunTests
{
    private const string Valid = """
        { "level": "Low", "notes": "One step.", "risks": [],
          "tasks": [ { "id": "t1", "title": "Do it", "prompt": "Do it.", "files": [], "needs": [], "parallel": false, "level": "Low" } ] }
        """;

    private const string ForwardNeed = """
        { "level": "Low", "notes": "Two steps.", "risks": [],
          "tasks": [ { "id": "t1", "title": "A", "prompt": "A.", "files": [], "needs": ["t2"], "parallel": false, "level": "Low" },
                     { "id": "t2", "title": "B", "prompt": "B.", "files": [], "needs": [], "parallel": false, "level": "Low" } ] }
        """;

    private static readonly PlanDraftRequest Request = new("Add a cache", null, IsQuickMode: false, KnownFiles: null, ProfileName: "Flash");

    private readonly List<PhaseTail> _tails = new();

    private ComposedPrompt Compose(PhaseTail tail)
    {
        _tails.Add(tail);
        return PromptLayoutComposer.Compose(new LedgerSnapshot("System.", string.Empty), new RunSegment("Outline."), tail);
    }

    private static PlanDraftTransport Answers(params string?[] answers)
    {
        var queue = new Queue<string?>(answers);
        return (prompt, onAnswer, ct) => Send(queue.Dequeue(), onAnswer, ct);
    }

    private static async IAsyncEnumerable<PromptExecutionProgress> Send(string? answer, Action<string> onAnswer, [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.Yield();
        if (answer != null) onAnswer(answer);
        yield return new PromptExecutionProgress(answer ?? string.Empty);
    }

    private async Task<List<PromptExecutionProgress>> RunAsync(PlanDraftTransport transport)
    {
        var all = new List<PromptExecutionProgress>();
        await foreach (var progress in PlanDraftingPhase.RunAsync(TestPrompts.Catalog, Request, Compose, transport)) all.Add(progress);
        return all;
    }

    private static PlanDraftOutcome? Outcome(IEnumerable<PromptExecutionProgress> progress) =>
        progress.Select(p => p.StructuredPayload).OfType<PlanDraftOutcome>().SingleOrDefault();

    [Fact]
    public async Task A_valid_answer_is_sent_once()
    {
        var progress = await RunAsync(Answers(Valid));

        Assert.True(Outcome(progress)!.Succeeded);
        Assert.Single(_tails);
        Assert.Contains(progress, p => p.StatusMessage == "Plan drafted: 1 task(s).");
    }

    [Fact]
    public async Task An_answer_stopped_at_the_output_limit_is_sent_back_as_truncated()
    {
        // The first call's closing progress says the model stopped at its output limit; the second is complete.
        var cut = new Queue<bool>(new[] { true, false });
        PlanDraftTransport transport = (prompt, onAnswer, ct) => SendCut(Valid, cut.Dequeue(), onAnswer, ct);

        var progress = await RunAsync(transport);

        Assert.True(Outcome(progress)!.Succeeded);
        Assert.Equal(2, _tails.Count);
        Assert.Contains("truncated", _tails[1].UserPrompt);
    }

    private static async IAsyncEnumerable<PromptExecutionProgress> SendCut(string answer, bool cutAtOutputLimit, Action<string> onAnswer, [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.Yield();
        onAnswer(answer);
        yield return new PromptExecutionProgress(answer, CutAtOutputLimit: cutAtOutputLimit);
    }

    [Fact]
    public async Task A_rejected_answer_is_sent_back_once_with_the_reason()
    {
        var progress = await RunAsync(Answers(ForwardNeed, Valid));

        Assert.True(Outcome(progress)!.Succeeded);
        Assert.Equal(2, _tails.Count);
        Assert.DoesNotContain("rejected", _tails[0].UserPrompt);
        Assert.Contains("Your previous answer was rejected", _tails[1].UserPrompt);
        Assert.Contains("not an earlier task", _tails[1].UserPrompt);
    }

    [Fact]
    public async Task A_retry_names_every_error_so_one_retry_can_fix_them_all()
    {
        const string twoErrors = """
            { "level": "Low", "notes": "Two steps.", "risks": [],
              "tasks": [ { "id": "t1", "title": "A", "prompt": "A.", "files": [], "needs": ["t2"], "level": "Low" },
                         { "id": "t2", "title": "", "prompt": "B.", "files": [], "needs": [], "level": "Low" } ] }
            """;

        await RunAsync(Answers(twoErrors, Valid));

        Assert.Contains("not an earlier task", _tails[1].UserPrompt);
        Assert.Contains("has no title", _tails[1].UserPrompt);
    }

    [Fact]
    public void ErrorSummary_lists_at_most_five_then_counts_the_rest()
    {
        var issues = Enumerable.Range(1, 7).Select(i => new PlanDraftIssue($"t{i}", $"Error {i}.", IsError: true))
            .Append(new PlanDraftIssue("t1", "A warning.", IsError: false))
            .ToList();

        Assert.Equal("Error 1. Error 2. Error 3. Error 4. Error 5. And 2 more.", issues.ErrorSummary());
        Assert.Null(new[] { new PlanDraftIssue(null, "A warning.", IsError: false) }.ErrorSummary());
    }

    [Fact]
    public async Task Two_rejected_answers_end_in_an_error()
    {
        var progress = await RunAsync(Answers(ForwardNeed, ForwardNeed));

        var outcome = Outcome(progress)!;
        Assert.False(outcome.Succeeded);
        Assert.Equal(PlanDraftingPhase.MaxAttempts, _tails.Count);
        Assert.Contains(progress, p => p.StatusMessage?.StartsWith("Error:", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task No_answer_ends_in_an_error_without_retrying()
    {
        var progress = await RunAsync(Answers((string?)null));

        Assert.Null(Outcome(progress));
        Assert.Single(_tails);
        Assert.Contains(progress, p => p.StatusMessage == "Error: the planning call failed (Flash).");
    }
}
