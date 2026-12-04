using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace WonderBuild.Hands.Host.Editing;

/// <summary>The text rules the core applies outside its plan: baselines, action traits, the paste match, line endings.</summary>
public static class ChangeText
{
    private static readonly Regex LineBreak = new("\r\n?|\n", RegexOptions.Compiled);
    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

    /// <summary>The text as baselines compare it: no byte-order mark, every line break \n (normalizeText in the core).</summary>
    public static string Normalize(string text)
    {
        string withoutBom = text.Length > 0 && text[0] == '﻿' ? text.Substring(1) : text;
        return withoutBom.Replace("\r\n", "\n").Replace('\r', '\n');
    }

    /// <summary>
    /// Refuses a whole-file change whose baseline is not the file's text: it was edited after the change was generated
    /// (assertFileUnchanged in the core). No baseline, no check.
    /// </summary>
    public static void AssertUnchanged(string liveText, string? baselineText, string fileName)
    {
        if (baselineText == null) return;
        if (Normalize(baselineText) != Normalize(liveText))
        {
            throw new ChangeRefusedException($"Conflict: '{fileName}' was edited after this change was generated; it is left as it is.");
        }
    }

    /// <summary>The same code once whitespace is ignored, and not empty (isSemanticMatch in the core).</summary>
    public static bool IsSemanticMatch(string actual, string expected)
    {
        string a = Whitespace.Replace(actual ?? "", "");
        return a.Length > 0 && a == Whitespace.Replace(expected ?? "", "");
    }

    /// <summary>
    /// The text with the document's line endings. The core plans with \n; an editor that does not convert line endings
    /// on insert (Visual Studio) would otherwise mix them.
    /// </summary>
    public static string WithLineEndingsOf(string text, string documentText)
    {
        var first = LineBreak.Match(documentText);
        string eol = first.Success ? first.Value : "\n";
        return eol == "\n" ? Normalize(text) : LineBreak.Replace(text, eol);
    }
}

/// <summary>The actions a change can have (traitsOf in the core).</summary>
public sealed record MutationTraits(string Action, bool IsInsert, bool IsDelete, bool IsWholeSymbol, bool IsFileOperation)
{
    private static readonly string[] Current =
        ["InsertBefore", "ReplaceBlock", "DeleteBlock", "ReplaceSymbol", "DeleteSymbol", "CreateFile", "ReplaceFile", "DeleteFile"];

    public static MutationTraits Of(string? raw)
    {
        string key = (raw ?? "").Trim();
        string action = Current.FirstOrDefault(a => string.Equals(a, key, StringComparison.OrdinalIgnoreCase))
            ?? throw new ChangeRefusedException($"Unknown mutation action '{raw}'.");
        return new MutationTraits(
            action,
            IsInsert: action == "InsertBefore",
            IsDelete: action is "DeleteBlock" or "DeleteSymbol",
            IsWholeSymbol: action is "ReplaceSymbol" or "DeleteSymbol",
            IsFileOperation: action is "CreateFile" or "ReplaceFile" or "DeleteFile");
    }
}

/// <summary>A change Hands will not make; the message is shown to the user and may start with "Conflict:".</summary>
public sealed class ChangeRefusedException : Exception
{
    public ChangeRefusedException(string message) : base(message)
    {
    }
}
