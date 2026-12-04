namespace WonderBuild.Presentation.Common.Abstractions;

/// <summary>Shows read-only text (such as a model's raw output) in its own window.</summary>
public interface ITextViewerService
{
    void Show(string title, string text);
}
