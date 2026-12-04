using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Pipelines.Phases;

namespace WonderBuild.Presentation.Staging.Services;

/// <summary>
/// One task's change baselines (<see cref="FileBaseline"/>): which copy goes with a change to the editor, the copy the
/// editor returns after an apply, and which copies are dropped once their changes are applied. Remembers, per change,
/// which copy was sent and the absolute file it was sent for, so the returned copy replaces the right one.
/// </summary>
public sealed class FileBaselineStore
{
    private readonly object _gate = new();
    private readonly List<FileBaseline> _entries = new();
    private readonly Dictionary<ScopedMutationId, SentBaseline> _sent = new();

    /// <summary>The copies held now; null when there are none (what the task's change set and snapshot keep).</summary>
    public IReadOnlyList<FileBaseline>? Current
    {
        get
        {
            lock (_gate) return _entries.Count == 0 ? null : _entries.ToArray();
        }
    }

    /// <summary>Starts over with <paramref name="baselines"/> (a new or restored change set).</summary>
    public void Reset(IReadOnlyList<FileBaseline>? baselines)
    {
        lock (_gate)
        {
            _entries.Clear();
            _sent.Clear();
            if (baselines != null) _entries.AddRange(baselines);
        }
    }

    /// <summary>Adds each copy no entry holds yet for the same file and change: a copy an apply already refreshed is newer.</summary>
    public void Merge(IReadOnlyList<FileBaseline> baselines)
    {
        ArgumentNullException.ThrowIfNull(baselines);
        lock (_gate)
        {
            foreach (var baseline in baselines)
            {
                if (IndexOf(baseline.FilePath, baseline.MutationId) < 0) _entries.Add(baseline);
            }
        }
    }

    /// <summary>
    /// The copy to send with <paramref name="id"/>: its own copy first, else the file's copy (matched by the change's path
    /// or by <paramref name="resolvedPath"/>); null when there is none. Remembers what was sent for <see cref="RecordApplied"/>.
    /// </summary>
    public FileBaseline? SelectForSend(ScopedMutationId id, string itemFilePath, string resolvedPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resolvedPath);
        lock (_gate)
        {
            string key = Key(id);
            var entry = _entries.FirstOrDefault(e => string.Equals(e.MutationId, key, StringComparison.OrdinalIgnoreCase))
                        ?? _entries.FirstOrDefault(e => e.MutationId == null && (SameFile(e.FilePath, itemFilePath) || SameFile(e.FilePath, resolvedPath)));
            _sent[id] = new SentBaseline(entry, resolvedPath);
            return entry;
        }
    }

    /// <summary>A retry generated <paramref name="id"/> from <paramref name="text"/>: that copy is the change's own from now on.</summary>
    public void ReplaceForChange(ScopedMutationId id, string filePath, string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(text);
        lock (_gate)
        {
            string key = Key(id);
            _entries.RemoveAll(e => string.Equals(e.MutationId, key, StringComparison.OrdinalIgnoreCase));
            _entries.Add(new FileBaseline(filePath, text, key));
        }
    }

    /// <summary>
    /// <paramref name="id"/> was applied: <paramref name="nextText"/> (when the editor returned one) replaces the copy that
    /// was sent, or becomes the file's copy when none was; then the change's own copy is dropped, and the file's copy too
    /// once every change of <paramref name="items"/> targeting that file is applied.
    /// </summary>
    public void RecordApplied(ScopedMutationId id, string? reportedFilePath, string? nextText, IReadOnlyList<MutationItemState> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        lock (_gate)
        {
            _sent.TryGetValue(id, out var sent);
            if (nextText != null) Advance(sent, sent?.ResolvedPath ?? reportedFilePath, nextText);

            string key = Key(id);
            _entries.RemoveAll(e => string.Equals(e.MutationId, key, StringComparison.OrdinalIgnoreCase));
            if (items.FirstOrDefault(i => i.Id.Equals(id)) is { } applied)
            {
                _entries.RemoveAll(e => e.MutationId == null && Targets(applied, e.FilePath)
                                        && items.Where(i => Targets(i, e.FilePath)).All(i => i.State == MutationLifecycleState.Applied));
            }
            _sent.Remove(id);
        }
    }

    private void Advance(SentBaseline? sent, string? filePath, string nextText)
    {
        int index = sent?.Entry is { } entry ? IndexOf(entry.FilePath, entry.MutationId) : -1;
        if (index < 0 && filePath != null) index = IndexOf(filePath, mutationId: null);

        if (index >= 0) _entries[index] = _entries[index] with { Text = nextText };
        else if (filePath != null) _entries.Add(new FileBaseline(filePath, nextText));
        else Serilog.Log.Warning("[Baselines] An applied change returned its next baseline without a file; it was not kept.");
    }

    private bool Targets(MutationItemState item, string filePath) =>
        SameFile(item.FilePath, filePath) || (_sent.TryGetValue(item.Id, out var sent) && SameFile(sent.ResolvedPath, filePath));

    private int IndexOf(string filePath, string? mutationId) =>
        _entries.FindIndex(e => string.Equals(e.MutationId, mutationId, StringComparison.OrdinalIgnoreCase) && SameFile(e.FilePath, filePath));

    private static bool SameFile(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) && WorkspaceHydrationPhase.IsSameFile(a, b);

    /// <summary>The <see cref="FileBaseline.MutationId"/> of a change: its scoped id, since plain ids repeat across alternatives.</summary>
    public static string Key(ScopedMutationId id) => id.ToString();

    private sealed record SentBaseline(FileBaseline? Entry, string ResolvedPath);
}
