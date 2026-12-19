using System.Text.Json;
using WonderBuild.Hands.Host.Rpc;

namespace WonderBuild.Hands.Host.Editor;

/// <summary>
/// Hands' <c>editor/supportsWindowActivation</c> and <c>editor/activateWindow</c> (docs/hands-protocol.md) for an editor
/// that implements <see cref="IEditorWindowActivation"/>, with the checks VS Code Hands makes (dispatcher.ts).
/// </summary>
public static class WindowActivationCommands
{
    public const string SupportsMethod = "editor/supportsWindowActivation";
    public const string ActivateMethod = "editor/activateWindow";

    /// <summary>How long the app waits for the answer when it names no deadline (HandsBridgeClient's own wait).</summary>
    public const int DefaultDeadlineMs = 5_000;

    public static void Register(CommandRouter router, IEditorWindowActivation editor)
    {
        router.Register(SupportsMethod, _ => editor.SupportsWindowActivation);
        router.Register(ActivateMethod, async (p, ct) =>
        {
            // The token is optional: the app has one only right after a click. A command-line raise needs none.
            string? token = null;
            if (p.Get("activationToken") is { ValueKind: not JsonValueKind.Null } t)
            {
                token = t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                if (!IsValidToken(token)) throw RpcException.MissingParameter("activationToken");
            }
            // How long the app waits for this answer; absent from older apps.
            int deadlineMs = DefaultDeadlineMs;
            if (p.Get("deadlineMs") is { ValueKind: not JsonValueKind.Null } d)
            {
                if (d.ValueKind != JsonValueKind.Number || !d.TryGetInt32(out deadlineMs) || deadlineMs is <= 0 or > 60_000)
                {
                    throw RpcException.MissingParameter("deadlineMs");
                }
            }
            if (!editor.SupportsWindowActivation) return false;
            return await editor.ActivateWindowAsync(token, deadlineMs, ct).ConfigureAwait(false);
        });
    }

    /// <summary>A non-empty one-line string of at most 1024 characters, without control characters.</summary>
    private static bool IsValidToken(string? token)
    {
        if (token is not { Length: > 0 and <= 1024 }) return false;
        foreach (char c in token)
        {
            if (c < 0x20 || c == 0x7f) return false;
        }
        return true;
    }
}
