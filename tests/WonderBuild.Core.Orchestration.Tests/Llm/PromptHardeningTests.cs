using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Core.Orchestration.Tests.Llm;

public sealed class PromptHardeningTests
{
    [Fact]
    public void QuickConsultation_OnlyAddsToTheStandardDirective()
    {
        string standard = PromptExecutionEngine.ResolveConsultationDirective(TestPrompts.Catalog, isQuickMode: false);
        string quick = PromptExecutionEngine.ResolveConsultationDirective(TestPrompts.Catalog, isQuickMode: true);

        // Quick mode keeps every base constraint (e.g. no patch plans) and only appends brevity.
        Assert.StartsWith(standard, quick, StringComparison.Ordinal);
        Assert.True(quick.Length > standard.Length);
    }

    [Fact]
    public void OutlinesCarryTheirLegendOnce()
    {
        var outline = new FileSymbolOutline("C:/ws/src/A.cs", new[] { new OutlineSymbol("A", "class", 1, 3) });

        string text = WorkspaceSymbolFormatter.FormatOutlines(new[] { outline }, "=== OUTLINE ===", "C:/ws", null);

        Assert.Equal(1, text.Split(WorkspaceSymbolFormatter.OutlineLegend).Length - 1);
    }
}
