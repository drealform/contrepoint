using System;
using WonderBuild.Core.Llm.PromptCache;
using Xunit;

namespace WonderBuild.Core.Tests.PromptCache;

public sealed class PromptCacheLedgerTests
{
    [Fact]
    public void RunContextLifecycle_StoresAndRetrievesCorrectly()
    {
        var ledger = new PromptCacheLedger();
        Assert.False(ledger.HasActiveContext);
        Assert.False(ledger.TryGetActiveRunContext(out _, out _));

        var snapshot = new LedgerSnapshot("System L0", "Knowledge L1");
        var runSegment = new RunSegment("ActiveFileContext");

        Assert.Throws<ArgumentNullException>(() => ledger.StoreActiveRunContext(null!, runSegment));
        Assert.Throws<ArgumentNullException>(() => ledger.StoreActiveRunContext(snapshot, null!));

        ledger.StoreActiveRunContext(snapshot, runSegment);
        Assert.True(ledger.HasActiveContext);

        bool success = ledger.TryGetActiveRunContext(out var retrievedSnapshot, out var retrievedRun);
        Assert.True(success);
        Assert.Same(snapshot, retrievedSnapshot);
        Assert.Same(runSegment, retrievedRun);
    }

    [Fact]
    public void PrefixHashCommitment_TracksAndClearsCorrectly()
    {
        var ledger = new PromptCacheLedger();

        Assert.False(ledger.HasCommitted("hash_xyz"));
        Assert.False(ledger.HasCommitted(null!));
        Assert.False(ledger.HasCommitted(string.Empty));

        ledger.CommitSessionPrefixHash("hash_xyz");
        Assert.Equal("hash_xyz", ledger.CommittedHash);
        Assert.True(ledger.HasCommitted("hash_xyz"));
        Assert.False(ledger.HasCommitted("hash_other"));

        ledger.ResetSessionHash();
        Assert.Null(ledger.CommittedHash);
    }
}
