using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Editor;

namespace WonderBuild.Hands.Host.Workspace;

/// <summary>
/// Pushes <c>workspace/dirtyFilesChanged</c> when the set of files with unsaved edits changes (VS Code Hands:
/// dirtyFilesWatch.ts): an edit, a save, undo back to the saved text, a reload from disk, a dirty file closed without
/// saving. A revert writes nothing to disk, so without this the Brain's Architecture map would keep its "Unsaved" badge.
/// Debounced on the editor's document events; nothing is sent while the set stays the same.
/// </summary>
public sealed class DirtyFilesWatch : IDisposable
{
    public const string ChangedNotification = "workspace/dirtyFilesChanged";

    /// <summary>Edits come in bursts: the set is compared once the documents have been quiet this long.</summary>
    public static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(400);

    private readonly IEditorHost _editor;
    private readonly Action<string, object?> _notify;
    private readonly TimeSpan _debounce;
    private readonly object _gate = new();
    private readonly Timer _timer;
    private string? _last;
    /// <summary>Counts the fetches of the set; only the latest started may record or push its result.</summary>
    private long _fetches;
    private bool _disposed;

    public DirtyFilesWatch(IEditorHost editor, Action<string, object?> notify, TimeSpan? debounce = null)
    {
        _editor = editor;
        _notify = notify;
        _debounce = debounce ?? Debounce;
        // One timer, re-armed on each event (an edit burst would otherwise make a timer per keystroke).
        _timer = new Timer(_ => _ = PushIfChangedAsync(), null, Timeout.Infinite, Timeout.Infinite);
        _editor.DocumentChanged += OnDocumentChanged;
        _editor.DocumentSaved += OnDocumentSaved;
        _editor.DocumentClosed += OnDocumentClosed;
    }

    public void Dispose()
    {
        _editor.DocumentChanged -= OnDocumentChanged;
        _editor.DocumentSaved -= OnDocumentSaved;
        _editor.DocumentClosed -= OnDocumentClosed;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _timer.Dispose();
        }
    }

    /// <summary>Takes the current set as known: a Brain just connected and reads the unsaved files itself.</summary>
    public async Task ResetAsync(CancellationToken ct)
    {
        long fetch = NextFetch();
        string key = Key(await _editor.GetDirtyFilesAsync(ct).ConfigureAwait(false));
        lock (_gate)
        {
            // A fetch started after this one read a newer set, and records or pushes it itself.
            if (_disposed || fetch != _fetches) return;
            _last = key;
            // A check scheduled before the reset compares with the old set: the Brain has just read the current one.
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    private void OnDocumentChanged(DocumentChange change) => Schedule();

    private void OnDocumentSaved(string path, string text) => Schedule();

    private void OnDocumentClosed(string path) => Schedule();

    private void Schedule()
    {
        lock (_gate)
        {
            if (!_disposed) _timer.Change(_debounce, Timeout.InfiniteTimeSpan);
        }
    }

    private async Task PushIfChangedAsync()
    {
        long fetch = NextFetch();
        try
        {
            var files = (await _editor.GetDirtyFilesAsync(CancellationToken.None).ConfigureAwait(false))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
            string key = Key(files);
            lock (_gate)
            {
                // INVARIANT: a slow fetch that finishes late never overwrites a newer result (nor pushes an old set).
                if (_disposed || fetch != _fetches) return;
                // Before the first reset (or push) the set is unknown: an empty set then counts as known, as the Brain
                // starts from none.
                if (key == (_last ?? "")) return;
                _last = key;
            }
            _notify(ChangedNotification, new DirtyFilesPayload(files));
        }
        catch (Exception)
        {
            // The next document event checks again.
        }
    }

    private long NextFetch()
    {
        lock (_gate) return ++_fetches;
    }

    private static string Key(IEnumerable<string> files) =>
        string.Join("\n", files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).Select(f => f.ToUpperInvariant()));
}
