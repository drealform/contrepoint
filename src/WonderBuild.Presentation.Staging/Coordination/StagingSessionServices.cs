#nullable enable
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Common.Abstractions;

namespace WonderBuild.Presentation.Staging.Coordination;

/// <summary>
/// The staging collaborators that act on one session: the user's actions on its changes, synthesis results, alternative
/// branches and Ask answers. The staging view model keeps one set per session, so the work of a task that is not shown
/// (phase 2: a task generating in the background) still lands in its own session. Each set reports to its own
/// <see cref="Status"/>, which keeps the session's last message.
/// </summary>
internal sealed class StagingSessionServices : IDisposable
{
    private readonly Action<string>? _statusReported;

    /// <param name="statusReported">Hears every status message of the session; unsubscribed on <see cref="Dispose"/>.</param>
    /// <param name="directlyApplied">Hears each change of the session a direct apply wrote.</param>
    /// <param name="editorKeys">The attached editor's keys for the hints (null: the OS's usual keys).</param>
    public StagingSessionServices(
        TaskStagingSession session,
        StagingStatus status,
        DirectApplyLimitDecorator directApplyLimit,
        IUiDispatcher dispatcher,
        IClipboardService clipboard,
        IUserSettingsSource settings,
        ICueSoundPlayer? cueSounds,
        Action notifyGraphChanged,
        Action<string>? statusReported = null,
        Action<MutationVertex>? directlyApplied = null,
        Func<EditorKeys?>? editorKeys = null)
    {
        Status = status ?? throw new ArgumentNullException(nameof(status));
        _statusReported = statusReported;
        if (_statusReported != null) Status.Reported += _statusReported;
        Actions = new StagingActions(session, status, directApplyLimit, dispatcher, settings, cueSounds, directlyApplied, editorKeys);
        Results = new SynthesisResults(session, status, dispatcher, notifyGraphChanged);
        Branches = new AlternativeBranches(session, dispatcher, notifyGraphChanged);
        AskAnswers = new AskResponsePresenter(session, dispatcher, clipboard);
    }

    public StagingStatus Status { get; }
    public StagingActions Actions { get; }
    public SynthesisResults Results { get; }
    public AlternativeBranches Branches { get; }
    public AskResponsePresenter AskAnswers { get; }

    public void Dispose()
    {
        if (_statusReported != null) Status.Reported -= _statusReported;
    }
}
