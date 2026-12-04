using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using WonderBuild.Brain.Godot.Views.Components;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Services;

namespace WonderBuild.Brain.Godot.Themes;

/// <summary>
/// Godot 4.7 <see cref="CodeHighlighter"/> powered by Presentation's <see cref="ICodeHighlightingService"/> (ColorCode)
/// and <see cref="CelestialThemePalette"/>. Populates native C++ <see cref="CodeHighlighter"/> color tables and regions
/// for zero-overhead per-frame rendering inside <see cref="CodeEdit"/>.
/// </summary>
[GlobalClass]
public partial class GodotColorCodeHighlighter : CodeHighlighter
{
    private static readonly ICodeHighlightingService FallbackTokenizer = new CodeHighlightingService();

    private static readonly string[] ControlKeywords =
    {
        "if", "else", "switch", "case", "default", "for", "foreach", "in", "while", "do",
        "return", "await", "try", "catch", "finally", "throw", "continue", "break", "yield",
        "when", "where", "select", "from", "goto", "lock"
    };

    private static readonly string[] LanguageKeywords =
    {
        "using", "namespace", "public", "private", "protected", "internal", "file",
        "class", "struct", "record", "interface", "enum", "delegate", "event",
        "static", "readonly", "const", "volatile", "sealed", "abstract", "virtual", "override", "partial", "new",
        "async", "void", "bool", "byte", "sbyte", "short", "ushort", "int", "uint", "long", "ulong",
        "float", "double", "decimal", "char", "string", "object", "dynamic", "var", "nint", "nuint",
        "true", "false", "null", "this", "base", "typeof", "nameof", "sizeof", "is", "as", "not", "and", "or",
        "ref", "out", "params", "in", "get", "set", "init", "value", "required", "scoped",
        "function", "let", "export", "import", "type", "implements", "extends", "constructor", "undefined"
    };

    private static readonly string[] CommonTypeNames =
    {
        "Task", "ValueTask", "CancellationToken", "CancellationTokenSource", "Exception", "ArgumentNullException",
        "InvalidOperationException", "ArgumentException", "IDisposable", "IAsyncDisposable",
        "List", "IReadOnlyList", "IList", "IEnumerable", "ICollection", "Dictionary", "IReadOnlyDictionary",
        "HashSet", "Queue", "Stack", "Action", "Func", "EventHandler", "TimeSpan", "DateTime", "DateTimeOffset",
        "Guid", "Math", "String", "Console", "Path", "File", "Directory", "Stream", "MemoryStream",
        "Control", "Node", "Node2D", "CanvasItem", "Vector2", "Vector2I", "Vector3", "Color", "Rect2",
        "PanelContainer", "VBoxContainer", "HBoxContainer", "MarginContainer", "ScrollContainer", "TabContainer",
        "Label", "Button", "LineEdit", "TextEdit", "CodeEdit", "RichTextLabel", "OptionButton", "CheckBox"
    };

    private readonly ICodeHighlightingService _highlightingService;
    private string _language = "cs";
    private CelestialGraphTheme _theme = CelestialGraphTheme.CopernicanHeliocentric;

    public GodotColorCodeHighlighter()
        : this(FallbackTokenizer)
    {
    }

    public GodotColorCodeHighlighter(ICodeHighlightingService? highlightingService)
    {
        _highlightingService = highlightingService ?? FallbackTokenizer;
        ApplyBaseHighlightRules(CelestialGraphTheme.CopernicanHeliocentric);
    }

    /// <summary>
    /// Configures the highlighter from raw source code and a file path or language identifier.
    /// </summary>
    public void ConfigureForCode(
        string? code,
        string? filePathOrLanguage = "cs",
        CelestialGraphTheme? theme = null)
    {
        _theme = theme ?? UserSettingsManager.Instance.Current.GraphTheme;
        _language = ResolveLanguageIdentifier(filePathOrLanguage);

        ApplyBaseHighlightRules(_theme);

        if (!string.IsNullOrEmpty(code))
        {
            var tokens = _highlightingService.Tokenize(code, _language);
            ApplyColorCodeTokens(tokens, _theme);
        }

        ClearHighlightingCache();
    }

    /// <summary>
    /// Configures the highlighter directly from pre-tokenized <see cref="HighlightedToken"/> spans
    /// (e.g., from <see cref="ICodeResponseSegment.Tokens"/>).
    /// </summary>
    public void ConfigureForTokens(
        IReadOnlyList<HighlightedToken>? tokens,
        string? fallbackCode = null,
        string? language = "cs",
        CelestialGraphTheme? theme = null)
    {
        _theme = theme ?? UserSettingsManager.Instance.Current.GraphTheme;
        _language = ResolveLanguageIdentifier(language);

        if (tokens != null && tokens.Count > 0)
        {
            ApplyBaseHighlightRules(_theme);
            ApplyColorCodeTokens(tokens, _theme);
            ClearHighlightingCache();
            return;
        }

        ConfigureForCode(fallbackCode, _language, _theme);
    }

    private void ApplyBaseHighlightRules(CelestialGraphTheme theme)
    {
        ClearKeywordColors();
        ClearMemberKeywordColors();
        ClearColorRegions();

        var palette = CelestialThemePalette.Get(theme);

        var keywordColor = GodotStyleFactory.ParseHex(CelestialThemePalette.ResolveSyntaxScopeColorHex("Keyword", theme));
        var controlColor = GodotStyleFactory.ParseHex(CelestialThemePalette.ResolveSyntaxScopeColorHex("ControlKeyword", theme));
        var typeColor = GodotStyleFactory.ParseHex(CelestialThemePalette.ResolveSyntaxScopeColorHex("ClassName", theme));
        var stringColor = GodotStyleFactory.ParseHex(CelestialThemePalette.ResolveSyntaxScopeColorHex("String", theme));
        var commentColor = GodotStyleFactory.ParseHex(CelestialThemePalette.ResolveSyntaxScopeColorHex("Comment", theme));
        var numberColor = GodotStyleFactory.ParseHex(CelestialThemePalette.ResolveSyntaxScopeColorHex("Number", theme));

        var brushes = StagingGraphBrushSet.Get(theme);
        NumberColor = numberColor;
        SymbolColor = GodotStyleFactory.ParseHex(palette.SecondaryTextHex);
        FunctionColor = brushes.CodeFunction;
        MemberVariableColor = brushes.CodeIdentifier;

        // Comments & Strings regions
        AddColorRegion("//", "", commentColor, lineOnly: true);
        AddColorRegion("/*", "*/", commentColor, lineOnly: false);
        AddColorRegion("\"", "\"", stringColor, lineOnly: false);
        AddColorRegion("'", "'", stringColor, lineOnly: true);

        for (int i = 0; i < LanguageKeywords.Length; i++)
        {
            AddKeywordColor(LanguageKeywords[i], keywordColor);
        }

        for (int i = 0; i < ControlKeywords.Length; i++)
        {
            AddKeywordColor(ControlKeywords[i], controlColor);
        }

        for (int i = 0; i < CommonTypeNames.Length; i++)
        {
            AddKeywordColor(CommonTypeNames[i], typeColor);
        }
    }

    private void ApplyColorCodeTokens(IReadOnlyList<HighlightedToken> tokens, CelestialGraphTheme theme)
    {
        for (int i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (string.IsNullOrWhiteSpace(token.ScopeName) ||
                string.Equals(token.ScopeName, "Plain Text", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(token.ScopeName, "PlainText", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(token.Text))
            {
                continue;
            }

            string word = token.Text.Trim();
            if (IsIdentifierWord(word))
            {
                var color = GodotStyleFactory.ParseHex(
                    CelestialThemePalette.ResolveSyntaxScopeColorHex(token.ScopeName, theme));
                if (!HasKeywordColor(word))
                {
                    AddKeywordColor(word, color);
                }
            }
        }
    }

    private static bool IsIdentifierWord(string text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 64)
        {
            return false;
        }

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (!(char.IsLetterOrDigit(c) || c == '_'))
            {
                return false;
            }
        }

        return true;
    }

    private static string ResolveLanguageIdentifier(string? filePathOrLanguage)
    {
        if (string.IsNullOrWhiteSpace(filePathOrLanguage))
        {
            return "cs";
        }

        if (filePathOrLanguage.Contains('.') || filePathOrLanguage.Contains('/') || filePathOrLanguage.Contains('\\'))
        {
            string ext = Path.GetExtension(filePathOrLanguage).TrimStart('.');
            if (!string.IsNullOrWhiteSpace(ext))
            {
                return ext;
            }
        }

        return filePathOrLanguage.Trim();
    }
}
