using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Linq;
using System.Windows.Media;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Classification;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Tagging;
using Microsoft.VisualStudio.Utilities;
using WonderBuild.Hands.Host.Editor;

namespace WonderBuild.Hands.VisualStudio;

/// <summary>
/// The one range Hands highlights: the code an armed change replaces (or removes). It tracks the buffer's edits, so it
/// stays on that code while the user types above it. Shared between the package and the editor's taggers.
/// </summary>
internal static class HighlightStore
{
    private static readonly object Gate = new();
    private static ITrackingSpan? _span;
    private static HighlightKind _kind;

    /// <summary>Raised with the buffers whose highlight changed.</summary>
    public static event Action<IReadOnlyList<ITextBuffer>>? Changed;

    public static void Set(ITextBuffer buffer, Span span, HighlightKind kind)
    {
        ITextBuffer? previous;
        lock (Gate)
        {
            previous = _span?.TextBuffer;
            _span = buffer.CurrentSnapshot.CreateTrackingSpan(span, SpanTrackingMode.EdgeInclusive);
            _kind = kind;
        }
        Raise(previous, buffer);
    }

    public static void Clear()
    {
        ITextBuffer? previous;
        lock (Gate)
        {
            previous = _span?.TextBuffer;
            _span = null;
        }
        Raise(previous, null);
    }

    public static (SnapshotSpan Span, HighlightKind Kind)? For(ITextSnapshot snapshot)
    {
        lock (Gate)
        {
            if (_span == null || _span.TextBuffer != snapshot.TextBuffer) return null;
            return (_span.GetSpan(snapshot), _kind);
        }
    }

    private static void Raise(ITextBuffer? previous, ITextBuffer? current)
    {
        var buffers = new List<ITextBuffer>();
        if (previous != null) buffers.Add(previous);
        if (current != null && current != previous) buffers.Add(current);
        if (buffers.Count > 0) Changed?.Invoke(buffers);
    }
}

/// <summary>Draws the Hands highlight in every editor showing the buffer.</summary>
[Export(typeof(IViewTaggerProvider))]
[ContentType("text")]
[TagType(typeof(TextMarkerTag))]
internal sealed class HighlightTaggerProvider : IViewTaggerProvider
{
    public ITagger<T>? CreateTagger<T>(ITextView textView, ITextBuffer buffer) where T : ITag =>
        textView.TextBuffer == buffer ? new HighlightTagger(buffer) as ITagger<T> : null;
}

internal sealed class HighlightTagger : ITagger<TextMarkerTag>, IDisposable
{
    private static readonly TextMarkerTag ChangeTag = new(HighlightFormats.Change);
    private static readonly TextMarkerTag DeleteTag = new(HighlightFormats.Delete);

    private readonly ITextBuffer _buffer;

    public HighlightTagger(ITextBuffer buffer)
    {
        _buffer = buffer;
        HighlightStore.Changed += OnChanged;
    }

    public event EventHandler<SnapshotSpanEventArgs>? TagsChanged;

    public IEnumerable<ITagSpan<TextMarkerTag>> GetTags(NormalizedSnapshotSpanCollection spans)
    {
        if (spans.Count == 0) yield break;
        var highlight = HighlightStore.For(spans[0].Snapshot);
        if (highlight == null) yield break;
        var (span, kind) = highlight.Value;
        if (span.IsEmpty) span = new SnapshotSpan(span.Start.GetContainingLine().Start, span.Start.GetContainingLine().End);
        if (spans.IntersectsWith(new NormalizedSnapshotSpanCollection(span)))
        {
            yield return new TagSpan<TextMarkerTag>(span, kind == HighlightKind.Delete ? DeleteTag : ChangeTag);
        }
    }

    public void Dispose() => HighlightStore.Changed -= OnChanged;

    private void OnChanged(IReadOnlyList<ITextBuffer> buffers)
    {
        if (!buffers.Contains(_buffer)) return;
        var snapshot = _buffer.CurrentSnapshot;
        TagsChanged?.Invoke(this, new SnapshotSpanEventArgs(new SnapshotSpan(snapshot, 0, snapshot.Length)));
    }
}

internal static class HighlightFormats
{
    public const string Change = "WonderBuild.ChangeHighlight";
    public const string Delete = "WonderBuild.DeleteHighlight";
}

[Export(typeof(EditorFormatDefinition))]
[Name(HighlightFormats.Change)]
[UserVisible(true)]
internal sealed class ChangeHighlightFormat : MarkerFormatDefinition
{
    public ChangeHighlightFormat()
    {
        DisplayName = "Contrepoint: code a change replaces";
        BackgroundColor = Color.FromArgb(0x55, 0x3A, 0x8E, 0xE6);
        ForegroundColor = Color.FromArgb(0xAA, 0x3A, 0x8E, 0xE6);
        ZOrder = 5;
    }
}

[Export(typeof(EditorFormatDefinition))]
[Name(HighlightFormats.Delete)]
[UserVisible(true)]
internal sealed class DeleteHighlightFormat : MarkerFormatDefinition
{
    public DeleteHighlightFormat()
    {
        DisplayName = "Contrepoint: code a change removes";
        BackgroundColor = Color.FromArgb(0x55, 0xE0, 0x4F, 0x4F);
        ForegroundColor = Color.FromArgb(0xAA, 0xE0, 0x4F, 0x4F);
        ZOrder = 5;
    }
}
