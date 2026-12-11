using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Presentation.Abstractions;

/// <summary>
/// Requests to the Brain's own window and to the editor's: focus, close, focus the editor. The Brain is a standalone
/// window; docking it to the editor is gone (Hands no longer sends DOCK_TO_HOST, and the Brain ignores it).
/// </summary>
public interface IHostDockingService
{
    void RequestFocus();
    void RequestClose();

    /// <summary>
    /// The editor asked the Brain to close: asks the user first when there is work to lose, as the window's own close
    /// does. True: go ahead (<see cref="RequestClose"/> then closes without asking again). Runs on the UI thread.
    /// </summary>
    Task<bool> ConfirmCloseAsync() => Task.FromResult(true);
    void FocusHost();
    string? PrepareHostActivation() => null;

    /// <summary>
    /// Ends an activation token that will not reach <see cref="FocusHostAsync"/>, so the desktop's launch feedback (a
    /// busy cursor) stops now instead of at its timeout. FocusHostAsync ends the token itself when it is not used.
    /// </summary>
    void CancelHostActivation(string? activationToken) { }

    Task FocusHostAsync(string? activationToken, CancellationToken ct = default)
    {
        FocusHost();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Brings the editor forward when the user asked to go there: to paste an armed change (Arm &amp; Locate,
    /// <paramref name="forPaste"/>) or to see code (Open in editor). Where the desktop will not let the app raise the
    /// editor (GNOME on Wayland), the app steps aside instead, so the editor below it comes to the front; elsewhere the
    /// same as <see cref="FocusHostAsync"/>.
    /// </summary>
    Task FocusHostOrStepAsideAsync(string? activationToken, bool forPaste, CancellationToken ct = default) => FocusHostAsync(activationToken, ct);
    void SetHostWorkspace(string? workspaceName) { }

    /// <summary>
    /// The editor Hands reported on connect (host/getInfo): its kind picks which windows count as the editor's, and its
    /// process id (when above 0) replaces the WB_HOST_PID the editor passed at launch, so focusing the editor also works
    /// for a Brain started by hand. A null kind means an older Hands: the VS Code family is assumed.
    /// </summary>
    void SetHostEditor(string? hostKind, int pid, string? workspaceName) { }
}
