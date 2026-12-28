using WonderBuild.Presentation.Segments;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Tests;

/// <summary>An answer card holding a Task's outcome (no plan came back) is titled as the task's outcome, not a consultation.</summary>
public sealed class AskResponseVertexTitleTests
{
    [Fact]
    public void A_tasks_outcome_card_is_titled_as_the_tasks_outcome_and_an_ask_as_a_consultation()
    {
        var outcome = new AskResponseVertex("Make the border 3 px", Array.Empty<IResponseSegment>(), new DummyClipboardService(), isTaskOutcome: true);
        var failed = new AskResponseVertex("Make the border 3 px", Array.Empty<IResponseSegment>(), new DummyClipboardService(), isError: true, isTaskOutcome: true);
        var ask = new AskResponseVertex("Why?", Array.Empty<IResponseSegment>(), new DummyClipboardService());

        Assert.Equal(("TASK OUTCOME", "No design came back", "Task Outcome", "Task Outcome"), (outcome.CodexTitle, outcome.CodexSubtitle, outcome.DisplayTitle, outcome.QueryTitle));
        Assert.Equal(("Task Error", "Task Error"), (failed.DisplayTitle, failed.QueryTitle));
        Assert.Equal(("TECHNICAL CONSULTATION CODEX", "Consultation Response", "Technical Consultation"), (ask.CodexTitle, ask.DisplayTitle, ask.QueryTitle));
    }
}
