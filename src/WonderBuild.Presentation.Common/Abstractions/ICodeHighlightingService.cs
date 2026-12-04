namespace WonderBuild.Presentation.Abstractions;

public interface ICodeHighlightingService
{
    IReadOnlyList<HighlightedToken> Tokenize(string code, string language);
}