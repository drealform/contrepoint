using System.Collections.Generic;
using System.Threading.Tasks;

namespace WonderBuild.Presentation.Abstractions;

public readonly record struct HighlightedToken(string Text, string ScopeName);

public interface IResponseSegment
{
    string Content { get; }
}

public interface ITextResponseSegment : IResponseSegment
{
    string Markdown { get; }
    bool IsError => false;
}

public interface ICodeResponseSegment : IResponseSegment
{
    string Language { get; }
    string LanguageBadge { get; }
    string Code { get; }
    int LineCount { get; }
    string LineCountDisplay { get; }
    IReadOnlyList<HighlightedToken> Tokens { get; }
    Task CopyToClipboardAsync();
}
