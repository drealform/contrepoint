using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm.PromptCache;

namespace WonderBuild.Core.Tests.PromptCache;

[Collection("UserSettingsTests")]
public sealed class PromptContextCoordinatorTests
{
    [Fact]
    public async Task BuildRunSegmentAsync_NeverReadsTheEditorsOpenFile()
    {
        bool asked = false;
        var peripheral = new FakeEditorPeripheral
        {
            GetActiveEditorContextHandler = _ =>
            {
                asked = true;
                return Task.FromResult<ActiveFileData?>(new ActiveFileData(
                    "C:/Projects/App/Services/UserService.cs", 1, 1, 1, "", 1, "public class UserService {}"));
            }
        };

        var runSegment = await new PromptContextCoordinator(peripheral).BuildRunSegmentAsync();

        // The open file reaches a model only when the user attaches it.
        Assert.False(asked);
        Assert.Equal(string.Empty, runSegment.R0_BaseContext);
    }

    [Fact]
    public async Task BuildSessionLedgerAsync_PutsWorkspaceRulesIntoTheCachedSessionPrefix()
    {
        var peripheral = new FakeEditorPeripheral
        {
            GetWorkspaceKnowledgeHandler = _ => Task.FromResult<IReadOnlyList<WorkspaceKnowledgeFile>>(new[]
            {
                new WorkspaceKnowledgeFile("CONTREPOINT.md", "Always pass a CancellationToken to async methods."),
                new WorkspaceKnowledgeFile("agents.md", "Prefer records for DTOs.")
            })
        };
        var coordinator = new PromptContextCoordinator(peripheral);

        var ledger = await coordinator.BuildSessionLedgerAsync("sys");

        Assert.Contains("[File: CONTREPOINT.md]", ledger.L1_WorkspaceKnowledge);
        Assert.Contains("Always pass a CancellationToken to async methods.", ledger.SessionPrefixText);
        Assert.Contains("Prefer records for DTOs.", ledger.SessionPrefixText);
        Assert.Equal("sys", ledger.L0_SystemInstruction);
    }

    [Fact]
    public async Task ResolveContextAsync_RereadsWorkspaceRulesOnEveryRun()
    {
        string rules = "Old rule.";
        var peripheral = new FakeEditorPeripheral
        {
            GetWorkspaceKnowledgeHandler = _ => Task.FromResult<IReadOnlyList<WorkspaceKnowledgeFile>>(new[]
            {
                new WorkspaceKnowledgeFile("agents.md", rules)
            })
        };
        var coordinator = new PromptContextCoordinator(peripheral, new PromptCacheLedger());

        var first = await coordinator.ResolveContextAsync("sys");
        rules = "New rule.";
        var second = await coordinator.ResolveContextAsync("sys");

        Assert.Contains("Old rule.", first.Ledger.L1_WorkspaceKnowledge);
        Assert.Contains("New rule.", second.Ledger.L1_WorkspaceKnowledge);
    }
}
