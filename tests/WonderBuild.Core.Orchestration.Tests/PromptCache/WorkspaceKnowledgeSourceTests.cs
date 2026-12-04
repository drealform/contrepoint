using WonderBuild.Core.Ipc;
using WonderBuild.Core.Orchestration.PromptCache.Sources;

namespace WonderBuild.Core.Tests.PromptCache;

public sealed class WorkspaceKnowledgeSourceTests
{
    private static async Task<string> CaptureAsync(params WorkspaceKnowledgeFile[] files)
    {
        var peripheral = new FakeEditorPeripheral
        {
            GetWorkspaceKnowledgeHandler = _ => Task.FromResult<IReadOnlyList<WorkspaceKnowledgeFile>>(files)
        };
        return (await new WorkspaceKnowledgeSource(peripheral).CaptureAsync()).Content;
    }

    [Fact]
    public async Task The_header_names_the_files_sent()
    {
        string content = await CaptureAsync(new WorkspaceKnowledgeFile("CLAUDE.md", "Use tabs."));

        Assert.Contains("=== WORKSPACE KNOWLEDGE (CLAUDE.md) ===", content);
        Assert.Contains("Use tabs.", content);
    }

    [Fact]
    public async Task Harness_workflow_instructions_are_set_aside()
    {
        // agents.md, CLAUDE.md and GEMINI.md are written for agent harnesses: only their code conventions apply.
        string content = await CaptureAsync(new WorkspaceKnowledgeFile("agents.md", "Run the tests before you commit."));

        Assert.Contains("Ignore workflow instructions meant for an agent harness", content);
    }

    [Fact]
    public async Task No_files_send_nothing()
    {
        Assert.Equal(string.Empty, await CaptureAsync());
    }
}
