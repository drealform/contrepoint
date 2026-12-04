#nullable enable
using WonderBuild.Presentation.Segments;

namespace WonderBuild.Presentation.Staging.Coordination;

/// <summary>Shows an Ask (consultation) answer as the only node on the graph, while it streams and once it is complete.</summary>
public sealed class AskResponsePresenter
{
    private readonly TaskStagingSession _session;
    private readonly IUiDispatcher _dispatcher;
    private readonly IClipboardService _clipboard;

    public AskResponsePresenter(TaskStagingSession session, IUiDispatcher dispatcher, IClipboardService clipboard)
    {
        _session = session;
        _dispatcher = dispatcher;
        _clipboard = clipboard;
    }

    public void Stream(string userPrompt, string partialResponse, string modelName, IReadOnlyList<string>? attachedFiles) =>
        _dispatcher.Invoke(() =>
        {
            if (CurrentAnswer() is { } answer)
            {
                answer.UpdateStreamingContent(partialResponse);
                return;
            }

            Show(new AskResponseVertex(
                userPrompt,
                new[] { new ResponseTextSegment(partialResponse) },
                _clipboard,
                modelName: modelName,
                latencyDisplay: "Streaming...",
                tokensDisplay: string.Empty,
                isError: false,
                isStreaming: true,
                attachedFiles: attachedFiles));
        });

    public void Complete(
        string userPrompt,
        IReadOnlyList<IResponseSegment> segments,
        string modelName,
        string latencyDisplay,
        string tokensDisplay,
        bool isError,
        IReadOnlyList<string>? attachedFiles,
        bool isTaskOutcome = false) =>
        _dispatcher.Invoke(() =>
        {
            if (CurrentAnswer() is { } answer)
            {
                answer.FinalizeResponse(segments, latencyDisplay, tokensDisplay, isError);
                _session.NotifyChanged();
                return;
            }

            Show(new AskResponseVertex(userPrompt, segments, _clipboard, modelName, latencyDisplay, tokensDisplay, isError, attachedFiles: attachedFiles, isTaskOutcome: isTaskOutcome));
        });

    private AskResponseVertex? CurrentAnswer() => _session.Graph?.Vertices.OfType<AskResponseVertex>().FirstOrDefault();

    private void Show(AskResponseVertex answer)
    {
        _session.ClearQueue();
        var graph = new StagingGraph();
        graph.AddVertex(answer);
        _session.Graph = graph;
        _session.NotifyChanged();
    }
}
