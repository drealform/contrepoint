using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using WonderBuild.Core.Attributes;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Segments;

namespace WonderBuild.Presentation.Staging.ViewModels.Graph;

[GenViewModel]
public sealed partial class AskResponseVertex : StagingVertexBase
{
    public override string DisplayTitle => IsTaskOutcome ? (IsError ? "Task Error" : "Task Outcome") : IsError ? "Consultation Error" : "Consultation Response";

    /// <summary>
    /// A Task or Bug run that ended with no design (stopped, failed or answered in prose): its outcome is shown in this
    /// card, titled as the task's outcome, not as a consultation.
    /// </summary>
    public bool IsTaskOutcome { get; }

    /// <summary>The Linear Codex heading over this card.</summary>
    public string CodexTitle => IsTaskOutcome ? "TASK OUTCOME" : "TECHNICAL CONSULTATION CODEX";

    /// <summary>The Linear Codex sub-heading: what the section holds.</summary>
    public string CodexSubtitle => IsTaskOutcome ? "No design came back" : "Analytical Response & Code Modules";

    [GenProp]
    private string _queryTitle = "Technical Consultation";

    [GenProp]
    private string _userPrompt = string.Empty;

    [GenProp]
    private string _modelName = string.Empty;

    [GenProp]
    private string _latencyDisplay = string.Empty;

    [GenProp]
    private string _tokensDisplay = string.Empty;

    [GenProp]
    [AlsoNotify(nameof(DisplayTitle))]
    private bool _isError;

    [GenProp]
    private bool _isStreaming;

    public ObservableCollection<string> AttachedFiles { get; } = new();
    public bool HasAttachedFiles => AttachedFiles.Count > 0;
    public string AttachedFilesSummary => HasAttachedFiles ? $"{SymbolGlyphs.Attached} {string.Join(", ", AttachedFiles)}" : string.Empty;

    public ObservableCollection<IResponseSegment> Segments { get; } = new();

    public ICommand CopyFullResponseCommand { get; }

    public AskResponseVertex(
        string userPrompt,
        IReadOnlyList<IResponseSegment> segments,
        IClipboardService clipboard,
        string modelName = "",
        string latencyDisplay = "",
        string tokensDisplay = "",
        bool isError = false,
        bool isStreaming = false,
        IReadOnlyList<string>? attachedFiles = null,
        bool isTaskOutcome = false)
    {
        ArgumentNullException.ThrowIfNull(clipboard);

        _userPrompt = userPrompt ?? string.Empty;
        _modelName = modelName;
        _latencyDisplay = latencyDisplay;
        _tokensDisplay = tokensDisplay;
        _isError = isError;
        _isStreaming = isStreaming;
        IsTaskOutcome = isTaskOutcome;
        _queryTitle = isTaskOutcome ? (isError ? "Task Error" : "Task Outcome") : isError ? "Consultation Error" : "Technical Consultation";

        if (attachedFiles is { Count: > 0 })
        {
            foreach (var file in attachedFiles)
            {
                AttachedFiles.Add(file);
            }
        }

        if (segments != null)
        {
            for (int i = 0; i < segments.Count; i++)
            {
                Segments.Add(segments[i]);
            }
        }

        CopyFullResponseCommand = new AsyncRelayCommand(async () =>
        {
            if (Segments.Count > 0)
            {
                var fullText = string.Join(Environment.NewLine + Environment.NewLine,
                    Segments.Select(s => s.Content));
                await clipboard.SetTextAsync(fullText);
            }
        });
    }

    public void UpdateStreamingContent(string streamingMarkdown)
    {
        if (Segments.Count > 0 && Segments[0] is ResponseTextSegment textSeg)
        {
            textSeg.Markdown = streamingMarkdown;
        }
        else
        {
            Segments.Clear();
            Segments.Add(new ResponseTextSegment(streamingMarkdown));
        }
    }

    public void FinalizeResponse(
        IReadOnlyList<IResponseSegment> finalSegments,
        string latencyDisplay = "",
        string tokensDisplay = "",
        bool isError = false)
    {
        LatencyDisplay = latencyDisplay;
        TokensDisplay = tokensDisplay;
        IsError = isError;
        IsStreaming = false;
        QueryTitle = isError ? "Consultation Error" : "Technical Consultation";

        Segments.Clear();
        if (finalSegments != null)
        {
            for (int i = 0; i < finalSegments.Count; i++)
            {
                Segments.Add(finalSegments[i]);
            }
        }
    }
}