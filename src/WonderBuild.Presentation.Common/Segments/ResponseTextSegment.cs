using System.ComponentModel;
using System.Runtime.CompilerServices;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.Segments;

public sealed class ResponseTextSegment : ITextResponseSegment, INotifyPropertyChanged
{
    private string _markdown;
    private readonly bool _isError;

    public event PropertyChangedEventHandler? PropertyChanged;

    public ResponseTextSegment(string markdown, bool isError = false)
    {
        _markdown = NormalizeLineEndings(markdown);
        _isError = isError;
    }

    public string Markdown
    {
        get => _markdown;
        set
        {
            var normalized = NormalizeLineEndings(value);
            if (_markdown != normalized)
            {
                _markdown = normalized;
                OnPropertyChanged();
                OnPropertyChanged(nameof(Content));
            }
        }
    }

    private static string NormalizeLineEndings(string? text) =>
        string.IsNullOrEmpty(text) ? string.Empty : text.Replace("\r\n", "\n").Replace('\r', '\n');

    public bool IsError => _isError;

    public string Content => Markdown;

    public override string ToString() => Content;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
