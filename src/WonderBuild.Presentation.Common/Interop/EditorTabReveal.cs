using System;
using System.Threading.Tasks;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Presentation.Common.Interop;

/// <summary>
/// The second step of focusing a terminal editor (editor-hosts-plan.md, Neovim port, Focus): the app raises the window,
/// then the editor brings its own tab or pane forward in it (tmux, WezTerm, kitty, iTerm2). Only for editors whose
/// window may hold other tabs; others own their windows and are left alone.
/// </summary>
public static class EditorTabReveal
{
    public static bool Applies(HostEditorProfile profile) => ReferenceEquals(profile, HostEditorProfiles.Neovim);

    /// <summary>Asks the editor to reveal itself, without waiting; failures are only logged.</summary>
    public static void AfterFocus(IEditorPeripheral? peripheral, HostEditorProfile profile)
    {
        if (peripheral is not { IsConnected: true } || !Applies(profile)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                if (!await peripheral.RevealEditorAsync().ConfigureAwait(false))
                {
                    Serilog.Log.Debug("[Docking] The editor did not bring its tab or pane forward.");
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "[Docking] Asking the editor to bring its tab or pane forward failed.");
            }
        });
    }
}
