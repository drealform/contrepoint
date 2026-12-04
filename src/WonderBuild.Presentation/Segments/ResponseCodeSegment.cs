using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.Segments;

public sealed class ResponseCodeSegment : ViewModelBase, ICodeResponseSegment
{
    private readonly IClipboardService _clipboard;

    public string Language { get; }
    public string Code { get; }
    public int LineCount { get; }
    public IReadOnlyList<HighlightedToken> Tokens { get; }

    public string Content => Code;
    public override string ToString() => Code;

    public string LanguageBadge => string.IsNullOrWhiteSpace(Language)
        ? "CODE"
        : Language.ToUpperInvariant() switch
        {
            "CSHARP" or "C#" or "CS" => "C#",
            "TYPESCRIPT" or "TS" => "TS",
            "JAVASCRIPT" or "JS" => "JS",
            "JSON" => "JSON",
            "XML" or "XAML" => "XAML",
            "HTML" => "HTML",
            "CSS" => "CSS",
            "SQL" => "SQL",
            "PYTHON" or "PY" => "PYTHON",
            "RUST" or "RS" => "RUST",
            "BASH" or "SH" or "SHELL" or "ZSH" => "BASH",
            "POWERSHELL" or "PS1" or "PWSH" => "POWERSHELL",
            "GO" or "GOLANG" => "GO",
            "YAML" or "YML" => "YAML",
            "DOCKERFILE" or "DOCKER" => "DOCKER",
            _ => Language.ToUpperInvariant()
        };

    public string LineCountDisplay => LineCount == 1 ? "1 line" : $"{LineCount:N0} lines";

    public ResponseCodeSegment(
        string language,
        string code,
        IReadOnlyList<HighlightedToken> tokens,
        IClipboardService clipboard)
    {
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));

        Language = string.IsNullOrWhiteSpace(language) ? "text" : language.Trim();
        Code = code ?? string.Empty;
        Tokens = tokens ?? Array.Empty<HighlightedToken>();

        var lines = Code.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
        LineCount = Math.Max(1, lines.Length);
    }

    public async Task CopyToClipboardAsync()
    {
        if (!string.IsNullOrEmpty(Code))
        {
            await _clipboard.SetTextAsync(Code);
        }
    }
}