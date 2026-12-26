using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common.Interop;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Terminal;

/// <summary>
/// What the shared view models ask of their app, the terminal's way: questions are asked in the terminal, and what the
/// terminal does not have (settings, the session manager, the commit dialog) points to the app or does nothing.
/// </summary>
public sealed class TerminalHost : IHostDockingService, IUserConfirmationService, IClipboardService, ISettingsDialogService,
    IHydrationFilesDialogService, ICommitDialogService, ISessionManagerDialogService
{
    private HostEditorProfile _editor = HostEditorProfiles.VsCodeFamily;
    private int _editorPid = int.TryParse(Environment.GetEnvironmentVariable("WB_HOST_PID"), out int pid) ? pid : 0;
    private string? _workspaceName = Environment.GetEnvironmentVariable("WB_WORKSPACE_NAME");

    /// <summary>Asks a question with one answer per choice and returns the chosen one's index; set by the UI.</summary>
    public Func<string, string, IReadOnlyList<string>, Task<int>> Ask { get; set; } = (_, _, choices) => Task.FromResult(choices.Count - 1);

    /// <summary>The editor asked the app to close; set by the UI.</summary>
    public Action Close { get; set; } = () => { };

    /// <summary>One line for the user; set by the UI.</summary>
    public Action<string> Notify { get; set; } = _ => { };

    public async Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) =>
        await Ask(title, message, new[] { "Yes", "No" }).WaitAsync(ct) == 0;

    public Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> choices, CancellationToken ct = default) =>
        Ask(title, message, choices).WaitAsync(ct);

    // A console window of its own is raised here (Visual Studio opens one); an editor's terminal is shown by its plugin,
    // which Hands asks (editor/showApp).
    public void RequestFocus() => WindowsWindowFocus.BringConsoleToFront();

    public void RequestClose() => Close();

    public void SetHostWorkspace(string? workspaceName)
    {
        if (!string.IsNullOrWhiteSpace(workspaceName)) _workspaceName = workspaceName;
    }

    public void SetHostEditor(string? hostKind, int pid, string? workspaceName)
    {
        _editor = HostEditorProfiles.For(hostKind);
        if (pid > 0) _editorPid = pid;
        SetHostWorkspace(workspaceName);
    }

    public void FocusHost()
    {
        if (OperatingSystem.IsWindows())
        {
            IntPtr window = WindowsWindowFocus.FindHostEditorWindow(_editorPid, _workspaceName, _editor);
            if (window != IntPtr.Zero) WindowsWindowFocus.FocusHostWindow(window);
        }
        else
        {
            _ = Task.Run(() => UnixHostWindowFocus.FocusHostWindow(_workspaceName, profile: _editor));
        }
    }

    public Task<bool?> ShowDialogAsync(string? startTab = null)
    {
        Notify("Settings are changed in the Windows app (WPF) or the cross-platform app (Godot); /model chooses or adds a model here.");
        return Task.FromResult<bool?>(false);
    }

    public void ShowDialog(IReadOnlyList<string> files, string? title = null, string? headerTitle = null, string? subtitle = null, string? emptyMessage = null) { }

    public Task<bool> ShowAsync(CommitDialogViewModel dialog, CancellationToken ct = default) => Task.FromResult(false);

    public Task ShowAsync(SessionManagerViewModel dialog, CancellationToken ct = default) => Task.CompletedTask;

    // Arm & Locate copies through the editor; nothing in the terminal offers a copy of its own.
    public Task SetTextAsync(string text) => Task.CompletedTask;

    public Task<string> GetTextAsync() => Task.FromResult(string.Empty);
}
