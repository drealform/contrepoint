using WonderBuild.Core.Orchestration.Pipelines.Stages;

namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

public sealed class RunContextExpanderTests
{
    [Fact]
    public void ComposePhase1Context_Pass2Rebound_DoesNotDuplicatePass1Ast()
    {
        string pass1Ast = "=== TARGET PROJECT SYMBOL OUTLINE (PHASE 1 EXTENDED) ===\n[FileA.cs]\n  class FileA";
        string rawBaseContext = "=== ACTIVE EDITOR CONTEXT ===\nFile: Main.cs";
        string pass1Hydration = "--- File: FileA.cs ---\ncode a";

        // Pass 1 turn context
        string pass1TurnContext = RunContextExpander.ComposeContext(pass1Ast, rawBaseContext, pass1Hydration);
        Assert.Contains(pass1Ast, pass1TurnContext);
        Assert.Contains(rawBaseContext, pass1TurnContext);
        Assert.Contains(pass1Hydration, pass1TurnContext);

        // Pass 2 rebound: updated AST for FileA + FileB, additional hydration for FileB
        string pass2Ast = "=== TARGET PROJECT SYMBOL OUTLINE (PHASE 1 EXTENDED) ===\n[FileA.cs]\n[FileB.cs]";
        string pass2Hydration = "--- File: FileB.cs ---\ncode b";
        string allHydration = $"{pass1Hydration}\n\n{pass2Hydration}";

        string pass2TurnContext = RunContextExpander.ComposeContext(pass2Ast, rawBaseContext, allHydration);

        // Verify pass 2 turn context contains ONLY pass2Ast, NOT pass1Ast
        Assert.Contains(pass2Ast, pass2TurnContext);
        Assert.DoesNotContain("code a\n\n=== TARGET PROJECT SYMBOL OUTLINE", pass2TurnContext);

        // The count of header lines must be exactly 1
        int headerCount = 0;
        int idx = 0;
        while ((idx = pass2TurnContext.IndexOf("=== TARGET PROJECT SYMBOL OUTLINE", idx, System.StringComparison.Ordinal)) != -1)
        {
            headerCount++;
            idx += 10;
        }
        Assert.Equal(1, headerCount);
    }
}
