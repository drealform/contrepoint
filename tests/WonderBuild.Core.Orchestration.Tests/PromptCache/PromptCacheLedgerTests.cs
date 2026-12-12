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
    public void A_runs_context_is_given_only_to_that_run_and_stays_its_own_through_updates()
    {
        var ledger = new PromptCacheLedger();
        var runA = Guid.NewGuid();
        var runB = Guid.NewGuid();
        var snapshot = new LedgerSnapshot("System L0", "Knowledge L1");

        ledger.StoreActiveRunContext(snapshot, new RunSegment("A"), runA);
        var expanded = new RunSegment("A, with more files");
        ledger.StoreActiveRunContext(snapshot, expanded); // the run's own later update keeps its id

        Assert.True(ledger.TryGetRunContext(runA, out _, out var ofA));
        Assert.Same(expanded, ofA);
        Assert.False(ledger.TryGetRunContext(runB, out _, out _)); // a run that stored nothing gets nothing
        Assert.True(ledger.TryGetActiveRunContext(out _, out _)); // the last Task run's context stays available

        ledger.StoreActiveRunContext(snapshot, new RunSegment("unnamed"), null);
        Assert.False(ledger.TryGetRunContext(runA, out _, out _));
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
