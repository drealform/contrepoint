using WonderBuild.Core.Vcs;

namespace WonderBuild.Architecture.Tests.TestSupport;

/// <summary>
/// Configurable in-memory <see cref="IWorkspaceGit"/> fake covering branch, HEAD, changed/dirty file queries,
/// per-root multi-repo setups, and gated HEAD lookups.
/// </summary>
public sealed class FakeWorkspaceGit : IWorkspaceGit
{
    private volatile TaskCompletionSource? _headGate;
    private int _changedFilesCalls;
    private int _headShaCalls;

    public int ChangedFilesCalls => Volatile.Read(ref _changedFilesCalls);
    public int HeadShaCalls => Volatile.Read(ref _headShaCalls);

    public string? HeadSha { get; set; }
    public string? Branch { get; set; }

    /// <summary>Files returned for changed-files queries unless overridden by <see cref="DirtyFiles"/> or per-root maps.</summary>
    public IReadOnlyList<string> ChangedFiles { get; set; } = Array.Empty<string>();

    /// <summary>When set, returned specifically for dirty-working-tree queries (null/blank baseCommitSha).</summary>
    public IReadOnlyList<string>? DirtyFiles { get; set; }

    /// <summary>Optional per-root results keyed by <see cref="NormalizeRoot"/> for multi-root staleness tests.</summary>
    public Dictionary<string, GitChangedFilesResult> ByRoot { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Optional per-root dirty-tree files keyed by <see cref="NormalizeRoot"/>.</summary>
    public Dictionary<string, string[]> DirtyByRoot { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<string> QueriedRoots { get; } = new();
    public List<string> Queries { get; } = new();

    /// <summary>Optional custom handler for <see cref="GetHeadShaAsync"/> (e.g. sequenced gates).</summary>
    public Func<int, string, CancellationToken, Task<string?>>? OnGetHeadShaAsync { get; set; }

    public TaskCompletionSource HeadLookupEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static string NormalizeRoot(string root) => root.Replace('\\', '/').TrimEnd('/');

    public TaskCompletionSource BlockHeadLookup()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _headGate = gate;
        return gate;
    }

    public async Task<string?> GetHeadShaAsync(string workspaceRoot, CancellationToken ct = default)
    {
        int call = Interlocked.Increment(ref _headShaCalls);
        if (OnGetHeadShaAsync != null)
        {
            return await OnGetHeadShaAsync(call, workspaceRoot, ct);
        }

        if (_headGate != null)
        {
            await Task.Yield();
            var gate = _headGate;
            if (gate != null)
            {
                HeadLookupEntered.TrySetResult();
                await gate.Task.WaitAsync(ct);
            }
        }

        return HeadSha;
    }

    public Task<string?> GetCurrentBranchAsync(string workspaceRoot, CancellationToken ct = default) =>
        Task.FromResult(Branch);

    public Task<IReadOnlyList<string>> GetChangedFilesSinceAsync(string workspaceRoot, string? baseCommitSha, CancellationToken ct = default)
    {
        Interlocked.Increment(ref _changedFilesCalls);
        if (DirtyFiles != null && string.IsNullOrWhiteSpace(baseCommitSha))
        {
            return Task.FromResult(DirtyFiles);
        }
        return Task.FromResult(ChangedFiles);
    }

    public Task<GitChangedFilesResult> GetChangedFilesDetailedAsync(string workspaceRoot, string? baseCommitSha, CancellationToken ct = default)
    {
        Interlocked.Increment(ref _changedFilesCalls);
        string key = NormalizeRoot(workspaceRoot);
        QueriedRoots.Add(key);
        Queries.Add($"{key}|{baseCommitSha ?? "<dirty>"}");

        if (ByRoot.Count > 0 || DirtyByRoot.Count > 0)
        {
            if (string.IsNullOrWhiteSpace(baseCommitSha))
            {
                return Task.FromResult(new GitChangedFilesResult(
                    DirtyByRoot.TryGetValue(key, out var dirty) ? dirty : Array.Empty<string>()));
            }
            return Task.FromResult(ByRoot.TryGetValue(key, out var result)
                ? result
                : new GitChangedFilesResult(Array.Empty<string>()));
        }

        if (DirtyFiles != null && string.IsNullOrWhiteSpace(baseCommitSha))
        {
            return Task.FromResult(new GitChangedFilesResult(DirtyFiles));
        }
        return Task.FromResult(new GitChangedFilesResult(ChangedFiles));
    }

    public Task<GitWorkspaceStatus> GetStatusAsync(string workspaceRoot, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<GitCommitInfo> CommitAllAsync(string workspaceRoot, string message, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<string> DescribeChangesAsync(string workspaceRoot, int maxChars, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<IReadOnlyList<GitFileChange>> GetCommitFilesAsync(string workspaceRoot, string sha, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<GitRevertResult> RevertAsync(string workspaceRoot, string sha, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<GitCommitInfo?> FindRevertOfAsync(string workspaceRoot, string sha, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<GitPushPreview> GetPushPreviewAsync(string workspaceRoot, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<GitPushResult> PushAsync(string workspaceRoot, GitPushPreview approved, CancellationToken ct = default) => throw new NotSupportedException();
}
