using WonderBuild.Core.Llm;

namespace WonderBuild.Core.Tests.Llm;

public sealed class TokenEstimatorTests
{
    [Theory]
    [InlineData(null, 0)]
    [InlineData("", 0)]
    [InlineData("hello world", 3)] // 11 chars / 3.8 = 2.9, 2 words * 1.3 = 2.6 -> ceil(2.9)
    public void EstimateTokens_StringInput_ReturnsExpectedTokenCount(string? input, int expected)
    {
        Assert.Equal(expected, TokenEstimator.EstimateTokens(input));
    }

    [Fact]
    public void EstimateTokens_MessagesWithContent_IncludesFramingAndPrimerOverhead()
    {
        Assert.Equal(0, TokenEstimator.EstimateTokens(new List<LlmChatMessage>()));

        var messages = new List<LlmChatMessage>
        {
            new(LlmRole.System, "You are an assistant."),
            new(LlmRole.User, "Hello world!")
        };

        // Texts: 21 chars -> ceil(21 / 3.8) = 6 and 12 chars -> ceil(12 / 3.8) = 4; framing +4 per message, primer +3.
        Assert.Equal((6 + 4) + (4 + 4) + 3, TokenEstimator.EstimateTokens(messages));
    }
}
