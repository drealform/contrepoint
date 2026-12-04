using Xunit;
using WonderBuild.Core.Llm.Logging;

namespace WonderBuild.Core.Tests.Logging;

/// <summary>Pure condenser tests; they need no logger setup.</summary>
public sealed class LlmPayloadCondenserTests
{
    [Fact]
    public void LlmPayloadCondenser_CondensesArchitecturalPlanJson_ExtractsLogicSummary()
    {
        string rawJson = """
        {
            "level": "Moderate",
            "notes": "Refactor database access to use connection pooling.",
            "risks": [
                { "category": "Concurrency", "description": "Ensure thread-safety." }
            ],
            "changes": [
                {
                    "id": "mut_1",
                    "action": "Replace",
                    "path": "src/DbConnection.cs",
                    "symbol": "OpenConnection",
                    "anchor": "public void OpenConnection()"
                }
            ]
        }
        """;

        string summary = LlmPayloadCondenser.CondenseResponse(rawJson);

        Assert.Contains("Moderate", summary);
        Assert.Contains("Refactor database access", summary);
        Assert.Contains("DbConnection.cs", summary);
        Assert.Contains("OpenConnection", summary);
        Assert.Contains("Risks", summary);
        Assert.DoesNotContain("\"action\": \"Replace\"", summary);
    }

    [Fact]
    public void LlmPayloadCondenser_CondensesLongTextResponse()
    {
        string longResponse = new string('A', 500);
        string summary = LlmPayloadCondenser.CondenseResponse(longResponse);

        Assert.True(summary.Length < 400);
        Assert.Contains("500", summary); // points at the full length kept in the prompts log
    }
}
