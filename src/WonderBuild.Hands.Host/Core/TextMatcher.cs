namespace WonderBuild.Hands.Host.Core;

/// <summary>core/textMatcher.ts.</summary>
public static class TextMatcher
{
    /// <summary>True when both texts are equal once all whitespace is removed, and not empty.</summary>
    public static bool IsSemanticMatch(string? actual, string? expected)
    {
        string a = JsText.RemoveSpaces(actual ?? "");
        string b = JsText.RemoveSpaces(expected ?? "");
        return a.Length > 0 && a == b;
    }
}
