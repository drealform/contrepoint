using System;

namespace WonderBuild.Presentation.ViewModels.Settings;

/// <summary>The line under an API key box (a model profile's or the narrator's): where the key is, or how to give one.</summary>
internal static class ApiKeyNotes
{
    /// <param name="readError">Why the stored key could not be read, or null.</param>
    /// <param name="variableToSet">The environment variable to name when there is no key.</param>
    /// <param name="variableInUse">The environment variable that supplies the key now, or null.</param>
    public static string For(string? key, string? readError, string variableToSet, string? variableInUse)
    {
        if (!string.IsNullOrWhiteSpace(key))
        {
            if (OperatingSystem.IsWindows()) return "Kept encrypted for your Windows user, never in settings.json.";
            return OperatingSystem.IsMacOS()
                ? "Kept in your macOS Keychain, never in settings.json."
                : "Kept in your keyring (GNOME Keyring or KWallet), never in settings.json.";
        }

        if (readError != null) return $"The stored key cannot be read: {readError} Or enter it again here.";

        return variableInUse != null
            ? $"Using the {variableInUse} environment variable. A key entered here takes precedence."
            : $"Or set the {variableToSet} environment variable and restart your editor.";
    }
}
