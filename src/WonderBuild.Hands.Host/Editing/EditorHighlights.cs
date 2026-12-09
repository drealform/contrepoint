using System;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Hands.Host.Editor;

namespace WonderBuild.Hands.Host.Editing;

internal static class EditorHighlights
{
    /// <summary>
    /// Clears every highlight for a caller that does not wait for it. The returned task never fails: a clear the editor
    /// refuses (it is closing, a COM error) is logged, so it neither stops the caller nor disappears unobserved.
    /// </summary>
    public static async Task ClearLoggedAsync(IEditorHost editor, Action<string> log)
    {
        try
        {
            await editor.ClearHighlightsAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            log($"Clearing the highlights failed: {ex.Message}");
        }
    }
}
