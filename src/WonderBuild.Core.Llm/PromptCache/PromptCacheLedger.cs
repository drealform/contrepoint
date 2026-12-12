using System;
using System.Security.Cryptography;
using System.Text;

namespace WonderBuild.Core.Llm.PromptCache;

public sealed record LedgerSnapshot(
    string L0_SystemInstruction,
    string L1_WorkspaceKnowledge,
    IPrefixHashTracker? HashTracker = null
)
{
    public string SessionPrefixText { get; } =
        BuildSessionText(L1_WorkspaceKnowledge);

    public string SessionPrefixHash { get; } =
        ComputeSha256(BuildSessionText(L1_WorkspaceKnowledge));

    private static string BuildSessionText(string l1)
    {
        var normL1 = Normalize(l1);
        return string.IsNullOrWhiteSpace(normL1) ? string.Empty : normL1;
    }

    private static string Normalize(string input)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;
        return input.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
    }

    private static string ComputeSha256(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }
}

public sealed record RunSegment(
    string R0_BaseContext,
    string? R1_ReboundContext = null,
    string? H0_ConversationJournal = null,

    // Cache B (ModelProviderConfig.CacheRunContext, API profiles): R0 as the parts
    // it was built from, oldest first, joined with a blank line. Files loaded later are appended as a new part instead of
    // rebuilding R0, and each part is sent as its own message, so every later call repeats the earlier parts byte for
    // byte and the provider's prompt cache covers them. Null: R0 is one block in the dynamic message, as before.
    IReadOnlyList<string>? CacheParts = null
);

public sealed class PromptCacheLedger : IPrefixHashTracker
{
    private readonly object _lock = new();
    private LedgerSnapshot? _activeSnapshot;
    private RunSegment? _activeRunSegment;
    // The run that stored the active context (StoreActiveRunContext with a run id); null when none was named.
    private Guid? _activeRunId;
    private string? _committedSessionPrefixHash;

    public string? CommittedHash
    {
        get { lock (_lock) return _committedSessionPrefixHash; }
    }

    public bool HasActiveContext
    {
        get { lock (_lock) return _activeSnapshot != null && _activeRunSegment != null; }
    }

    public bool HasCommitted(string sessionHash)
    {
        if (string.IsNullOrEmpty(sessionHash)) return false;
        lock (_lock)
        {
            return string.Equals(_committedSessionPrefixHash, sessionHash, StringComparison.Ordinal);
        }
    }

    public void CommitSessionPrefixHash(string sessionHash)
    {
        if (string.IsNullOrEmpty(sessionHash)) return;
        lock (_lock)
        {
            _committedSessionPrefixHash = sessionHash;
        }
    }

    public void ResetSessionHash()
    {
        lock (_lock)
        {
            _committedSessionPrefixHash = null;
        }
    }

    /// <summary>Updates the active run context within the run that stored it (its run id is kept).</summary>
    public void StoreActiveRunContext(LedgerSnapshot snapshot, RunSegment runSegment)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(runSegment);

        lock (_lock)
        {
            _activeSnapshot = snapshot;
            _activeRunSegment = runSegment;
        }
    }

    /// <summary>A run's context as it starts: <paramref name="runId"/> names the run it belongs to (null: none).</summary>
    public void StoreActiveRunContext(LedgerSnapshot snapshot, RunSegment runSegment, Guid? runId)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(runSegment);

        lock (_lock)
        {
            _activeSnapshot = snapshot;
            _activeRunSegment = runSegment;
            _activeRunId = runId;
        }
    }

    /// <summary>
    /// The active run context only when run <paramref name="runId"/> stored it: a run that ended before it read any
    /// context gets none, never the previous run's.
    /// </summary>
    public bool TryGetRunContext(Guid runId, out LedgerSnapshot? snapshot, out RunSegment? runSegment)
    {
        lock (_lock)
        {
            if (_activeRunId != runId || _activeSnapshot == null || _activeRunSegment == null)
            {
                snapshot = null;
                runSegment = null;
                return false;
            }

            snapshot = _activeSnapshot;
            runSegment = _activeRunSegment;
            return true;
        }
    }

    public bool TryGetActiveRunContext(out LedgerSnapshot? snapshot, out RunSegment? runSegment)
    {
        lock (_lock)
        {
            if (_activeSnapshot == null || _activeRunSegment == null)
            {
                snapshot = null;
                runSegment = null;
                return false;
            }

            snapshot = _activeSnapshot;
            runSegment = _activeRunSegment;
            return true;
        }
    }
}
