#nullable enable
using WonderBuild.Core.Ipc;

namespace WonderBuild.Presentation.Common.Interop;

/// <summary>
/// The keys the app's hints name for pasting, saving and deleting in the editor: the editor's own (<see cref="EditorKeys"/>
/// from <c>host/getInfo</c>), each one it left out or sent malformed replaced by the usual key of the app's OS.
/// </summary>
public sealed record EditorKeyHints(string Paste, string Save, string Delete)
{
    public static EditorKeyHints WindowsAndLinux { get; } = new("Ctrl+V", "Ctrl+S", "Delete");

    public static EditorKeyHints MacOS { get; } = new("Cmd+V", "Cmd+S", "Delete");

    /// <summary>The usual keys of the OS the app runs on.</summary>
    public static EditorKeyHints OsDefaults => OperatingSystem.IsMacOS() ? MacOS : WindowsAndLinux;

    public static EditorKeyHints For(EditorKeys? keys) => For(keys, OsDefaults);

    public static EditorKeyHints For(EditorKeys? keys, EditorKeyHints defaults) =>
        new(EditorKeys.Clean(keys?.Paste) ?? defaults.Paste,
            EditorKeys.Clean(keys?.Save) ?? defaults.Save,
            EditorKeys.Clean(keys?.Delete) ?? defaults.Delete);

    /// <summary>The attached editor's keys; the OS defaults when it named none or asking for them fails.</summary>
    public static EditorKeyHints For(Func<EditorKeys?>? editorKeys)
    {
        try
        {
            return For(editorKeys?.Invoke());
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "[Hints] Reading the editor's keys failed; the usual keys are named.");
            return OsDefaults;
        }
    }
}
