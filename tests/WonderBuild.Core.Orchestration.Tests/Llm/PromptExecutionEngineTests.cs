using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Orchestration.PromptCache.Sources;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Core.Tests.Llm;

[Collection("UserSettingsTests")]
public sealed class PromptExecutionEngineTests
{
    [Fact]
    public async Task ExecuteStreamAsync_WhenAstExceedsTheThreshold_AndConfirmationAccepted_ProceedsPastGate()
    {
        var originalProfiles = UserSettingsManager.Instance.Current.AgentProfiles;
        UserSettingsManager.Instance.Current.AgentProfiles = new System.Collections.Generic.List<ModelProviderConfig>
        {
            new() { ProfileName = "TestProfile", ProviderId = "ollama", ModelName = "test-model" }
        };

        try
        {
            var engine = LargeOutlineFixture.CreateEngine();

            bool confirmationPrompted = false;

            var results = new System.Collections.Generic.List<PromptExecutionProgress>();
            await foreach (var progress in engine.ExecuteStreamAsync(
                userPrompt: "Refactor code",
                reasoningEffort: null,
                promptType: PromptType.Ask,
                confirmLargeAst: async (tokens, _) =>
                {
                    confirmationPrompted = true;
                    return await Task.FromResult(true);
                },
                ct: CancellationToken.None))
            {
                results.Add(progress);
                break; // Break once past gate before attempting live network dispatch
            }

            Assert.True(confirmationPrompted);
            Assert.NotEmpty(results);
            Assert.DoesNotContain(results, r => r.StatusMessage?.Contains("exceeded threshold") == true);
        }
        finally
        {
            UserSettingsManager.Instance.Current.AgentProfiles = originalProfiles;
        }
    }

    [Fact]
    public async Task ExecuteStreamAsync_WhenAstExceedsTheThreshold_AndConfirmationRejected_CancelsWithoutDispatch()
    {
        var originalProfiles = UserSettingsManager.Instance.Current.AgentProfiles;
        UserSettingsManager.Instance.Current.AgentProfiles = new System.Collections.Generic.List<ModelProviderConfig>
        {
            new() { ProfileName = "TestProfile", ProviderId = "ollama", ModelName = "test-model" }
        };

        try
        {
            var engine = LargeOutlineFixture.CreateEngine();

            bool confirmationPrompted = false;
            int receivedTokens = 0;

            var results = new System.Collections.Generic.List<PromptExecutionProgress>();
            await foreach (var progress in engine.ExecuteStreamAsync(
                userPrompt: "Refactor code",
                reasoningEffort: null,
                promptType: PromptType.Ask,
                confirmLargeAst: async (tokens, _) =>
                {
                    confirmationPrompted = true;
                    receivedTokens = tokens;
                    return await Task.FromResult(false);
                },
                ct: CancellationToken.None))
            {
                results.Add(progress);
            }

            Assert.True(confirmationPrompted);
            Assert.True(receivedTokens > WonderBuild.Core.Models.WorkspaceExclusionRecord.DefaultLargeAstTokenThreshold);
            Assert.Single(results);
            Assert.Contains("exceeded threshold", results[0].StatusMessage);
        }
        finally
        {
            UserSettingsManager.Instance.Current.AgentProfiles = originalProfiles;
        }
    }
}

/// <summary>
/// A real engine whose workspace outline (3000 one-class files) exceeds the large-outline confirmation threshold,
/// so a run stops at the gate without calling a model. Shared by the engine and task runner tests.
/// </summary>
internal static class LargeOutlineFixture
{
    /// <param name="beforeReply">Awaited by the editor before it answers the outline request; null answers at once.</param>
    public static PromptExecutionEngine CreateEngine(int fileCount = 3000, Func<Task>? beforeReply = null)
    {
        var outlines = new System.Collections.Generic.List<FileSymbolOutline>(fileCount);
        for (int i = 0; i < fileCount; i++)
        {
            outlines.Add(new FileSymbolOutline(
                FilePath: $"C:/Workspace/File{i}.cs",
                Symbols: new System.Collections.Generic.List<OutlineSymbol>
                {
                    new(Name: $"ServiceClass{i}", Kind: "Class", StartLine: 1, EndLine: 100, Children: new System.Collections.Generic.List<OutlineSymbol>
                    {
                        new(Name: $"Method{i}(string, int) : void", Kind: "Method", StartLine: 10, EndLine: 20)
                    })
                }));
        }

        var peripheral = new WonderBuild.Tests.Shared.FakeEditorPeripheral
        {
            IsConnected = true,
            GetWorkspaceSymbolMapHandler = async (_, _) =>
            {
                if (beforeReply != null) await beforeReply();
                return new WorkspaceSymbolMapPayload(outlines, "C:/Workspace");
            }
        };

        var ledger = new PromptCacheLedger();
        ledger.StoreActiveRunContext(
            new LedgerSnapshot(L0_SystemInstruction: "sys", L1_WorkspaceKnowledge: string.Empty),
            new RunSegment(R0_BaseContext: string.Empty));

        return new PromptExecutionEngine(
            new LlmServiceFactory(),
            TestPrompts.Catalog,
            peripheral: peripheral,
            sessionLedger: ledger,
            astSource: new WorkspaceSymbolContextSource(peripheral));
    }
}
